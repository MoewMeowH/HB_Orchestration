namespace HB.Chat;

/// <summary>앱 MCP(hb-chat) 도구 하나.</summary>
/// <param name="Name">서버 머리 없는 이름 ([McpServerTool]의 Name).</param>
/// <param name="Commands">명령 · 앱 단계에만 — 읽기 방에서는 숨긴다. false면 모든 단계.</param>
/// <param name="Card">호스트가 보고 정한다 (승인 카드 · 사이트 검사). false면 묻지 않는다.</param>
/// <param name="InCodex">Codex 방에도 보이는지.</param>
/// <param name="Role">이 자리의 방에만 보인다 (null이면 모든 방).</param>
/// <param name="Schedule">예약 작업이 연 방에만 보인다.</param>
public sealed record AppTool(string Name, bool Commands, bool Card, bool InCodex = true, RoomRole? Role = null, bool Schedule = false)
{
    /// <summary>지휘자가 부르는 이름 (mcp__hb-chat__…).</summary>
    public string Full => "mcp__" + TerminalMcp.Server + "__" + Name;
}

/// <summary>
/// 앱 MCP 도구 표 — 등록 · 읽기 방 숨김 · 묻지 않는 허용 · 앱 단계 ask 규칙 · Codex 숨김 목록을 모두 여기서 뽑는다.
/// 도구를 더하면 여기에 한 줄 더한다 (빠지면 시험이 떨어진다). 카드 도구의 처리는 <see cref="ToolGate"/>에 따로 있다 — 처리가 없으면 거절된다.
/// </summary>
public static class AppTools
{
    /// <summary>
    /// 도구가 든 형식 (MCP 서버에 등록). IEnumerable&lt;Type&gt;이어야 한다 — 목록 형식이면 WithTools&lt;T&gt;(T target)이 골라져 도구가 하나도 등록되지 않는다.
    /// </summary>
    public static readonly IEnumerable<Type> Types = [typeof(TerminalTools), typeof(BrowserTools), typeof(RoomTools), typeof(MemoryTools), typeof(AgyTools), typeof(RelayTools), typeof(MergeTools), typeof(FileTools), typeof(ScheduleTools), typeof(UserTodoTools)];

    /// <summary>
    /// 도구의 [McpMeta]에 true로 달면 Claude CLI가 그 설명을 ToolSearch로 미루지 않고 처음부터 싣는다.
    /// 사용자가 말하지 않아도 지휘자가 스스로 챙겨야 하는 도구에만 단다 — 달 때마다 모든 방의 시작 토큰이 는다.
    /// </summary>
    public const string AlwaysLoad = "anthropic/alwaysLoad";

    public static readonly IReadOnlyList<AppTool> All =
    [
        new("terminal_start", Commands: true, Card: true),
        new("browser_open", Commands: true, Card: true),
        new("terminal_list", Commands: true, Card: false),
        new("terminal_read", Commands: true, Card: false),
        new("terminal_stop", Commands: true, Card: false),
        new("browser_click", Commands: true, Card: false),
        new("browser_type", Commands: true, Card: false),
        new("browser_key", Commands: true, Card: false),
        new("browser_scroll", Commands: true, Card: false),
        new("browser_resize", Commands: true, Card: false),
        new("browser_screenshot", Commands: true, Card: false),
        new("browser_read", Commands: true, Card: false),
        new("agy_run", Commands: true, Card: true), // 설정에서 켠 방만 (Hidden의 agy)
        // 카드에서 값을 고치는 도구인데 Codex 승인 답은 입력을 바꿀 수 없다
        new(RoomOpen.ToolName, Commands: false, Card: true, InCodex: false, Role: RoomRole.Normal),
        new(RoomRelay.SendTool, Commands: false, Card: true, InCodex: false, Role: RoomRole.Normal),
        new(RoomRelay.LinkTool, Commands: false, Card: true, InCodex: false, Role: RoomRole.Normal),
        new(RoomRelay.SubsTool, Commands: false, Card: false, InCodex: false, Role: RoomRole.Normal),
        new(RoomRelay.MergeTool, Commands: false, Card: false, InCodex: false, Role: RoomRole.Normal), // 프로젝트를 켠 방에서만 된다 (도구가 거절)
        new(RoomRelay.ReportTool, Commands: false, Card: false, InCodex: false, Role: RoomRole.Sub),
        new(ScheduleTools.NotifyTool, Commands: false, Card: false, InCodex: false, Schedule: true),
        new("file_show", Commands: false, Card: true), // 카드는 그림이 아니고 작업 폴더 · 이 방 임시 폴더 · 묻지 않는 폴더(ShownFiles.AllowedFolders) 밖인 파일만
        // 자기 방 기록 · 메모만 다룬다 — 읽기 방에도
        new("room_search", Commands: false, Card: false),
        new("room_read", Commands: false, Card: false),
        new("room_memo_read", Commands: false, Card: false),
        new("room_memo_write", Commands: false, Card: false),
        new(UserTodoTools.ToolName, Commands: false, Card: false), // 자기 방 목록만 — 읽기 방에도
    ];

    /// <summary>묻지 않는 도구 (--allowedTools) — commands면 명령 · 앱 단계 것, 아니면 모든 단계 것 (방 기억). role · schedule을 주면 그 방에만 있는 것도.</summary>
    public static IReadOnlyList<string> Quiet(bool commands, RoomRole? role = null, bool schedule = false) =>
        [.. All.Where(t => !t.Card && t.Commands == commands && (t.Role is null || t.Role == role) && (!t.Schedule || schedule)).Select(t => t.Full)];

    /// <summary>그 방에 보이지 않는 도구. agy는 이 방에서 agy_run을 켰는지, codex는 Codex 지휘자 방인지, role은 총괄 · 하위 관계의 자리, schedule은 예약 작업이 연 방인지.</summary>
    public static IEnumerable<AppTool> Hidden(PermissionLevel level, bool agy, bool codex = false, RoomRole role = RoomRole.Normal, bool schedule = false) =>
        All.Where(t => codex && !t.InCodex || t.Role is { } only && only != role || t.Schedule && !schedule || t.Commands && !ClaudeArgs.RunsCommands(level) || !agy && t.Full == AgyTools.RunTool);
}
