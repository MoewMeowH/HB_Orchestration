using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HB.Chat;

public enum UnityState
{
    /// <summary>에디터에 다시 컴파일을 시키고 기다리는 중.</summary>
    Checking,
    Clean,
    Errors,
    /// <summary>플레이 중이라 시키지 않았다.</summary>
    Playing,
    /// <summary>안전 모드 — 에디터가 뜰 때의 오류만 안다.</summary>
    SafeMode,
    /// <summary>"Enter Safe Mode?" 창에서 멈춰 있다.</summary>
    SafeModePrompt,
    Failed,
    /// <summary>켜져 있지 않다. Pipeline 패키지가 없는 에디터도 CLI가 똑같이 답한다.</summary>
    Off,
    /// <summary>기다려도 준비되지 않았다.</summary>
    Starting,
}

/// <summary>확인 결과. Errors는 앞쪽 일부, Total은 모두 센 수.</summary>
public sealed record UnityResult(UnityState State, IReadOnlyList<string> Errors, int Total, string? Why = null)
{
    public static UnityResult Of(UnityState state, string? why = null) => new(state, [], 0, why);
}

/// <summary>
/// 열려 있는 Unity 에디터에 다시 컴파일을 시켜 오류를 읽는다 (Unity CLI).
/// 뒤에 있는 에디터는 고친 파일을 스스로 읽지 않으므로 시켜야 한다. 플레이 중에는 시키지 않는다 — 스크립트를 다시 올리면 게임 상태가 사라진다.
/// 에디터를 앞으로 띄우지 않는다.
/// </summary>
public sealed partial class UnityCheck
{
    public const int MaxErrors = 20, MaxErrorChars = 300;
    /// <summary>콘솔에서 되읽을 글 수.</summary>
    private const int MaxConsole = 1_000;

    internal AgyRunner Run { get; init; } = AgyRelay.RunProcessAsync;
    /// <summary>에디터가 뜨거나 다시 올리는 중이면 이 간격으로 이만큼 기다린다.</summary>
    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan StartLimit { get; init; } = TimeSpan.FromMinutes(1);
    internal TimeSpan AskLimit { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>CLI가 스스로 그만두는 120초보다 조금 길게.</summary>
    internal TimeSpan CompileLimit { get; init; } = TimeSpan.FromSeconds(130);

    /// <param name="go">에디터를 보기 전(false)과 컴파일을 시키기 직전(true)에 부른다. 거짓을 돌려주면 그만둔다 — 이미 시킨 컴파일은 끝까지 둔다.</param>
    /// <returns>실패도 결과로 돌려준다. go가 그만두게 했거나 앱을 끄면(ct) OperationCanceledException.</returns>
    public async Task<UnityResult> LookAsync(string cli, string project, Func<bool, bool> go, CancellationToken ct)
    {
        try
        {
            var until = DateTime.UtcNow + StartLimit;
            var compiled = false;
            while (true)
            {
                if (!go(false)) throw new OperationCanceledException();
                var again = compiled;
                if (await TryAsync(new Asker(this, cli, project, ct), () => compiled = go(true) ? true : throw new OperationCanceledException()) is { } result) return result;
                if (compiled && !again) until = DateTime.UtcNow + StartLimit; // 컴파일에 쓴 시간은 빼고, 스크립트를 다시 올리는 것을 기다린다
                if (DateTime.UtcNow >= until) return UnityResult.Of(UnityState.Starting);
                await Task.Delay(Poll, ct);
            }
        }
        catch (Unread ex) { return UnityResult.Of(UnityState.Failed, ex.Message); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return UnityResult.Of(UnityState.Failed, "Unity CLI를 실행하지 못했어요: " + Short(ex.Message));
        }
    }

    /// <summary>한 번 본다. 아직 준비되지 않았으면 null.</summary>
    private static async Task<UnityResult?> TryAsync(Asker ask, Action working)
    {
        var status = await ask.StatusAsync();
        if (!Is(status["success"], true))
            switch (Code(status))
            {
                case "STATUS_NO_INSTANCES": return UnityResult.Of(UnityState.Off);
                case "STATUS_PIPELINE_LOAD_PENDING" or "STATUS_NOT_READY": return null;
                case "STATUS_BLOCKED_BY_DIALOG_SAFE_MODE": return UnityResult.Of(UnityState.SafeModePrompt);
                case "STATUS_SAFE_MODE":
                    return Found(UnityState.SafeMode, Items(status, "data", "instances").SelectMany(i => Items(i, "safeMode", "compileErrors")).Select(Line));
                default: throw Unknown(status);
            }
        if (!Items(status, "data", "instances").Any(i => Text(i, "state") == "ready")) return null;

        var editor = await ask.CommandAsync("editor", "status");
        if (Reloading(editor)) return null;
        if (Text(editor, "playMode") is not { } play) throw Unknown(editor);
        if (play != "stopped") return UnityResult.Of(UnityState.Playing);

        working();
        var compiled = await ask.RecompileAsync();
        if (Reloading(compiled)) return null;
        // data.compilationFailed는 고치기 전 값이 남아 있을 때가 있어 보지 않는다
        if (Is(At(compiled, "data", "failed"), true) && Items(compiled, "data", "errors") is { Count: > 0 } errors) return Found(UnityState.Errors, errors.Select(Line));
        if (Is(compiled["success"], true) && Is(At(compiled, "data", "failed"), false)) return UnityResult.Of(UnityState.Clean);
        // 오류가 남은 채 바뀐 것이 없으면 목록 없이 실패한다 — 콘솔에서 읽는다
        return Code(compiled) == "COMMAND_FAILED" && await FromConsoleAsync(ask) is { } left ? left : throw Unknown(compiled);
    }

    /// <summary>콘솔에 남은 지금의 컴파일 오류. 콘솔 기록에는 고쳐진 옛 오류도 쌓여 있어, 에디터가 지금 보이는 오류 수만큼만 끝에서 읽는다.</summary>
    private static async Task<UnityResult?> FromConsoleAsync(Asker ask)
    {
        var truth = At(await ask.CommandAsync("console", "status"), "groundTruth");
        if (!Is(At(truth, "compilationFailed"), true)) return null;
        var shown = At(truth, "consoleErrors") is JsonValue v && v.TryGetValue(out int n) ? n : 0;
        if (shown <= 0) return null;
        var got = await ask.CommandAsync("console", "get", "--level", "error", "--tail", Math.Min(shown, MaxConsole).ToString());
        var lines = Items(got, "entries").Select(e => CompileError().Match(Text(e, "message") ?? "")).Where(m => m.Success)
            .Select(m => $"{m.Groups["file"]}:{m.Groups["line"]} {m.Groups["code"]}: {m.Groups["text"]}").ToList();
        return lines.Count > 0 ? Found(UnityState.Errors, lines) : null;
    }

    [GeneratedRegex(@"^(?<file>[^\r\n]+?)\((?<line>\d+),\d+\): error (?<code>\w+): (?<text>.*)", RegexOptions.Singleline)]
    private static partial Regex CompileError();

    private static UnityResult Found(UnityState state, IEnumerable<string> errors)
    {
        var all = errors.ToList();
        return new(state, [.. all.Take(MaxErrors).Select(Short)], all.Count);
    }

    private static string Line(JsonNode? error) =>
        Text(error, "file") is { Length: > 0 } file ? $"{file}:{At(error, "line")} {Text(error, "code")}: {Text(error, "message")}" : Text(error, "raw") ?? Text(error, "message") ?? "알 수 없는 오류";

    /// <summary>한 줄로, 보이지 않는 글자 없이 — 화면에 보이는 것과 지휘자에게 가는 것이 같게.</summary>
    private static string Short(string text)
    {
        var line = RoomRelay.BreakTags(RoomRelay.Printable(text)).Replace('\n', ' ').Replace('\t', ' ').Trim();
        return line.Length <= MaxErrorChars ? line : line[..MaxErrorChars] + "…";
    }

    /// <summary>스크립트를 다시 올리는 동안에는 에디터가 켜져 있지 않다고 답한다.</summary>
    private static bool Reloading(JsonNode answer) => Code(answer) == "EDITOR_NOT_RUNNING";

    private static string? Code(JsonNode answer) => Text(Items(answer, "errors").FirstOrDefault(), "code");

    private static Unread Unknown(JsonNode answer) =>
        new(Text(Items(answer, "errors").FirstOrDefault(), "message") is { Length: > 0 } said ? Short(said) : "Unity CLI의 답을 알아보지 못했어요");

    private static JsonNode? At(JsonNode? node, params ReadOnlySpan<string> path)
    {
        foreach (var name in path) node = node is JsonObject o ? o[name] : null;
        return node;
    }

    private static IReadOnlyList<JsonNode?> Items(JsonNode? node, params ReadOnlySpan<string> path) => At(node, path) is JsonArray a ? [.. a] : [];
    private static string? Text(JsonNode? node, string name) => At(node, name) is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    private static bool Is(JsonNode? node, bool value) => node is JsonValue v && v.TryGetValue(out bool b) && b == value;

    private sealed class Unread(string why) : Exception(why);

    private sealed class Asker(UnityCheck check, string cli, string project, CancellationToken ct)
    {
        private readonly string[] _common = ["--project-path", project, "--no-banner", "--format", "json"];

        public Task<JsonNode> StatusAsync() => AskAsync(["status", .. _common], check.AskLimit);
        public Task<JsonNode> CommandAsync(params string[] args) => AskAsync(["command", .. _common, .. args], check.AskLimit);
        public Task<JsonNode> RecompileAsync() => AskAsync(["recompile", .. _common], check.CompileLimit);

        private async Task<JsonNode> AskAsync(string[] args, TimeSpan limit)
        {
            AgyProcessResult answer;
            // 작업 폴더는 CLI가 있는 곳 — 임시 폴더는 샌드박스에 갇힌 에이전트도 쓸 수 있어, 거기 둔 파일을 CLI가 집을 수 있다
            try { answer = await check.Run(new(cli, args, Path.GetDirectoryName(cli) ?? ""), limit, ct); }
            catch (TimeoutException) { throw new Unread($"Unity CLI가 {limit.TotalSeconds:0}초 안에 답하지 않았어요"); }
            try { return JsonNode.Parse(answer.Stdout) as JsonObject ?? throw new JsonException(); }
            catch (JsonException) { throw new Unread("Unity CLI의 답을 알아보지 못했어요"); }
        }
    }
}
