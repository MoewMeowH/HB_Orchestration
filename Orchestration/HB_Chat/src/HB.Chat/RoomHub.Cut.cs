namespace HB.Chat;

/// <summary>
/// 끊긴 답 잇기: 답하는 도중 앱이 꺼졌거나 구독 한도에 걸린 방에 "이어서 하기" 줄을 남긴다 (<see cref="Room.Cut"/>).
/// 저절로 잇지 않는다 — 사용자가 단추를 누르거나, 한도면 풀릴 때 잇도록 예약한 답만 (RND 사이클을 켠 방은 앱이 예약한다).
/// </summary>
public sealed partial class RoomHub
{
    /// <summary>한도가 풀린다는 때보다 늦춰 보내는 시간 — 시계 차이로 다시 막히지 않게.</summary>
    internal static readonly TimeSpan ReserveDelay = TimeSpan.FromMinutes(1);

    /// <summary>예약 시각을 이만큼 넘기면(앱이 꺼져 있었음 등) 저절로 잇지 않는다.</summary>
    internal static readonly TimeSpan ReserveLate = TimeSpan.FromMinutes(30);

    /// <summary>예약한 방들을 잇는 간격 — 여러 방이 한꺼번에 돌지 않게.</summary>
    internal static readonly TimeSpan ReserveGap = TimeSpan.FromMinutes(1);

    private const string CutBusy = "답하는 중이에요 — 끝난 뒤에 다시 하세요.";
    private const string CutGone = "이미 이었거나 닫은 답이에요.";

    private DateTimeOffset _reservedAt;

    public static string CutText(RoomCut cut) => cut.Reason == CutReason.App ? "앱이 꺼지면서 이 답이 끊겼어요" : new LimitHit(cut.Window, cut.ResetsAt).Text;

    /// <summary>
    /// 앱을 켤 때: 끝을 남기지 못한 실행이 있는 방에 끊긴 답 줄을 만든다. 말이 대화에 들어가지 않았으면 만들지 않는다 — 그 말은 "보내지 못한 말"로 남아 있다.
    /// 만든 방은 실행 표시를 지운다 — 줄을 닫은 뒤 다시 켜도 또 생기지 않고, 이 줄이 "앞 실행이 앱 종료로 끊겼어요" 알림을 대신한다.
    /// </summary>
    public void MarkCuts()
    {
        foreach (var room in store.All())
        {
            if (room is not { RunStartedAt: { } started, DeletedAt: null }) continue;
            if (room.RunCompacts)
            {
                ForgetCompacting(room);
                continue;
            }
            if (Queues is { } queues && (queues.Read(room.Id) is not { } left || left.Any(m => m.Running))) continue;
            try
            {
                var size = room.IsCodexConductor ? null : transcripts.Size(room.SessionId);
                if (!room.IsCodexConductor && (size is null || size == room.KnownSize)) continue;
                store.Update(room.Id, r => r with
                {
                    Cut = new RoomCut(NewCutId(), CutReason.App, r.Cut?.StartedAt ?? started)
                    {
                        Note = r.ReserveAt is null ? null : "한도가 풀리면 이어서 하기로 한 예약은 없앴어요",
                    },
                    RunStartedAt = null, KnownSize = size ?? r.KnownSize,
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { } // 다음 말에 알림이 뜬다
        }
    }

    private static string NewCutId() => Guid.NewGuid().ToString("N")[..10];

    /// <summary>
    /// 턴이 끝난 뒤의 끊긴 답 줄: 한도에 걸렸으면 새로 만들고, 말을 보낸 턴이 다르게 끝났으면 지운다 — 이은 답이 실패하면(중지 말고) 남겨 다시 누를 수 있게.
    /// 말이 없는 턴(하위 방 보고 · 자동 답)은 앞의 줄을 그대로 둔다 — 끊긴 답을 이은 것이 아니다.
    /// </summary>
    /// <param name="rnd">RND 사이클을 켠 방(<see cref="Room.RndOn"/>) — 단추를 누를 사용자가 없으니, 곧 풀리는 한도면 저절로 잇게 예약해 둔다.</param>
    internal static RoomCut? NextCut(RoomCut? cut, RunResult result, bool said, bool resume, DateTimeOffset startedAt, bool rnd)
    {
        var resumed = resume ? cut : null;
        if (result.NotStarted) return resumed is null ? cut : resumed with { Note = "잇지 못했어요: " + result.Error };
        if (result.Limit is { } limit && (said || cut is null))
        {
            var next = new RoomCut(NewCutId(), CutReason.Limit, resumed?.StartedAt ?? startedAt) { Window = limit.Window, ResetsAt = limit.ResetsAt };
            var now = DateTimeOffset.Now;
            if (!rnd || limit.ResetsAt is not { } resets || resets <= now || resets - now > RndCycle.LimitWait) return next;
            var auto = (resumed?.Auto ?? 0) + 1;
            return auto > RndCycle.MaxResumes ? next with { Note = $"{RndCycle.MaxResumes}번 이어서 했는데 또 끊겨 저절로 잇지 않아요" }
                : next with { ReserveAt = resets + ReserveDelay, Auto = auto };
        }
        if (resumed is not null && !result.Ok && !result.Cancelled) return resumed with { Note = "이어서 한 답도 끝나지 못했어요" };
        return said ? null : cut;
    }

    /// <summary>
    /// 턴 결과와 함께 저장하지 못한 끊긴 답 줄을 저장한다 (결과를 방 색인에 적지 않는 길 · 저장 실패). end 알림 전에 — 화면이 그때 대화를 다시 받는다.
    /// 앱을 끄는 중이면 다음에 켤 때 <see cref="MarkCuts"/>가 한다.
    /// </summary>
    private void SettleCut(Live live, RunResult result)
    {
        if (_disposed || live.CutSaved || live.Quiet || store.Get(live.Id) is not { } room) return;
        var cut = NextCut(room.Cut, result, live.Said, live.Resuming, live.StartedAt, room.RndOn);
        if (cut != room.Cut && SaveCut(live, cut) is { } error) Notice(live, "끊긴 답 줄을 " + error);
    }

    private string? SaveCut(Live live, RoomCut? cut) => SaveCut(live, r => r with { Cut = cut });

    /// <summary>끊긴 답 줄을 바꿔 남긴다. 까닭, 되면 null.</summary>
    private string? SaveCut(Live live, Func<Room, Room> change)
    {
        try { store.Update(live.Id, change); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return "저장하지 못했어요: " + ex.Message; }
        lock (live.Gate) Broadcast(live, new LiveEvent("cut"));
        return null;
    }

    /// <summary>RND 사이클을 켜거나 껐다 — 앱이 건 예약이 살아나거나 멈추니 열린 화면이 줄을 다시 받게 한다.</summary>
    public void CutChanged(string roomId)
    {
        if (!_rooms.TryGetValue(roomId, out var live)) return;
        lock (live.Gate) Broadcast(live, new LiveEvent("cut"));
    }

    /// <summary>끊긴 답을 잇는 말을 보낸다. 예약은 없앤다. 까닭, 되면 null.</summary>
    public string? Continue(string roomId, string cutId) => Continue(roomId, cutId, reserved: false);

    private string? Continue(string roomId, string cutId, bool reserved) => OnCut(roomId, cutId, (room, live, cut) =>
    {
        if (_startsHeld) return StartsHeldError;
        if (reserved && room.ReserveAt is null) return CutGone; // 그 사이 예약을 취소했다
        // 예약을 먼저 없앤다 — 보낸 뒤에 앱이 꺼져도 두 번 가지 않게
        if (SaveCut(live, cut with { ReserveAt = null, Note = null, Auto = reserved ? cut.Auto : 0 }) is { } unsaved) return unsaved;
        if (Enqueue(roomId, ResumeText(room, cut), interrupt: false, resume: true) is not { } error) return null;
        SaveCut(live, cut);
        return error;
    });

    /// <summary>한도가 풀리면 저절로 잇게 한다. 까닭, 되면 null.</summary>
    public string? Reserve(string roomId, string cutId, DateTimeOffset now) => OnCut(roomId, cutId, (_, live, cut) =>
        cut.ResetsAt is not { } resets ? "언제 풀리는지 알 수 없어 예약하지 못해요."
        : resets <= now ? "한도가 풀릴 때가 지났어요 — '이어서 하기'를 누르세요."
        : SaveCut(live, cut with { ReserveAt = resets + ReserveDelay, Note = null, Auto = 0 }));

    public string? Unreserve(string roomId, string cutId) => OnCut(roomId, cutId, (_, live, cut) => SaveCut(live, cut with { ReserveAt = null }));

    /// <summary>끊긴 답 줄을 닫는다 — 잇지 않는다. 같은 말을 하는 "마지막 실행 실패"도 지운다. 까닭, 되면 null.</summary>
    public string? DismissCut(string roomId, string cutId) => OnCut(roomId, cutId, (_, live, cut) =>
        SaveCut(live, r => r with { Cut = null, LastError = r.LastError == CutText(cut) ? null : r.LastError }));

    /// <summary>방이 쉬고 화면이 본 줄이 아직 있을 때만 — 두 번 누르기 · 다른 화면에서 이미 누른 것을 거른다.</summary>
    private string? OnCut(string roomId, string cutId, Func<Room, Live, RoomCut, string?> act)
    {
        if (store.Get(roomId) is null) return "없는 방이에요.";
        var live = _rooms.GetOrAdd(roomId, id => new Live(id, this));
        lock (_startGate) // 잠금 차례: _startGate → 방 Gate
        lock (live.Gate)
        {
            if (live.Busy) return CutBusy;
            return store.Get(roomId) is { DeletedAt: null, Cut: { } cut } room && cut.Id == cutId ? act(room, live, cut) : CutGone;
        }
    }

    private static string ResumeText(Room room, RoomCut cut) =>
        $"{RoomRelay.ResumeHead}\n\n앞 답이 {(cut.Reason == CutReason.App ? "앱이 꺼지면서" : "구독 한도에 걸려")} 도중에 끊겼어요. 끊긴 곳부터 이어서 해 주세요."
        + " 끊길 때 하던 명령 · 파일 고치기는 이미 됐을 수 있으니, 다시 하기 전에 됐는지 먼저 확인해 주세요."
        + (cut.Reason == CutReason.Limit ? " 아직 답하지 못한 말이 있으면 그것도 이어서 해 주세요." : "")
        + (room.Report is { } report && (report.SaidAt ?? report.At) >= cut.StartedAt ? " 총괄 방에는 이미 보고했으니 달라진 것이 없으면 다시 보고하지 마세요." : "");

    /// <summary>예약한 답 가운데 때가 된 것을 하나 잇는다 (<see cref="ReservationWorker"/>). 이을 수 없으면 예약을 없애고 까닭을 줄에 남긴다.</summary>
    internal void RunReservations(DateTimeOffset now)
    {
        var due = store.All().Where(r => r is { DeletedAt: null, ReserveAt: { } at } && at <= now).OrderBy(r => r.ReserveAt).ToList();
        foreach (var room in due)
            try { RunReservation(room, room.Cut!, now); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { } // 다음 차례에 다시 — 다른 방은 막지 않는다
    }

    private void RunReservation(Room room, RoomCut cut, DateTimeOffset now)
    {
        // 다른 모델에만 걸리는 창(seven_day_overage_included 등)은 보지 않는다
        var blocked = Limits?.Claude()?.Windows.Where(w => w.Name is "five_hour" or "seven_day" && RateLimitEvent.IsBlocked(w)).Max(w => w.ResetsAt);
        if (blocked <= now) blocked = null;
        // 앱이 건 예약은 다시 누를 사용자가 없다 — 막은 다른 한도도 곧 풀리면 그때로 미룬다
        var postpone = cut.Auto > 0 && blocked - now <= RndCycle.LimitWait;
        var why = now - cut.ReserveAt > ReserveLate ? "예약한 때가 30분 넘게 지나서"
            : blocked is not null && !postpone ? "아직 다른 한도에 걸려 있어서"
            : !IsResting(room.Id) && room.KnownSize is { } known && transcripts.Size(room.SessionId) != known ? "그 사이 이 대화를 앱 밖에서 이어 써서"
            : null;
        if (why is null && postpone)
        {
            OnCut(room.Id, cut.Id, (_, live, c) => c.ReserveAt is null ? null : SaveCut(live, c with { ReserveAt = blocked + ReserveDelay }));
            return;
        }
        if (why is null)
        {
            if (now - _reservedAt < ReserveGap) return;
            var error = Continue(room.Id, cut.Id, reserved: true);
            if (error is null) _reservedAt = now;
            if (error is null or CutBusy or CutGone or StartsHeldError) return; // 못 보낸 것은 다음 차례에 다시
            why = $"보내지 못해서({error})";
        }
        OnCut(room.Id, cut.Id, (_, live, c) => c.ReserveAt is null ? null : SaveCut(live, c with { ReserveAt = null, Note = why + " 저절로 잇지 않았어요" }));
    }
}

/// <summary>한도가 풀리면 잇기로 예약한 답을 때맞춰 잇는다.</summary>
public sealed class ReservationWorker(RoomHub hub, ILogger<ReservationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { hub.RunReservations(DateTimeOffset.Now); }
                catch (Exception ex) { log.LogWarning("예약한 답을 잇지 못했습니다: {Error}", ex.Message); }
        }
        catch (OperationCanceledException) { }
    }
}
