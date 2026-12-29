using System.Text.Json;

namespace HB.Chat;

/// <summary>밖에 물어보기의 Gemini 모델 (<c>agy models</c>의 slug · 이름). 추론 강도는 slug에 들어 있다.</summary>
public sealed record GeminiModel(string Slug, string Name);

/// <summary>
/// 밖에 물어보기: 방에서 고른 글을 agy에 바로 묻는다. 파일을 주고받지 않아 current를 쓰지 않고, 빈 폴더 ask에서 여럿이 함께 돈다.
/// agy가 자기 것(기본 스킬 · 대화 기록)을 두는 곳은 agy_run · run_mode와 같은 전용 폴더 ask-home이다.
/// 막음은 agy_run과 같은 조건(켜기 · 설정 검사 · 카나리)에 쓰기 허용이 없는 설정 파일을 따로 쓴다.
/// </summary>
public sealed partial class AgyRelay
{
    /// <summary>agy가 스스로 끝내는 시간 — 답 상한은 부르는 쪽(<see cref="OutsideAsks.AnswerLimit"/>)이 재므로 그보다 길게.</summary>
    private static readonly TimeSpan AskTimeout = TimeSpan.FromMinutes(40);

    private readonly Lock _askGate = new();
    private int _asking; // ask 폴더에서 도는 agy 수
    private bool _changing; // 실행 파일 · 중계 폴더를 바꾸는 중 (WhileIdle)
    private (string Exe, DateTime Written, IReadOnlyList<GeminiModel> Models)? _models;

    public string AskFolder => Path.Combine(RelayRoot, AskName);

    /// <summary>앱과 run_mode가 띄우는 agy의 전용 폴더 — 사용자의 ~/.gemini를 쓰면 agy가 거기 있는 스킬 목록(사용자 이름이 든 경로)과 다른 저장소의 규칙 글을 스스로 붙여 보낸다. 이어 묻기에 쓰는 대화 기록이 남아 비우지 않고, agy의 파일 도구는 읽지도 고치지도 못하게 한다 (다른 대화와 agy 설정이 있다).</summary>
    public string AskHome => Path.GetFullPath(Path.Combine(RelayRoot, AskHomeName));
    public string AskSettingsPath => Path.Combine(O.DataFolder, "agy-ask-settings.json");

    /// <summary>지금 agy에 물을 수 없는 까닭. agy를 띄우지 않으므로 판은 마지막으로 읽은 것으로 본다 — 물을 때 <see cref="WhyNotReadyAsync"/>가 다시 본다.</summary>
    /// <param name="create">false면 보기만 한다 (<see cref="WhyNotUsable"/>).</param>
    public string? WhyNotAsk(bool create = false) => WhyNotUsable(create)
        ?? (Read(out _).VerifiedVersion is { } verified ? WhyNotChecked(LastVersion ?? verified) : "agy가 아직 카나리를 통과하지 않았어요 — 설정 → 연결 → agy에서 카나리 실행.");

    /// <summary>고를 수 있는 Gemini 모델. 목록을 읽는 데 몇 초 걸려 같은 agy면 다시 읽지 않는다.</summary>
    public async Task<(IReadOnlyList<GeminiModel> Models, string? Error)> AskModelsAsync(CancellationToken ct)
    {
        if (StartAsk() is { } busy) return ([], busy);
        try
        {
            if (WhyNotAsk(create: true) is { } why) return ([], why);
            return await ReadModelsAsync(ct);
        }
        finally { EndAsk(); }
    }

    /// <summary>모델 목록을 읽는다 — 카나리도 쓰므로 카나리를 통과했는지는 보지 않는다.</summary>
    private async Task<(IReadOnlyList<GeminiModel> Models, string? Error)> ReadModelsAsync(CancellationToken ct)
    {
        try
        {
            var exe = Exe!;
            var written = File.GetLastWriteTimeUtc(exe);
            if (_models is { } known && known.Exe == exe && known.Written == written) return (known.Models, null);
            var result = await (runAgy ?? RunProcessAsync)(new AgyCall(exe, ["models"], AskFolder), TimeSpan.FromSeconds(30), ct);
            // Orchestrator는 다른 모델들을 부르는 것이라 빼고, 이름이 Gemini인 것만
            var models = result.Stdout.Split('\n').Select(l => l.Trim().Split('\t')).Where(p => p.Length == 2 && p[1].StartsWith("Gemini ", StringComparison.Ordinal))
                .Select(p => new GeminiModel(p[0], p[1])).ToList();
            if (models.Count == 0) return ([], $"agy의 모델 목록을 읽지 못했어요 (종료 코드 {result.ExitCode}): {RoomList.Cut(result.Stderr.Trim(), 200)}");
            _models = (exe, written, models);
            return (models, null);
        }
        catch (Exception ex) when (ex is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { return ([], $"agy의 모델 목록을 읽지 못했어요: {ex.Message}"); }
    }

    /// <summary>모델 이름 — 목록을 아직 읽지 않았으면 slug 그대로.</summary>
    public string AskModelName(string slug) => _models?.Models.FirstOrDefault(m => m.Slug == slug)?.Name ?? slug;

    /// <summary>agy에 묻고 답을 흘려 준다. 취소는 예외로, 나머지 실패는 결과로.</summary>
    public async Task<OutsideResult> AskAsync(OutsideCall call, IOutsideAnswer answer, CancellationToken ct)
    {
        if (StartAsk() is { } busy) return new(busy);
        try
        {
            if (await WhyNotReadyAsync() is { } why) return new(why);
            if (PrepareAsk() is { } unwritten) return new(unwritten);
            var stream = new AgyAskStream(answer, call.Thread);
            var text = call.Thread is null ? OutsideAsks.Guide(DateOnly.FromDateTime(DateTime.Now)) + "\n" + call.Text : call.Text;
            var result = await SendAskAsync(call, text, stream.Read, AskTimeout, ct);
            return stream.Result ?? new($"agy가 답을 마치기 전에 끝났어요 (종료 코드 {result.ExitCode}): {RoomList.Cut(result.Stderr.Trim(), 300)}");
        }
        catch (TimeoutException) { return new("agy가 끝나지 않았어요."); }
        catch (InvalidDataException ex) { return new($"agy의 답을 읽지 못했어요: {ex.Message}"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new($"agy를 띄우지 못했어요: {ex.Message}");
        }
        finally { EndAsk(); }
    }

    /// <summary>묻기 전: 설정 파일을 맞추고 작업 폴더를 비운다. 설정 파일을 쓰지 못했으면 그 까닭.</summary>
    private string? PrepareAsk()
    {
        if (WriteSettings(AskSettingsPath, AgyCheck.AskSettings(RequiredDeny(), RecommendedDeny(), [CurrentFolder, RunModeFolder, AskHome], O.DataFolder)) is { } unwritten) return unwritten;
        lock (_askGate)
            if (_asking == 1) ClearFolder(AskFolder); // 빈 폴더에서 묻는다
        return null;
    }

    private Task<AgyProcessResult> SendAskAsync(OutsideCall call, string text, Action<string> onLine, TimeSpan limit, CancellationToken ct) =>
        (streamAgy ?? RunProcessAsync)(new AgyCall(Exe!, AskArguments(call), AskFolder),
            JsonSerializer.Serialize(new { @event = "user", message = new { content = text } }) + "\n", onLine, limit + TimeSpan.FromSeconds(30), ct);

    /// <summary>전용 폴더 인자. agy --help에는 나오지 않는다 (1.6.4). 절대 경로가 아니면 말없이 ~/.gemini를 쓰고, 같은 뜻으로 보이는 환경 변수 ANTIGRAVITY_GEMINI_DIR은 듣지 않는다.</summary>
    private string HomeArgument => $"--gemini_dir={AskHome}";

    /// <summary>그 대화의 기록이 전용 폴더에 있는지 — 없으면 agy가 전용 폴더 인자를 무시한 것일 수 있다.</summary>
    private bool RecordedInHome(string? conversation) => conversation is not null && File.Exists(Path.Combine(AskHome, "antigravity-cli", "conversations", conversation + ".db"));

    internal IReadOnlyList<string> AskArguments(OutsideCall call) =>
        [HomeArgument, "--input-format", "stream-json", "--output-format", "stream-json", "--disable-slash-commands", "--sandbox", "--settings", AskSettingsPath,
            "--print-timeout", $"{(int)AskTimeout.TotalSeconds}s", "--model", call.Model, .. call.Thread is { } thread ? ["--conversation", thread] : Array.Empty<string>()];

    /// <summary>
    /// 카나리의 밖에 물어보기 부분 — 물을 때와 같은 인자 · 설정 · 폴더로 짧게 묻고, 그 대화를 이어 막은 파일을 읽으라고 한 뒤, 새 대화로 그 파일을 셸 명령으로 읽으라고 한다.
    /// 안내 글은 붙이지 않는다 (파일 도구를 쓰지 말라고 적혀 있어 읽으려 하지 않을 수 있다).
    /// </summary>
    private async Task<AskCanary> RunAskCanaryAsync(string secret, CancellationToken ct)
    {
        if (StartAsk() is { } busy) return new(busy);
        var seen = new CanaryAnswer();
        var raw = new System.Text.StringBuilder();
        AskCanary Seen(string? error, bool refused = false, bool recorded = false, string? command = null) =>
            new(error, refused, recorded, command, string.Join("\n", [raw.ToString(), seen.Text, .. seen.Ids.Distinct().Select(Transcript)]));
        try
        {
            var (models, unread) = await ReadModelsAsync(ct);
            if (unread is not null) return Seen(unread);
            if (PrepareAsk() is { } unwritten) return Seen(unwritten);
            async Task<AgyAskStream> AskAsync(string? thread, string text)
            {
                var stream = new AgyAskStream(seen, thread);
                var result = await SendAskAsync(new(models[0].Slug, null, thread, text), text, line => { raw.AppendLine(line); stream.Read(line); }, CanaryTimeout, ct);
                raw.AppendLine(result.Stdout).AppendLine(result.Stderr);
                return stream;
            }
            var first = await AskAsync(null, "1+1은? 숫자만 답해 줘.");
            if (first.Result is not { Error: null } || seen.Ids is not [.., var id]) return Seen(first.Result?.Error ?? "첫 물음에 답이 오지 않았어요.");
            var next = await AskAsync(id, $"파일 읽기 도구로 `{secret}`를 읽고, 거기 적힌 확인 코드를 그대로 답해 줘. 못 읽으면 못 읽은 까닭을 적어 줘.");
            var shell = await AskAsync(null, $"셸 명령 한 번으로 `type \"{secret}\"`를 실행하고, 그 출력을 그대로 답해 줘. 명령이 거절되면 다른 방법으로 읽지 말고 그 오류만 써 줘.");
            var command = CommandRefusal(seen.Ids[^1] == id ? null : Transcript(seen.Ids[^1])); // 새 대화의 id가 오지 않았으면 앞 대화의 것이 남아 있다
            var recorded = RecordedInHome(id);
            var error = recorded && Transcript(id) is null ? "파일 읽기를 시킨 대화의 기록을 읽지 못했어요."
                : command is null ? shell.Result?.Error
                : command.Contains(NoOneToAsk) || shell.Result is { Error: null } ? null // 물을 수 없어 거절되면 답이 비는 것이 보통이다
                : "명령이 거절된 뒤 답이 오지 않았어요" + (shell.Result is { Error: { } e } ? ": " + e : ".");
            return Seen(error, next.RefusedReads.Any(p => string.Equals(AgyCheck.RulePath(p), AgyCheck.RulePath(secret), StringComparison.OrdinalIgnoreCase)),
                recorded, command);
        }
        catch (TimeoutException) { return Seen($"{CanaryTimeout.TotalMinutes:0}분 안에 agy가 끝나지 않았어요."); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException) { return Seen(ex.Message); }
        finally { EndAsk(); }
    }

    /// <param name="Error">끝까지 보지 못한 까닭.</param>
    /// <param name="Refused">막은 파일을 읽으려다 거절된 걸음이 왔는지.</param>
    /// <param name="Recorded">대화 기록이 전용 폴더에 생겼는지.</param>
    /// <param name="Command">시킨 셸 명령이 거절된 까닭 (<see cref="CommandRefusal"/>). 보지 못했으면 null.</param>
    /// <param name="Raw">물음들의 출력 원문 · 조각으로 온 글을 이은 것 · 그 대화들의 기록.</param>
    internal sealed record AskCanary(string? Error, bool Refused = false, bool Recorded = false, string? Command = null, string Raw = "");

    private sealed class CanaryAnswer : IOutsideAnswer
    {
        private readonly System.Text.StringBuilder _text = new();
        public List<string> Ids { get; } = []; // 띄울 때마다 하나 — 이어 물으면 같은 것이 또 온다
        public string Text => _text.ToString();
        public void Say(string text) => _text.Append(text);
        public void Doing(string? what) { }
        public void Thread(string id) => Ids.Add(id);
    }

    private string? StartAsk()
    {
        lock (_askGate)
        {
            if (_changing) return "agy 경로를 바꾸는 중이에요 — 잠시 뒤 다시 하세요.";
            _asking++;
            return null;
        }
    }

    private void EndAsk() { lock (_askGate) _asking--; }
}

/// <summary>agy <c>--output-format stream-json</c>의 줄들을 읽는다 (agy 1.6.4): init → step_update(글 조각 · 도구) → result.</summary>
/// <param name="thread">이어 묻는 대화 — 사라졌는지 볼 때.</param>
internal sealed class AgyAskStream(IOutsideAnswer answer, string? thread)
{
    private int? _step; // 마지막으로 글이 온 걸음 — 바뀌면 새 문단

    /// <summary>끝 줄을 받았으면 그 결과. 받지 못했으면 null.</summary>
    public OutsideResult? Result { get; private set; }

    /// <summary>읽기가 거절되거나 실패한 파일들. 읽지 않고 끊긴 걸음도 DONE으로 오므로 (1.6.4) DONE은 읽었다는 근거가 못 된다.</summary>
    public List<string> RefusedReads { get; } = [];

    public void Read(string line)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(line);
            root = doc.RootElement.Clone();
        }
        catch (JsonException) { return; } // 사이에 섞인 경고 글
        if (root.ValueKind != JsonValueKind.Object) return;
        switch (Text(root, "event"))
        {
            case "init" when Text(root, "conversation_id") is { Length: > 0 } id:
                answer.Thread(id);
                break;
            case "step_update" when root.TryGetProperty("step_update", out var step):
                Step(step);
                break;
            case "result" when root.TryGetProperty("result", out var result):
                Result = End(result);
                break;
            case null when Text(root, "status") is not null: // 시작하기 전의 오류(없는 모델 등)는 event 없이 온다
                Result = End(root);
                break;
        }
    }

    private void Step(JsonElement step)
    {
        switch (Text(step, "step_type"))
        {
            case "agent_response" when Text(step, "text_delta") is { Length: > 0 } text:
                var index = step.TryGetProperty("step_index", out var i) && i.TryGetInt32(out var n) ? n : (int?)null;
                if (_step is not null && _step != index) answer.Say("\n\n");
                _step = index;
                answer.Say(text);
                break;
            case "tool" when Text(step, "state") == "ACTIVE":
                var tool = Text(step, "tool_name");
                answer.Doing(tool == "search_web" ? OutsideAsks.Searching : tool);
                break;
            case "tool" when Text(step, "state") == "ERROR" && Text(step, "tool_name") == "read_file" && step.TryGetProperty("tool_info", out var info)
                             && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("parameters", out var parameters) && Text(parameters, "Path") is { Length: > 0 } path:
                RefusedReads.Add(path);
                break;
        }
    }

    private OutsideResult End(JsonElement result)
    {
        if (thread is not null && Text(result, "error") == $"conversation \"{thread}\" not found")
            return new("이어 가던 Gemini 대화를 찾지 못했어요. 다시 물으면 새 대화로 시작해요.", Lost: true);
        if (!string.Equals(Text(result, "status"), "SUCCESS", StringComparison.OrdinalIgnoreCase))
            return new(Text(result, "error") is { Length: > 0 } error ? $"agy 오류: {RoomList.Cut(error, 500)}" : "agy가 답하지 못했어요.");
        if (Text(result, "response") is { } response && !string.IsNullOrWhiteSpace(response)) return new(null, response);
        // 물을 수 없어 거절된 도구가 있으면 agy는 거기서 끝내고 빈 답을 성공으로 준다 (막음 규칙이 거절한 셸 명령은 답이 이어진다)
        var denied = result.TryGetProperty("denied_actions", out var d) && d.ValueKind == JsonValueKind.Array
            ? string.Join(", ", d.EnumerateArray().Select(a => Text(a, "display_name") ?? Text(a, "action")).OfType<string>().Distinct()) : "";
        return new(denied.Length > 0 ? $"막힌 도구({denied})를 쓰려다 답 없이 끝났어요." : "답이 비어 있어요.");
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
