using System.Globalization;
using HB.Orchestration.Records;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace HB.Orchestration.Dashboard.Pages;

/// <summary>활성 방 하나의 컨텍스트 구성 (전체 화면과 서랍 조각).</summary>
public sealed class RoomContextModel(RoomContextService contexts) : PageModel
{
    public RoomContext Context { get; private set; } = null!;

    /// <summary>옮겨 갈 활성 방 (지금 방 포함).</summary>
    public IReadOnlyList<RoomContext> Others { get; private set; } = [];

    public IActionResult OnGet(string id)
    {
        if (contexts.Find(id) is not { } found) return NotFound();
        Context = found;
        Others = contexts.Active();
        return Page();
    }

    public IActionResult OnGetDrawer(string id) => contexts.Find(id) is { } found ? Partial("_RoomContext", found) : NotFound();

    // ── 화면 글 ─────────────────────────────────────────────────────────────

    public static (string Name, string Css) Look(ContextKind kind) => kind switch
    {
        ContextKind.System => ("Claude Code 기본", "f-sky-soft"),
        ContextKind.Mine => ("내 지침 · 설정", "f-sky"),
        ContextKind.Mcp => ("MCP 도구", "f-violet"),
        ContextKind.Chat => ("대화", "f-accent"),
        ContextKind.Files => ("파일 읽기 · 찾기", "f-warn"),
        ContextKind.Tools => ("명령 · 편집 · 도구", "f-warn-soft"),
        _ => ("에이전트 보고", "f-ok"),
    };

    public static string TitleOf(ChatAppRoomState room) => string.IsNullOrWhiteSpace(room.Title) ? "이름 없는 방" : room.Title;

    /// <summary>막대 한 칸의 너비. 압축되는 곳을 넘긴 방은 전체가 100%가 되게 줄인다.</summary>
    public static string Width(long tokens, RoomContext c) =>
        (tokens * 100.0 / Math.Max(c.Limit, c.Usage?.Total ?? 0)).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public static string Percent(double ratio) => (ratio * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    public static string Ago(ChatAppRoomState room)
    {
        if (room.Running) return "지금 도는 중";
        if (room.LastRunAt is not { } at) return "아직 돌지 않음";
        var past = DateTimeOffset.Now - at;
        return past.TotalMinutes < 1 ? "방금" : past.TotalHours < 1 ? $"{(int)past.TotalMinutes}분 전" : past.TotalDays < 1 ? $"{(int)past.TotalHours}시간 전" : $"{(int)past.TotalDays}일 전";
    }

    /// <summary>막대를 못 보는 사람에게 읽어 줄 글.</summary>
    public static string Describe(RoomContext c) => c.Usage is not { } u ? c.Why ?? "" :
        $"{Percent(c.Fill)} 참. " + string.Join(", ", u.Groups.Select(g => $"{Look(g.Kind).Name} {IndexModel.Short(g.Tokens)}"));
}
