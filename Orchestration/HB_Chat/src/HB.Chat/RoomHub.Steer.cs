namespace HB.Chat;

/// <summary>
/// 안 멈추고 끼어들기: 답하는 중에 말을 넣는다. 지휘자는 하던 도구가 끝나면 읽고, 그 전에 답이 끝나면 바로 이어서 답한다 — 화면에서는 어느 쪽이든 한 답이다.
/// 넣지 못하는 때면 기다리는 말로 간다. 읽히지 않은 말은 사용자가 무르거나, 멈추고 보내면 기다리는 말로 돌아온다.
/// </summary>
public sealed partial class RoomHub
{
    /// <summary>답하는 중에 넣은 말 하나. 방 잠금 안에서 바꾼다.</summary>
    private sealed class SteeredMessage(QueuedMessage message, string uuid)
    {
        public readonly QueuedMessage Message = message;
        public readonly string Uuid = uuid;

        /// <summary>지휘자가 읽었다 — 세션 기록에 들어간 것을 볼 때까지 둔다.</summary>
        public bool Read;

        /// <summary>사용자가 무르는 중 — 빠지면 기다리는 말로 돌리지 않고 버린다.</summary>
        public bool Discard;

        /// <summary>읽히지 않고 빠지면 이 기다리는 말 바로 뒤로 간다 (멈추고 보낸 말 · 함께 넣은 앞 말). 없으면 맨 앞.</summary>
        public string? After;
    }

    private const string SteerRefused = "지금은 넣을 수 없어요 — 답이 끝나면 보내요.";
    private const string SteerAlreadyRead = "이미 읽었어요.";

    /// <summary>안 멈추고 끼어들기: 답하는 중이면 멈추지 않고 이 말을 넣는다. 넣지 못하면 기다리는 말로, 답하는 중이 아니면 보통 보내기와 같다.</summary>
    public string? Steer(string roomId, string text) => Enqueue(roomId, text, interrupt: false, steer: true);

    /// <summary>기다리는 말 하나를 지금 답에 넣는다. 넣지 못하면 그 자리에 두고 까닭.</summary>
    public string? SteerQueued(string roomId, string queuedId)
    {
        if (store.Get(roomId) is not { } room || !_rooms.TryGetValue(roomId, out var live)) return "없는 방이에요.";
        var fits = SettingsFit(room, live);
        lock (live.Gate)
        {
            var i = live.Pending.FindIndex(p => p.Id == queuedId);
            if (i < 0) return "이미 보냈거나 없는 말이에요.";
            var message = live.Pending[i];
            if (room.IsCodexConductor || !message.CanSteer || !fits) return SteerRefused;
            if (TooLong(message.Text) is { } tooLong) return tooLong;
            if (TrySteer(live, message)) live.Pending.RemoveAt(i);
            else if (BeforeHeard(live)) live.Pending[i] = message with { SteerSoon = true };
            else return SteerRefused;
            SaveQueue(live);
            Broadcast(live, QueueEvent("queued", live));
        }
        return null;
    }

    /// <summary>기다리는 말 · 넣었는데 아직 읽히지 않은 말 하나를 뺀다. 이미 읽었거나 빼지 못했으면 까닭.</summary>
    public async Task<string?> CancelQueuedAsync(string roomId, string queuedId)
    {
        if (!_rooms.TryGetValue(roomId, out var live)) return "없는 방이에요.";
        SteeredMessage? steered;
        RoomRun? run;
        lock (live.Gate)
        {
            steered = live.Steered.Find(s => s.Message.Id == queuedId);
            if (steered is { Read: true }) return SteerAlreadyRead;
            if (steered is not null) steered.Discard = true;
            run = live.Session;
        }
        if (steered is null) return CancelQueued(roomId, queuedId);
        if (run is not null && await run.Proc.CancelSteerAsync(steered.Uuid)) return null;
        lock (live.Gate)
        {
            if (steered.Read) return SteerAlreadyRead;
            if (!live.Steered.Contains(steered)) return null; // 그사이 답이 끝나거나 멈춰 빠졌다
            steered.Discard = false;
            return "빼지 못했어요 — 잠시 뒤 다시 해 보세요.";
        }
    }

    /// <summary>
    /// 지금 도는 실행이 방의 지금 설정 그대로인가. 바뀌었으면 넣지 않는다 — 다음 말은 새 설정으로 띄운 실행이 받는다 (<see cref="Outdated"/>).
    /// 폴더 · 파일을 읽으므로 방 잠금 밖에서.
    /// </summary>
    private bool SettingsFit(Room room, Live live)
    {
        RoomRun? run;
        lock (live.Gate) run = live.Session;
        return run is null || !Outdated(room, run);
    }

    /// <summary>지금 답에 말을 넣는다. 넣을 수 없는 때면 false. 방 잠금 안에서.</summary>
    private static bool TrySteer(Live live, QueuedMessage message)
    {
        if (!message.CanSteer || live.Quiet || !live.Heard || live.Interrupted || live.Cts is null) return false;
        if (live.Session is not { Wait: { } wait } run || run.Generation != live.Generation || wait.Auto && !wait.Shown) return false;
        if (run.Proc.Steer(message.Text) is not { } uuid) return false;
        live.Steered.Add(new(message with { SteerSoon = false }, uuid));
        return true;
    }

    /// <summary>답하는 중이지만 지휘자가 이 턴의 말을 아직 받지 않았다 — 넣을 말은 받는 순간 넣는다 (<see cref="Heard"/>). 방 잠금 안에서.</summary>
    private static bool BeforeHeard(Live live) => live is { Cts: not null, Heard: false, Interrupted: false, Quiet: false };

    /// <summary>지휘자가 이 턴의 말을 받았다 — 그동안 넣으려던 말을 차례대로 넣는다 (fits: <see cref="SettingsFit"/>). 방 잠금 안에서.</summary>
    private void Heard(Live live, bool fits)
    {
        live.Heard = true;
        if (!fits || live.Pending.RemoveAll(p => p.SteerSoon && TrySteer(live, p)) == 0) return;
        SaveQueue(live);
        Broadcast(live, QueueEvent("queued", live));
    }

    /// <summary>넣은 말을 지휘자가 읽었다 — 화면이 "곧 읽을 말"에서 대화로 옮긴다.</summary>
    private void SteerRead(Live live, string uuid)
    {
        lock (live.Gate)
        {
            if (live.Steered.Find(s => s.Uuid == uuid) is not { Read: false } steered) return;
            steered.Read = true;
            live.Said = true;
            if (MarkAsked(live.Id) is { } unsaved) Notice(live, unsaved);
            Broadcast(live, QueueEvent("said", live) with { Text = steered.Message.Text });
        }
    }

    /// <summary>넣은 말이 읽히지 않고 빠졌다: 무른 것이면 버리고, CLI가 거둔 것이면 기다리는 말로, 시작하지 않은 것(lost)이면 보내지 못한 말로.</summary>
    private void SteerDropped(Live live, string uuid, bool lost)
    {
        lock (live.Gate)
        {
            if (live.Steered.Find(s => s.Uuid == uuid) is not { Read: false } steered) return;
            live.Steered.Remove(steered);
            if (!steered.Discard && lost) live.Unsent.Add(steered.Message with { Unsure = true });
            else if (!steered.Discard)
            {
                live.Pending.Insert(steered.After is { } after ? live.Pending.FindIndex(p => p.Id == after) + 1 : 0, steered.Message);
                SteeredGoAfter(live, steered.Message);
            }
            SaveQueue(live, removing: steered.Discard);
            Broadcast(live, QueueEvent("queued", live));
        }
    }

    /// <summary>아직 읽히지 않은 넣은 말들이 빠지면 이 말 바로 뒤로 가게 한다. 방 잠금 안에서.</summary>
    private static void SteeredGoAfter(Live live, QueuedMessage message)
    {
        foreach (var s in live.Steered) s.After = message.Id;
    }

    /// <summary>
    /// 턴이 끝났는데 읽혔다는 알림이 없던 말은(실행이 죽음) 보내지 못한 말로 — 저절로 다시 보내지 않는다. 읽혔지만 답도 기록도 보기 전에 죽은 말도 같다
    /// (사용자가 멈춘 것이면 빼고). 넣지 못하고 턴이 끝난 말은 보통 기다리는 말이 된다. 방 잠금 안에서, end 알림 전에.
    /// </summary>
    private void SettleSteered(Live live, bool cancelled)
    {
        for (var i = 0; i < live.Pending.Count; i++) live.Pending[i] = live.Pending[i] with { SteerSoon = false };
        if (live.Steered.Count == 0) return;
        live.Unsent.AddRange(live.Steered.Where(s => !s.Discard && !(s.Read && cancelled)).Select(s => s.Message with { Unsure = true }));
        live.Steered.Clear();
        SaveQueue(live);
    }
}
