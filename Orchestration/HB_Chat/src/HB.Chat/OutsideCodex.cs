using System.Text.Json.Nodes;

namespace HB.Chat;

/// <summary>
/// 밖에 물어보기의 Codex 한 턴 (<see cref="CodexConductor"/>를 빌린다). 글만 주고받는다 — 파일 · 명령 도구를 모두 끄고, 끄는 이름이 바뀌어 새 도구가 나타나면 멈춘다.
/// </summary>
internal sealed class OutsideCodex(IOutsideAnswer answer, CancellationTokenSource halt) : ICodexTurnHost
{
    /// <summary>
    /// <see cref="CodexConductor.DisabledFeatures"/> 말고도 끄는 도구. 셸만 끄면 view_image 같은 것으로 디스크의 그림 · 글을 읽었다 (0.180.0).
    /// </summary>
    public static readonly IReadOnlyList<string> Disable = ["shell_tool", "unified_exec", "image_generation", "multi_agent", "memories", "view_image", "goals", "sleep_tool"];

    /// <summary>
    /// Codex가 스스로 붙이는 것을 줄인다 — 작업 폴더의 AGENTS.md, 스킬 목록(경로가 든다), 환경(작업 폴더 경로 · 셸 · 날짜 · 시간대)을 뺀다 (0.180.0).
    /// Codex 홈의 개인 지침은 이것으로 빠지지 않아 묻는 칸이 알린다 (<see cref="SendsPersonal"/>).
    /// 다른 AI를 띄우는 도구(spawn_agent)는 <see cref="Disable"/>의 multi_agent로는 빠지지 않아 agents.enabled로 끈다 (0.180.0).
    /// 같이 빠지는 날짜는 <see cref="OutsideAsks.Guide"/>가 알린다.
    /// </summary>
    private static readonly IReadOnlyList<string> Overrides =
        [.. CodexPolicy.Overrides, "project_doc_max_bytes=0", "skills.include_instructions=false", "include_environment_context=false", "agents.enabled=false"];

    /// <summary>글을 주고받는 항목. 그 밖의 것은 도구다 (0.180.0의 ThreadItem).</summary>
    private static readonly HashSet<string> Allowed = ["agentMessage", "reasoning", "userMessage", "webSearch", "contextCompaction", "plan"];

    /// <summary>
    /// Codex 홈의 개인 지침이 같이 나가는지 — AGENTS.override.md에 글이 있으면 그것, 없으면 AGENTS.md가 나가고 빈칸뿐이면 나가지 않는다 (0.180.0).
    /// 있는데 읽지 못하면 나간다고 본다.
    /// </summary>
    public static bool SendsPersonal(string codexHome) => new[] { "AGENTS.override.md", "AGENTS.md" }.Any(name =>
    {
        try { return File.ReadLines(Path.Combine(codexHome, name)).Any(line => !string.IsNullOrWhiteSpace(line)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    });

    private static readonly CodexMcp.ServerSet NoServers = CodexMcp.Build(PermissionLevel.Read, null, false, null, []);

    // 알림은 stdout 읽기 작업 하나에서만 온다
    private readonly List<string> _said = [];
    private string? _item;
    private string? _blocked;

    /// <param name="folder">빈 작업 폴더.</param>
    /// <param name="codexHome">세션 기록이 있는 곳 — 이어 가던 대화가 사라졌는지 볼 때.</param>
    public static async Task<OutsideResult> AskAsync(OutsideCall call, IOutsideAnswer answer, string folder, string codexHome, CodexProcessStarter start, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        using var halt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var host = new OutsideCodex(answer, halt);
        var spec = new CodexTurnSpec(folder, call.Model, call.Effort, "never", "read-only", call.Thread, OutsideAsks.Guide(DateOnly.FromDateTime(DateTime.Now)), call.Text, Overrides, NoServers.Env) { Disable = Disable };
        var outcome = await CodexConductor.RunAsync(spec, host, start, halt.Token);
        ct.ThrowIfCancellationRequested();
        if (host._blocked is { } tool) return new($"Codex가 막아 둔 도구({tool})를 쓰려고 해 멈췄어요. 다시 물으면 새 대화로 시작해요.", Lost: true);
        if (outcome.Result.Ok) return new(null, host._said.Count > 0 ? string.Join("\n\n", host._said) : null); // 중간에 하는 말만 했으면 흘러온 그 글을 둔다
        // 인증 · 설정 오류로 못 연 것이면 대화는 그대로 두고, 세션 기록이 정말 없을 때만 잊는다
        return outcome.ResumeError is not null && CodexThreads.RolloutExists(codexHome, call.Thread!) == false
            ? new("이어 가던 Codex 대화를 찾지 못했어요. 다시 물으면 새 대화로 시작해요.", Lost: true)
            : new(outcome.Result.Error ?? "Codex가 답하지 못했어요.");
    }

    public (JsonObject? Config, IReadOnlySet<string> Expected, string? Refusal) ShapeConfig(JsonObject effective)
    {
        var (config, _, refusal) = CodexMcp.Shape(effective, NoServers, PermissionLevel.Read, null);
        return (config, new HashSet<string>(), refusal);
    }

    public void OnTurnStarted(string threadId) => answer.Thread(threadId);

    public Task<JsonNode> OnServerRequestAsync(string method, JsonObject p, CancellationToken ct) => Task.FromResult(CodexConductor.DeclineFor(method)!);

    public void OnNotification(string method, JsonObject p)
    {
        var item = p["item"] as JsonObject;
        var type = (string?)item?["type"];
        switch (method)
        {
            case "item/agentMessage/delta" when (string?)p["delta"] is { Length: > 0 } delta:
                var id = (string?)p["itemId"];
                if (_item is not null && _item != id) answer.Say("\n\n");
                _item = id;
                answer.Say(delta);
                break;
            case "item/started" or "item/completed" when type is not null && !Allowed.Contains(type):
                _blocked ??= type;
                halt.Cancel();
                break;
            case "item/started" when type == "webSearch":
                answer.Doing(OutsideAsks.Searching);
                break;
            // commentary는 일하는 중간에 하는 말이라 끝난 답에서 뺀다
            case "item/completed" when type == "agentMessage" && (string?)item!["phase"] != "commentary":
                if ((string?)item["text"] is { Length: > 0 } text) _said.Add(text);
                break;
            case "error" when p["willRetry"]?.GetValueKind() == System.Text.Json.JsonValueKind.True:
                answer.Doing($"Codex 재시도 ({(string?)p["error"]?["message"]})");
                break;
        }
    }
}
