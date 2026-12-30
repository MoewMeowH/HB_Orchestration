using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>하위 방의 마지막 보고. Kind는 보이는 이름 (<see cref="RoomRelay.KindName"/>), Blocked는 눈에 띄게 보일 것(막힘 · 합치지 않음), Delivered가 false면 아직 총괄 방에 전하지 않은 것.</summary>
public sealed record SubReportJson(string Kind, bool Blocked, string Text, DateTimeOffset At, bool Delivered);

/// <summary>현황판 한 줄. Ahead는 워크트리가 시작 커밋보다 앞선 커밋 수 — 워크트리 방이 아니거나 git이 답하지 않으면 null. 실행 상태는 방 목록(RoomRow)의 것을 쓴다.</summary>
public sealed record SubRoomJson(string Id, string Title, string LevelName, string? Branch, int? Ahead, bool Merging, SubReportJson? Report);

/// <summary>총괄 방의 하위 방 현황판. Wake가 false면 보고가 와도 총괄 방을 깨우지 않는다.</summary>
public sealed record SubRoomsJson(bool Wake, IReadOnlyList<SubRoomJson> Rooms);

/// <summary>보고 없이 답을 끝내고 멈춘 작업방. Key는 그 답마다 다르다 (화면이 치운 것을 기억한다). Text는 마지막 답, Failed면 실패한 까닭.</summary>
public sealed record SubStoppedJson(string Key, string Text, bool Failed);

/// <summary>사용자를 기다리는 작업방 하나: 답을 기다리는 카드나 멈춘 답.</summary>
public sealed record SubWaitJson(string Id, string Title, IReadOnlyList<ApprovalView> Approvals, IReadOnlyList<QuestionView> Questions, SubStoppedJson? Stopped);

/// <summary>총괄 방 곁칸의 하위 방 현황판 (React 화면). 모델을 부르지 않는다 — 하위 방을 더하고 빼기, 보고 전하기 · 깨우기만 바꾼다.</summary>
public sealed partial class RoomModel
{
    public async Task<IActionResult> OnGetSubRoomsJson(string id, [FromServices] WorktreeGit git)
    {
        if (!Load(id)) return NotFound();
        var ct = HttpContext.RequestAborted;
        var rows = await Task.WhenAll(hub.SubRooms(id).OrderBy(r => r.CreatedAt).Select(async r => new SubRoomJson(
            r.Id, RoomList.TitleOf(r, transcripts.Read(r.SessionId)), RoomRules.LevelName(r.Level), r.Worktree?.Branch,
            r.Worktree is { } wt ? await git.AheadAsync(wt.Root, wt.BaseCommit, ct) : null, r.Merging,
            r.Report is { } p ? new(RoomRelay.KindName(p.Kind), p.Kind is RoomReportKind.Blocked or RoomReportKind.NotMerged, p.Text, p.At, p.DeliveredAt is not null) : null)));
        return Json(new SubRoomsJson(!Room.WakeOff, rows));
    }

    /// <summary>프로젝트의 작업방 가운데 사용자를 기다리는 것 — 총괄 화면이 그 자리에서 답하게 모아 보인다. 답은 그 작업방의 처리기로 간다.</summary>
    public IActionResult OnGetSubWaitsJson(string id)
    {
        if (!Load(id)) return NotFound();
        if (!Room.ProjectOn) return Json(Array.Empty<SubWaitJson>());
        return Json(hub.SubRooms(id).OrderBy(r => r.CreatedAt).Select(r =>
        {
            var (approvals, questions) = hub.OpenCardsOf(r.Id);
            var transcript = transcripts.Read(r.SessionId);
            return new SubWaitJson(r.Id, RoomList.TitleOf(r, transcript), approvals, questions, approvals.Count + questions.Count > 0 ? null : StoppedOf(r, transcript));
        }).Where(w => w.Stopped is not null || w.Approvals.Count + w.Questions.Count > 0).ToList());
    }

    /// <summary>총괄 화면에 보일 마지막 답 길이 (글자) — 넘으면 그 방에서 본다.</summary>
    private const int StoppedChars = 4_000;

    /// <summary>답을 끝내고 쉬는데 그 답에서 보고하지 않은 작업방 — 총괄 방은 그것을 모른다. 사용자가 중지한 것은 빼고.</summary>
    private SubStoppedJson? StoppedOf(Room room, ChatTranscript? transcript)
    {
        // 한도가 풀리면 잇기로 한 방은 기다릴 것이 없다
        if (room is { Merging: true } or { Cut.ReserveAt: not null } || hub.HasRestingTasks(room.Id)) return null;
        if (hub.StateOf(room.Id) is not { Now: RoomNow.Idle }) return null;
        var key = $"{room.Id}:{room.Cut?.Id ?? room.LastRunAt?.ToUnixTimeMilliseconds().ToString()}";
        // 보고했어도 — 그 뒤에 온 말이 시작도 못 했을 수 있다
        if ((room.Cut is { } cut ? RoomHub.CutText(cut) : room.LastError) is { } error) return new(key, error, Failed: true);
        if (hub.WhyUnsent(room.Id) is { } unsent) return new(key + ":unsent", unsent, Failed: true);
        if (room.LastRunAt is null || room.Stopped || RoomList.Reported(room)) return null;
        var asked = RoomList.LastAsk(transcript);
        var said = (transcript is { FormatError: null } ? transcript.Entries : []).LastOrDefault(e => e.Speaker == ChatSpeaker.Conductor && !e.Narration && e.Line > (asked?.Line ?? 0));
        var text = said is null ? "" : RoomList.WithoutStickers(said.Text).Trim();
        return new(key, text.Length > StoppedChars ? RoomList.Cut(text, StoppedChars) + "…" : text, Failed: false);
    }

    /// <summary>전하지 않은 보고를 지금 총괄 방에 — 깨우기를 껐거나 중지한 뒤여도.</summary>
    public IActionResult OnPostSubReports(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return hub.DeliverReports(id, force: true) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }

    /// <summary>보고가 오면 총괄 방을 깨울지. 켜면 밀린 보고도 전한다.</summary>
    public IActionResult OnPostSubWake(string id, bool on)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        try { store.Update(id, r => r with { WakeOff = !on }); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return BadRequest($"바꾸지 못했어요: {ex.Message}");
        }
        hub.Touch(id);
        if (on) hub.DeliverReports(id);
        return new JsonResult(new { ok = true });
    }

    /// <summary>새 하위 방에 채우는 추론 강도 — 총괄보다 한 단계 가볍게. 그 방에서 바꿀 수 있다.</summary>
    private const string NewSubEffort = "medium";

    /// <summary>빈 하위 방을 새로 만든다 — 작업 폴더 · 권한 · 모델은 총괄 방과 같게. 제목은 꼭 받는다 (첫 말을 총괄 방이 보내면 목록에 "새 방"으로만 남는다).</summary>
    public async Task<IActionResult> OnPostSubNew(string id, string? title, bool worktree = false)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } lead) return NotFound();
        var (clean, bad) = RoomList.CleanTitle(title);
        if ((RoomHub.WhyNotLead(lead) ?? bad ?? (clean is null ? "하위 방 제목을 적어 주세요." : null)) is { } not) return BadRequest(not);
        if (options.Value.WorkspacePath(lead.Workspace) is null) return BadRequest("허용 목록에 없는 작업 폴더예요.");
        // 저장 직전에 총괄 방을 다시 본다 — 워크트리를 만드는 동안 지웠거나 하위 방이 됐거나 권한을 내렸을 수 있다
        Room Shape(Room r)
        {
            var now = store.Get(id);
            if (RoomHub.WhyNotLead(now) is { } why) throw new InvalidOperationException(why);
            return r with { IsSub = true, Lead = id, Level = now!.Level, AskRunMode = now.AskRunMode, McpOff = now.McpOff };
        }
        try
        {
            var (room, error) = worktree
                ? await worktrees.CreateRoomAsync(lead.Workspace, lead.Level, lead.Model, clean, NewSubEffort, codex: false, Shape, create => hub.SaveSub(id, create))
                : (hub.SaveSub(id, () => store.Create(lead.Workspace, lead.Level, lead.Model, clean, effort: NewSubEffort, shape: Shape)), null);
            if (room is null) return BadRequest(error!);
            hub.Touch(room.Id);
            hub.Touch(id);
            return new JsonResult(new { ok = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return BadRequest($"만들지 못했어요: {ex.Message}");
        }
    }

    /// <summary>있는 방을 하위 방으로 넣는다.</summary>
    public IActionResult OnPostSubLink(string id, string? room) => Relate(id, room, hub.Link);

    /// <summary>하위 방을 뺀다 — 방과 대화는 남는다.</summary>
    public IActionResult OnPostSubUnlink(string id, string? room) => Relate(id, room, hub.Unlink);

    private IActionResult Relate(string id, string? room, Func<string, string, string?> change)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null || room is null || !RoomStore.IsRoomId(room)) return NotFound();
        return change(id, room) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }
}
