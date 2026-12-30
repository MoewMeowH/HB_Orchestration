namespace HB.Chat;

/// <summary>
/// 쉬는 동안 대화 요약: 긴 대화는 답하는 도중에 압축이 걸려 몇 분씩 멈춘다. 답이 끝나고 한동안 말이 없으면 앱이 먼저 /compact를 보낸다.
/// 앱이 건 것이라 방 목록 · 알림에는 쉬는 방으로 두고(<see cref="Live.Quiet"/>), 앞 답의 끝 · 상태를 바꾸지 않는다. 그 사이 온 말은 요약이 끝난 뒤 답한다.
/// </summary>
public sealed partial class RoomHub
{
    /// <summary>대화가 이보다 클 때만 요약한다 (토큰).</summary>
    internal const long IdleCompactOver = 150_000;

    /// <summary>답이 끝난 뒤 이만큼 새 말이 없으면 요약한다.</summary>
    internal TimeSpan IdleCompactAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 방이 쉬게 됐을 때 (잠금 안에서): 마지막 답이 잘 끝났으면 잠시 뒤 요약할지 본다. 답 하나에 한 번만 해 본다 — 실패하면 다음 답 뒤에.
    /// </summary>
    private void CompactWhenIdle(Live live)
    {
        if (_disposed || live.LastEnd is not { Outcome: TurnOutcome.Ok, At: var ended } || live.CompactTried == ended) return;
        var generation = live.Generation;
        _ = Task.Run(async () =>
        {
            await Task.Delay(IdleCompactAfter);
            TryCompact(live, ended, generation);
        });
    }

    private void TryCompact(Live live, DateTimeOffset ended, int generation)
    {
        if (options.Value.IdleCompact is not { On: true } || ShellBusy(live.Id)) return; // '!' 명령이 끝나면 그 결과가 말로 온다
        lock (_startGate) // 잠금 차례: _startGate → 방 Gate
        lock (live.Gate)
        {
            if (_disposed || _startsHeld || live.Busy || live.Generation != generation || live.LastEnd?.At != ended || live.CompactTried == ended) return;
            if (live.Session is { Wait: not null } || Resting(live) && live.BgTasks.Count > 0 || live.Cards.WaitingFace is not null || live.UnityRun is not null) return;
            if (store.Get(live.Id) is not { } room || !WorthCompacting(room)) return;
            live.CompactTried = ended;
            live.Pending.Add(new QueuedMessage(Guid.NewGuid().ToString("N")[..10], "/compact") { Quiet = true });
            live.Busy = true;
            _ = Task.Run(() => LoopAsync(live.Id, live, generation));
        }
    }

    /// <summary>
    /// 요약해 둘 방인지. 더 말할 일이 없는 방(일을 마쳤다고 보고한 하위 방 · 예약 작업 방)은 요약해도 쓸 데가 없고, RND 방은 앞 바퀴의 결과를 되도록 오래 기억하게 둔다 (프로젝트이기도 하면 요약한다 — 사용자가 늘 말하는 방이라 답하는 도중의 압축이 더 나쁘다).
    /// </summary>
    internal static bool WorthCompacting(Room room) =>
        room is { ContextTokens: > IdleCompactOver, IsCodexConductor: false, DeletedAt: null, Unattended: false } and ({ RndOn: false } or { ProjectOn: true })
        && !(room.Role == RoomRole.Sub && room.Report is { Kind: not RoomReportKind.Blocked });

    /// <summary>요약했으면 방 기록에 한 줄 — 대화에 남는 /compact를 사용자가 보낸 것으로 읽지 않게.</summary>
    private void NoteCompacted(Live live, RunResult result, long? before)
    {
        if (result is { Ok: true, ContextTokens: 0 }) // 압축하지 않고 끝나면 크기가 그대로다
            Log?.Note(live.Id, RoomNotes.CompactTool, $"쉬는 동안 앱이 대화를 요약했어요 (요약 전 약 {before / 10_000}만 토큰)");
    }

    /// <summary>요약하다 앱이 꺼졌다 — 끊긴 답이 아니고, 그 실행이 쓴 만큼은 앱 밖에서 바뀐 것도 아니다.</summary>
    private void ForgetCompacting(Room room)
    {
        try
        {
            var size = transcripts.Size(room.SessionId);
            store.Update(room.Id, r => r with { RunStartedAt = null, KnownSize = size ?? r.KnownSize });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { } // 다음에 켤 때 다시
    }

    /// <summary>
    /// 마지막 답을 되돌리려 한다 — 그 뒤에 앱이 한 요약은 먼저 푼다. 요약한 기록으로는 CLI가 앞 답의 파일 사본을 찾지 못하고 (2.1.358 실측),
    /// 되돌릴 말도 사용자가 쓴 적 없는 /compact가 된다. 되돌리기를 그만둬도 풀린 채로 두고, 다음 답이 끝날 때까지 다시 요약하지 않는다.
    /// </summary>
    private Room UndoCompaction(Room room, Live live)
    {
        lock (live.Gate) live.CompactTried = live.LastEnd?.At;
        if (!room.RunCompacts || LastAsk(room, out var path) is not { } cut
            || !RoomList.IsCompaction(transcripts.Read(room.SessionId)!.Entries.First(e => e.Line == cut.Line))) return room;
        var session = Guid.NewGuid().ToString("D");
        try
        {
            CopySession(path, cut.Offset, room.SessionId, session);
            if (Steps.Files(options.Value.TasksRoot, room.SessionId) is { Count: > 0 } todo) Steps.Write(options.Value.TasksRoot!, session, todo);
            store.Update(room.Id, r => r with
            {
                SessionId = session, KnownSize = transcripts.Size(session), ReadUpTo = Math.Min(r.ReadUpTo ?? cut.Kept, cut.Kept),
                ContextTokens = null, RulesHash = null, RunCompacts = false, PastSessions = [.. r.PastSessions ?? [], r.SessionId],
            });
        }
        catch
        {
            DeleteSession(session);
            throw;
        }
        Log?.Note(room.Id, RoomNotes.CompactTool, "마지막 답을 되돌리려고 앱이 한 요약을 풀었어요");
        Reloaded(live, session, room.Status);
        return store.Get(room.Id)!;
    }

    /// <summary>앱이 건 요약이 도는 중인지 — 목록에는 쉬는 방으로 보이니, 바빠서 거절할 때 까닭을 따로 말한다.</summary>
    public bool IsCompactingIdle(string roomId)
    {
        if (!_rooms.TryGetValue(roomId, out var live)) return false;
        lock (live.Gate) return live is { Busy: true, Quiet: true };
    }

    public const string CompactingIdle = "쉬는 동안 앱이 대화를 요약하는 중이에요 — 끝난 뒤 다시 하세요.";
}
