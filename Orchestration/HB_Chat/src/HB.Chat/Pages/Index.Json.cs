using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HB.Chat.Pages;

/// <summary>방 목록 칸에 방 줄 말고 보일 것 (JSON). CliBanner는 claude CLI 판을 확인하라는 띠 (없으면 null). Terminal · Rider는 이 PC에 있는지 (우클릭 메뉴의 항목).</summary>
public sealed record SideJson(int Trash, string? CliBanner, bool Terminal, bool Rider, RebuildJson? Rebuild);

/// <summary>한도 창 하나 — Text는 "42%" 같은 보일 글, Level은 warn · err (낮으면 null). Pace는 언제 바닥날지 어림한 글 (모르면 null), RunsOut은 초기화 전에 바닥날 것 같은지.</summary>
public sealed record LimitWindowJson(string Label, string Text, string? Level, double Percent, string Reset, string? Pace, bool RunsOut);

/// <summary>한도 출처 하나 (Claude · Codex · AGY). Missing은 받은 값이 없을 때의 안내, Summary는 접힌 줄에 보일 창.</summary>
public sealed record LimitSourceJson(string Name, string? Plan, bool UsingOverage, bool Stale, string? Missing, IReadOnlyList<LimitWindowJson> Summary,
    IReadOnlyList<LimitWindowJson> Windows, int? ResetCredits, DateTimeOffset? At, string? From);

public sealed record LimitAlertJson(string Id, string Title, string Text, string? Level);

/// <summary>방 하나의 컨텍스트 — CompactAt은 자동으로 압축되는 곳(어림), Percent는 거기까지 찬 정도.</summary>
public sealed record RoomContextJson(string Room, string Title, long Tokens, long CompactAt, double Percent, DateTimeOffset? At);

/// <summary>구독 한도 (JSON). Contexts는 방마다 컨텍스트, 압축에 가까운 차례로.</summary>
public sealed record LimitsJson(IReadOnlyList<LimitSourceJson> Sources, IReadOnlyList<LimitAlertJson> Alerts, IReadOnlyList<RoomContextJson> Contexts);

/// <summary>새 방을 만들 수 있는 작업 폴더 — Codex는 Codex 방도 되는지.</summary>
public sealed record HomeWorkspaceJson(string Name, string Path, bool Codex);

/// <summary>워크트리를 남겼다 · 정리하지 못했다는 알림.</summary>
public sealed record WorktreeNoticeJson(string Id, string Path, string Text);

/// <summary>첫 화면 (JSON): 방 색인 알림과 새 방에서 고를 것.</summary>
public sealed record HomeJson(string? LoadError, bool ListLost, string? BrokenRooms, IReadOnlyList<WorktreeNoticeJson> Notices,
    IReadOnlyList<HomeWorkspaceJson> Workspaces, IReadOnlyList<LevelJson> Levels, IReadOnlyList<OptionJson> Models, string DefaultModel, IReadOnlyList<OptionJson> Efforts,
    IReadOnlyList<OptionJson> CodexModels, IReadOnlyList<OptionJson> CodexEfforts, string WorktreeFolder);

public sealed record TrashRoomJson(string Id, string Title, DateTimeOffset DeletedAt, int DaysLeft);

public sealed record TrashJson(IReadOnlyList<TrashRoomJson> Rooms);

/// <summary>하위 방으로 고를 방 하나. Why는 넣을 수 없는 까닭 (null이면 넣을 수 있다), WillAsk는 넣으면 그 방도 외부 요청 전에 묻게 바뀌는지.</summary>
public sealed record SubPickJson(string Id, string Title, string Workspace, string LevelName, string? Why, bool WillAsk);

/// <summary>React 첫 화면 · 방 목록 · 휴지통의 JSON.</summary>
public sealed partial class IndexModel
{
    private JsonResult Json(object value)
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(value, JsonSerializerOptions.Web);
    }

    public override void OnPageHandlerExecuted(PageHandlerExecutedContext context) => JsonPosts.Answer(context, () => Error, _ => (null, false));

    public IActionResult OnGetSideJson([FromServices] CliVersions cli, [FromServices] Launcher launcher, [FromServices] AppRebuild rebuild) =>
        Json(new SideJson(store.All().Count(r => r.DeletedAt is not null), CliVersions.Banner(cli.Read()), launcher.FindTerminal() is not null, launcher.FindRider() is not null,
            rebuild.Available ? new(rebuild.Started, rebuild.Result) : null));

    public async Task<IActionResult> OnGetLimitsJson()
    {
        await WaitCodexAsync();
        var now = DateTimeOffset.Now;
        var sources = new (string Name, LimitSnapshot? Value)[] { ("Claude", limits.Claude()), ("Codex", limits.Codex(now)), ("AGY", limits.Agy()) };
        limits.CheckAlerts([.. sources.Select(s => s.Value)]);
        return Json(new LimitsJson([.. sources.Select(s => Source(s.Name, s.Value, now))],
            [.. (limits.Alerts?.Active(now) ?? []).Select(a => new LimitAlertJson(a.Id, a.Title, a.Text, LimitText.Level(a.Level)))], Contexts()));
    }

    /// <summary>방마다 컨텍스트. 휴지통 방과 값을 모르는 방(Codex · 아직 안 돈 방) · 빠른 질문 · 목록에 없는 예약 방은 뺀다.</summary>
    private IReadOnlyList<RoomContextJson> Contexts() =>
        [.. from r in store.All()
            where r is { DeletedAt: null, Quick: false, OffList: false } && r.ContextTokens is > 0
            let at = ContextUse.CompactAt(r, options.Value.AutoCompactWindow)
            where at is > 0
            let percent = r.ContextTokens!.Value * 100.0 / at.Value
            orderby percent descending
            select new RoomContextJson(r.Id, r.Title ?? TitleOf(r), r.ContextTokens!.Value, at.Value, Math.Min(100, percent), r.LastRunAt)];

    private LimitSourceJson Source(string name, LimitSnapshot? s, DateTimeOffset now)
    {
        if (s is null || s.Windows.Count == 0) return new(name, s?.Plan, s?.UsingOverage == true, s?.IsStale(now) == true, LimitText.Missing(name), [], [], null, null, null);
        LimitWindowJson Window(LimitWindow w)
        {
            var shown = LimitText.Shown(w, now);
            var pace = limits.Pace.Forecast(s.Source, w, s.At, now);
            return new(w.Label, LimitText.Percent(shown, w, now, name == "AGY"), LimitText.Level(shown), Math.Clamp(shown ?? 0, 0, 100), LimitText.Reset(w.ResetsAt, now),
                LimitText.Pace(pace, w, now), pace?.RunsOutAt is not null);
        }
        var summary = LimitText.InSummary(name, s, now).ToList();
        var windows = s.Windows.Select(w => (InSummary: summary.Contains(w), Json: Window(w))).ToList(); // 어림은 창마다 한 번만
        return new(name, s.Plan, s.UsingOverage == true, s.IsStale(now), null, [.. windows.Where(w => w.InSummary).Select(w => w.Json)], [.. windows.Select(w => w.Json)],
            s.ResetCredits, s.At, s.From switch { LimitSnapshot.FromAccount => "계정 조회", LimitSnapshot.FromRollout => "세션 기록", _ => null });
    }

    public IActionResult OnGetHomeJson()
    {
        var o = options.Value;
        return Json(new HomeJson(LoadError, RoomListLost, BrokenRooms, [.. WorktreeNotices.Select(n => new WorktreeNoticeJson(n.Id, n.Path, n.Text))],
            [.. o.AllWorkspaces.Select(w => new HomeWorkspaceJson(w.Name, w.Path, codexSettings.Allowed(w.Name)))],
            [.. Enum.GetValues<PermissionLevel>().Select(l => new LevelJson(l.ToString(), RoomRules.LevelName(l), RoomRules.Describe(l, o.AskAppWrites)))],
            [.. o.ModelList.Select(m => new OptionJson(m, m))], o.DefaultModel,
            [new("", RoomEffort.Name(null)), .. RoomEffort.Levels.Select(e => new OptionJson(e, RoomEffort.Name(e)))],
            [new("", "Codex 기본 모델"), .. CodexModelList.Select(m => new OptionJson(m.Slug, m.Name))],
            [new("", "Codex 기본 강도"), .. CodexModels.Efforts.Select(e => new OptionJson(e, e))], o.WorktreeFolder));
    }

    /// <summary>
    /// 하위 방으로 고를 방들 — 넣을 수 있는 것 먼저, 최근 쓴 차례. lead가 있으면 그 총괄 방 기준(이미 딸린 방은 뺀다), 없으면 이 권한으로 새로 만들 총괄 방 기준.
    /// </summary>
    public IActionResult OnGetSubPickJson(string? lead, PermissionLevel level)
    {
        var from = lead is null ? new Room { Id = "", SessionId = "", Workspace = "", Level = level, Model = "", CreatedAt = default } : store.Get(lead);
        if (from is null) return NotFound();
        return Json(store.All().Where(r => r is { DeletedAt: null, Quick: false, OffList: false } && r.Id != from.Id && r.Lead != from.Id)
            .Select(r => (Room: r, Why: hub.WhyNotLink(from, r)))
            .OrderBy(x => x.Why is not null).ThenByDescending(x => x.Room.LastRunAt ?? x.Room.CreatedAt)
            .Select(x => new SubPickJson(x.Room.Id, TitleOf(x.Room), x.Room.Workspace, RoomRules.LevelName(x.Room.Level), x.Why, from.AskRunMode && !x.Room.AskRunMode)).ToList());
    }

    public IActionResult OnGetTrashJson()
    {
        var now = DateTimeOffset.Now;
        return Json(new TrashJson([.. store.All().Where(r => r.DeletedAt is not null).OrderByDescending(r => r.DeletedAt)
            .Select(r => new TrashRoomJson(r.Id, TitleOf(r), r.DeletedAt!.Value, Trash.DaysLeft(r, now)))]));
    }
}
