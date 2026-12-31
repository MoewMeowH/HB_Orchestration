using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using HB.Orchestration.ChatUi;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SessionFile = HB.Orchestration.Records.ClaudeSessionsService.SessionFile;
using McpServer = HB.Orchestration.Shared.SessionState;

namespace HB.Chat.Pages;

/// <summary>
/// 세션 하나. 아직 읽지 않은 칸은 null이다: Folder부터 Bad까지는 요약, Title과 Messages는 본문을 읽어야 안다.
/// App은 이 앱의 방이 쓰는 세션, Room은 눌러서 갈 방 (휴지통에 있으면 null). PastRoom은 이 세션을 되돌리기 전까지 쓰던 방. Estimated · Contested는 추정으로 이은 실행과 겹쳐서 잇지 않은 호출.
/// </summary>
public sealed record SessionRowJson(string Id, string? Title, string? Folder, string? Dir, DateTimeOffset At, long Bytes, int? Messages, int? Runs, int Estimated, int Contested, int Bad, string? Problem,
    bool App, string? Room, string? PastRoom);

/// <summary>세션을 연 폴더와 그 폴더의 세션 수 (읽은 것만 센다).</summary>
public sealed record SessionFolderJson(string Name, string Dir, int Count);

/// <summary>떠 있는 MCP 서버 (Claude Code 세션마다 하나). Old는 깔린 서버와 다른 빌드.</summary>
public sealed record McpServerJson(int Pid, string Folder, string? Dir, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, DateTimeOffset? Build, bool Old, string Runs);

/// <summary>세션 목록 한 쪽. All은 모든 세션 수, Count는 거른 뒤, Unread는 아직 읽지 않은 수, Error는 기록 폴더를 읽지 못한 까닭.</summary>
public sealed record SessionListJson(string Root, string? Error, int All, int Count, int Unread, int Page, int Pages, IReadOnlyList<SessionFolderJson> Folders, IReadOnlyList<SessionRowJson> Sessions,
    IReadOnlyList<McpServerJson> Servers);

/// <summary>"기록" 화면의 세션: Claude Code 세션 기록을 읽기만 한다.</summary>
public sealed partial class SessionsModel(IOptions<RecordReadOptions> options, SessionScan scan, ClaudeSessionsService sessions, CallLogCache log, VerdictLogCache verdicts, SubagentResultsService agents,
    RoomContextService contexts, ModesConfigService modes, RoomStore store, StickerCatalog stickers) : PageModel
{
    private const string NoSession = "세션 기록을 찾지 못했어요. 지워졌거나 아직 첫 말을 나누지 않은 세션이에요.";

    /// <summary>방 목록을 믿을 수 없으면 어느 세션이 빠른 질문인지 알 수 없다 — 폰에는 아무것도 주지 않는다.</summary>
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (OnPhone && store.Untrusted is not null) context.Result = StatusCode(StatusCodes.Status503ServiceUnavailable, "방 목록을 읽지 못해 세션을 보이지 않아요. PC에서 확인하세요.");
    }

    /// <param name="folder">이 폴더(전체 경로)에서 연 세션만.</param>
    /// <param name="p">쪽 (1부터). 벗어나면 가까운 쪽.</param>
    public IActionResult OnGetListJson(string? folder = null, int p = 1)
    {
        if (Calls() is not { } calls) return Unreadable();
        var look = scan.See(calls);
        var (rooms, hidden) = (Rooms(), Hidden());
        var files = look.Files.Where(f => !hidden.Contains(f.SessionId)).ToList();
        var folders = files.Select(f => look.Of(f)?.Cwd).Where(d => !string.IsNullOrEmpty(d)).GroupBy(d => d!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SessionFolderJson(FolderName.Of(g.Key), g.Key, g.Count())).OrderByDescending(f => f.Count).ThenBy(f => f.Dir, StringComparer.OrdinalIgnoreCase).ToList();
        var matched = string.IsNullOrEmpty(folder) ? files : files.Where(f => string.Equals(look.Of(f)?.Cwd, folder, StringComparison.OrdinalIgnoreCase)).ToList();
        var size = Math.Max(1, options.Value.ClaudeSessionLimit);
        var pages = Math.Max(1, (matched.Count + size - 1) / size);
        var page = Math.Clamp(p, 1, pages);
        var shown = matched.Skip((page - 1) * size).Take(size).ToList();
        scan.ReadRest(look, shown);
        return Json(new SessionListJson(sessions.Root, look.Error, files.Count, matched.Count, files.Count(f => look.Of(f) is null), page, pages, folders, [.. shown.Select(f => Row(f, look, rooms))], Servers()));
    }

    private SessionRowJson Row(SessionFile file, SessionScan.Look look, ILookup<string, Room> rooms)
    {
        var (session, label, room) = (look.Of(file), scan.LabelOf(file), RoomOf(rooms, file.SessionId));
        var links = session is null ? [] : look.Links[session];
        return new(file.SessionId, room?.Title ?? label?.Title, session is null ? null : FolderName.Of(session.Cwd), session?.Cwd, file.WriteUtc, file.Bytes, label?.Messages,
            session is null ? null : ChatRoomService.RunIdsFor(session, look.Links).Count, links.Count(l => l.Kind == RunLinkKind.Estimated), links.Count(l => l.Kind == RunLinkKind.Contested),
            session?.UnknownLines ?? 0, session?.FormatError, room is not null, OpenRoom(room), PastRoom(file.SessionId));
    }

    /// <summary>실행이 이어진 세션. 아직 읽는 중이라 모르면 Session이 null이고 Unread가 남아 있다.</summary>
    public IActionResult OnGetRunJson(string? run)
    {
        if (run is null) return NotFound("실행 번호가 없어요.");
        if (Calls() is not { } calls) return Unreadable();
        var look = scan.See(calls);
        var found = ChatRoomService.RunRooms([.. look.Read.Values], look.Links).GetValueOrDefault(run);
        // 확정이 아니면 아직 읽지 않은 기록에 더 확실한 세션이 있을 수 있다
        if (look.Unread > 0 && !look.Links.Values.Any(links => links.Exists(l => l.Kind == RunLinkKind.Confirmed && l.RunId == run))) found = null;
        var waiting = scan.Waiting(look); // 이미 읽은 세션이 그 뒤에 부른 실행일 수도 있다
        if (found is null && waiting > 0)
        {
            var start = calls.Where(c => c.RunId == run).Select(c => c.Timestamp.UtcDateTime).DefaultIfEmpty().Min();
            scan.ReadRest(look with { Files = [.. look.Files.OrderBy(f => f.WriteUtc < start).ThenBy(f => f.WriteUtc)] }, []); // 실행한 뒤 처음 멈춘 세션일 때가 많다
        }
        return Json(new SessionOfRunJson(found is null || Hidden().Contains(found.SessionId) ? null : found.SessionId, waiting, look.Files.Count));
    }

    /// <summary>지금 살아 있는 서버만. 강제로 끝난 서버가 남긴 파일은 건너뛴다 — 이 화면은 아무것도 지우지 않는다.</summary>
    private IReadOnlyList<McpServerJson> Servers()
    {
        var current = modes.CurrentServerBuild;
        return [.. SessionFiles.ReadAll(SessionFiles.FolderFor(options.Value.ResolvedLogPath)).Where(IsAlive).OrderByDescending(s => s.StartedAt).Select(s => new McpServerJson(s.Pid,
            FolderName.Of(s.ProjectDir), s.ProjectDir, s.StartedAt, s.UpdatedAt, s.ServerBuild,
            current is { } newest && s.ServerBuild is { } build && (newest - build).Duration() > TimeSpan.FromSeconds(2),
            // 이름을 바꾸기 전의 모드도 지금 이름으로 묶는다
            string.Join(" · ", s.Runs.GroupBy(r => ModeNames.Normalize(r.Key)!, StringComparer.OrdinalIgnoreCase).Select(g => (Mode: g.Key, Used: g.Sum(r => r.Value)))
                .Where(m => m.Used > 0).OrderBy(m => m.Mode, StringComparer.OrdinalIgnoreCase).Select(m => $"{m.Mode} {m.Used}"))))];
    }

    /// <summary>같은 번호를 다른 프로그램이 다시 쓰는 경우는 켜진 때로 가린다.</summary>
    private static bool IsAlive(McpServer state)
    {
        try
        {
            using var process = Process.GetProcessById(state.Pid);
            return !process.HasExited && (process.StartTime - state.StartedAt.LocalDateTime).Duration() < TimeSpan.FromMinutes(1);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    // ── 방 ─────────────────────────────────────────────────────────────────

    private ILookup<string, Room> Rooms() => store.All().ToLookup(r => r.SessionId, StringComparer.OrdinalIgnoreCase);

    private static Room? RoomOf(ILookup<string, Room> rooms, string session) => rooms[session].FirstOrDefault();

    private string? PastRoom(string session) => OpenRoom(store.All().FirstOrDefault(r => r.PastSessions?.Contains(session, StringComparer.OrdinalIgnoreCase) == true));

    private static string? OpenRoom(Room? room) => room is { DeletedAt: null } ? room.Id : null;

    /// <summary>빠른 질문은 폰에 없는 방이다 — 그 대화가 세션 기록으로 보이지도 않게 한다.</summary>
    private HashSet<string> Hidden() => OnPhone ? store.QuickSessions() : [];

    private bool OnPhone => HttpContext.RequestServices.GetService<RemoteGate>()?.IsRemote(HttpContext) == true;

    // ── 답 ─────────────────────────────────────────────────────────────────

    private IReadOnlyList<CallRecord>? Calls()
    {
        try { return log.All; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private ObjectResult Unreadable() => StatusCode(StatusCodes.Status503ServiceUnavailable, "실행 기록 파일을 읽지 못했어요.");

    private JsonResult Json(object value)
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(value, JsonSerializerOptions.Web);
    }
}

/// <summary>실행이 이어진 세션. Unread · All은 찾는 동안 보일 진행.</summary>
public sealed record SessionOfRunJson(string? Session, int Unread, int All);
