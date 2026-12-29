using Microsoft.Extensions.Options;

namespace HB.Chat;

/// <summary>
/// 휴지통. 방은 DeletedAt을 적어 목록 · 검색 · 보내기에서 빼고, 30일이 지나면(또는 휴지통 화면에서 바로) 방 색인과 그 방에 딸린 파일(<see cref="RoomFiles"/>)을 지운다.
/// 세션 기록(~/.claude/projects)은 지우지 않는다 — 사용자 결정 2026-10-28 "추천대로" (대시보드 기록 · 비용 근거가 남는다). 빠른 질문(<see cref="Room.Quick"/>)만 기록까지 지운다.
/// </summary>
public static class Trash
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>완전히 지울 때까지 남은 날 (올림, 0 이상).</summary>
    public static int DaysLeft(Room room, DateTimeOffset now) =>
        room.DeletedAt is { } at ? Math.Max(0, (int)Math.Ceiling((at + KeepFor - now).TotalDays)) : 0;

    /// <summary>
    /// 30일이 지난 방을 지운다: 방 색인에서 빼고 딸린 파일을 지운다. 지운 방 ID 목록.
    /// 방 ID는 12자 16진만 경로에 쓴다 (색인이 손으로 고쳐졌어도 다른 폴더를 지우지 않게). 방 색인을 믿을 수 없으면(<see cref="RoomStore.Untrusted"/>) 아무것도 하지 않는다
    /// — 되살린 목록에는 휴지통에서 방금 꺼낸 방이 아직 휴지통에 있을 수 있다.
    /// </summary>
    /// <param name="worktrees">워크트리 방이 있으면 — 방을 빼기 전에 같은 잠금 안에서 마지막 방이 지워지는 워크트리를 정리 대기에 적는다 (정리는 백그라운드, 적지 못하면 방도 빼지 않고 예외).</param>
    /// <param name="release">색인에서 뺀 방마다, 파일을 지우기 전에.</param>
    public static IReadOnlyList<string> Purge(RoomStore store, string dataFolder, DateTimeOffset now, WorktreeService? worktrees = null,
        Action<Room>? release = null) =>
        store.Untrusted is not null ? [] : Remove(store, dataFolder, r => r.DeletedAt is { } at && now - at >= KeepFor, worktrees, release);

    /// <summary>
    /// 휴지통 즉시 비우기 (4차 C1 — 사용자 희망 "휴지통 즉시 비우기"): 준 방들 중 휴지통에 있는 방만 지운다 — 조건은 잠금 안에서 보므로
    /// 같은 순간 되살린 방은 남는다. "비우기"도 화면에 보인 방 ID만 받는다 — 확인한 범위 밖(그사이 다른 탭이 넣은 방)을 지우지 않게
    ///. 세션 기록은 남김 (4차 결정 C1 "남김").
    /// </summary>
    public static IReadOnlyList<string> DeleteNow(RoomStore store, string dataFolder, IReadOnlyCollection<string> ids, WorktreeService? worktrees = null,
        Action<Room>? release = null) =>
        Remove(store, dataFolder, r => r.DeletedAt is not null && ids.Contains(r.Id), worktrees, release);

    private static IReadOnlyList<string> Remove(RoomStore store, string dataFolder, Func<Room, bool> which, WorktreeService? worktrees, Action<Room>? release)
    {
        if (store.LoadError is not null) return [];
        var before = store.All(); // 세션 ID는 색인에서 빠지면 알 수 없다
        List<string> RemoveRooms() => [.. store.RemoveWhere(which)];
        var removed = worktrees is null ? RemoveRooms() : worktrees.RemoveRooms(which, RemoveRooms);
        var inherited = store.All().SelectMany(r => r.AttachFrom).ToHashSet();
        foreach (var room in before.Where(r => removed.Contains(r.Id)))
        {
            release?.Invoke(room);
            RoomFiles.Delete(dataFolder, room, keepAttachments: inherited.Contains(room.Id));
        }
        return removed;
    }
}

/// <summary>앱에서 방을 완전히 지우는 한 길 (30일 정리 · 휴지통 화면 · 빠른 질문): <see cref="Trash"/>에 더해 그 방이 메모리 · 프로세스로 쥔 것도 놓고 화면에 알린다.</summary>
public sealed class RoomRemover(RoomStore store, IOptions<ChatOptions> options, WorktreeService worktrees, Terminals terminals, AgentBrowser browser,
    RoomEdits edits, UserTodos todos, RoomHub hub, ChatTranscripts transcripts, McpProbe probe, ILogger<RoomRemover> logger)
{
    /// <summary>잡혀 있는 세션 기록을 다시 지워 보는 시간.</summary>
    private static readonly TimeSpan SessionPatience = TimeSpan.FromSeconds(5);

    /// <summary>휴지통에서 30일 지난 방과, 마지막 말이나 밖에 물은 것에서 30일 지난 빠른 질문. 답하거나 밖의 답을 기다리거나 백그라운드 작업이 도는 빠른 질문은 다음에.</summary>
    public IReadOnlyList<string> Purge(DateTimeOffset now)
    {
        var removed = Announce(Trash.Purge(store, options.Value.DataFolder, now, worktrees, room => Release(room)));
        if (store.Untrusted is not null) return removed;
        bool Old(Room r) => now - (r.LastRunAt ?? r.CreatedAt) >= Trash.KeepFor && !hub.OutsideAsks.AskedSince(r.Id, now - Trash.KeepFor);
        var old = store.All().Where(r => r is { Quick: true, DeletedAt: null } && Old(r) && !hub.HasRestingTasks(r.Id));
        return [.. removed, .. old.Where(r => DeleteQuick(r.Id, out _, Old) is null).Select(r => r.Id)];
    }

    /// <summary>빠른 질문을 휴지통을 거치지 않고 지운다. 못 지우는 까닭, 지웠으면 null.</summary>
    /// <param name="left">지웠지만 남은 세션 기록 파일 · 폴더.</param>
    /// <param name="still">지우기 직전에도 맞아야 하는 조건 (30일 정리).</param>
    public string? DeleteQuick(string id, out IReadOnlyList<string> left, Func<Room, bool>? still = null)
    {
        const string busy = "답하는 중이에요 — 중지한 뒤 지우세요.";
        left = [];
        // 못 믿는 목록에는 그 기록을 이어 쓰는 갈래가 빠져 있을 수 있어 기록을 지울 수 없다
        if (store.Untrusted is { } why) return "지금은 지우지 않아요 — " + why;
        if (hub.IsBusy(id)) return busy;
        // 먼저 말을 받지 않게 한다. 그사이 방으로 만든 것은 지우지 않게 저장하는 잠금 안에서 본다
        var marked = false;
        store.Update(id, r => (marked = r is { Quick: true, DeletedAt: null } && still?.Invoke(r) != false) ? r with { DeletedAt = DateTimeOffset.Now } : r);
        if (!marked) return "빠른 질문이 아니에요.";
        if (hub.IsBusy(id)) // 표시하기 직전에 말이 들어왔다
        {
            store.Update(id, r => r with { DeletedAt = null });
            return busy;
        }
        hub.EndRest(id);
        hub.StopShell(id);
        probe.Forget(id);
        var kept = new List<string>();
        Announce(Trash.DeleteNow(store, options.Value.DataFolder, [id], worktrees, room => kept.AddRange(Release(room))));
        left = kept;
        return null;
    }

    public IReadOnlyList<string> DeleteNow(IReadOnlyCollection<string> ids) =>
        Announce(Trash.DeleteNow(store, options.Value.DataFolder, ids, worktrees, room => Release(room)));

    /// <summary>파일을 지우기 전에 — 터미널 · 브라우저가 잡고 있으면 지워지지 않는다. 지우지 못하고 남은 세션 기록을 준다.</summary>
    private List<string> Release(Room room)
    {
        terminals.Forget(room.Id);
        browser.Close(room.Id, "방 삭제");
        edits.Forget(room.Id);
        if (todos.Forget(room.Id) is { } kept) logger.LogWarning("지운 방 {Id}의 부탁한 일을 지우지 못했습니다: {Error}", room.Id, kept);
        hub.ForgetCommands(room.Id);
        hub.CloseSideAsk(room.Id);
        hub.OutsideAsks.Forget(room.Id);
        var left = new List<string>();
        foreach (var session in room.Sessions)
        {
            transcripts.Forget(session);
            if (room.Quick && store.Untrusted is null) left.AddRange(hub.DeleteSession(session, SessionPatience));
        }
        if (left.Count > 0) logger.LogWarning("빠른 질문 {Id}의 세션 기록을 다 지우지 못했습니다: {Left}", room.Id, string.Join(", ", left));
        return left;
    }

    private IReadOnlyList<string> Announce(IReadOnlyList<string> removed)
    {
        foreach (var id in removed) hub.Touch(id);
        return removed;
    }
}
