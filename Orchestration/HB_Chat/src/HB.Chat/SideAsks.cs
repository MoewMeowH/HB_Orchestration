using System.Text;

namespace HB.Chat;

/// <summary>옆 질문의 물음과 답 하나. Answer는 쓰는 대로 자란다. Note는 못 답한 까닭이나 "멈춤", Pages는 연 웹 주소.</summary>
public sealed record SideAskTurn(string Question, string Answer, string? Note, IReadOnlyList<string> Pages);

/// <summary>side-ask 알림 · snapshot: 이 방의 옆 질문. Busy = 답하는 중, Open = 이어 물을 수 있음(claude가 떠 있음), Doing = 지금 쓰는 도구.</summary>
public sealed record SideAskView(string Id, IReadOnlyList<SideAskTurn> Turns, bool Busy, bool Open, string? Doing);

/// <summary>옆 질문이 허브에 바라는 것 (<see cref="RoomHub"/>가 준다).</summary>
internal interface ISideAskRooms
{
    /// <summary>방 잠금 안에서 상태를 바꾸고 그 알림을 화면에 보낸다 — snapshot과 어긋나지 않게. 알림이 null이면 보내지 않는다.</summary>
    void InRoom(string roomId, Func<LiveEvent?> change);

    /// <summary>이 주소가 로컬 · 사설망으로 풀리면 까닭.</summary>
    Task<string?> WhyNotResolved(Uri url, CancellationToken ct);

    void SaveLimits(RateLimitEvent limits);

    /// <summary>답 하나가 쓴 만큼을 그 세션의 사용량 어림에 더한다 (옆 질문은 세션 기록을 남기지 않아 따로 세지 않으면 빠진다).</summary>
    void Used(string sessionId, double use);
}

/// <summary>
/// 옆 질문: 방의 세션을 갈라 따로 띄운 claude에 묻는다. 본 대화 · 세션 기록 · 방의 실행 상태는 건드리지 않고, 묻고 답한 것은 여기 메모리에만 있다.
/// 방마다 하나, 닫으면 지운다. claude는 답한 뒤에도 잠시 떠 있어 이어 물을 수 있다 (<see cref="IdleFor"/>).
/// 잠금 차례: 방 잠금(<see cref="ISideAskRooms.InRoom"/>) → <see cref="_gate"/>. _gate 안에서 InRoom을 부르지 않는다.
/// </summary>
internal sealed class SideAsks(ISideAskRooms rooms) : IDisposable
{
    /// <summary>'/' 목록에 보일 줄 — CLI가 알려 주는 목록에는 없다 (2.1.358).</summary>
    public static readonly CommandInfo Command = new("btw", "옆 질문: 본 대화에 남기지 않고 잠깐 묻기 (앱이 처리)", "물음", "builtin");

    /// <summary>앱 전체에서 함께 띄워 두는 claude 수.</summary>
    public const int MaxOpen = 3;

    public const string BusyError = "옆 질문이 아직 답하는 중이에요. 끝나거나 멈춘 뒤 물어보세요.";
    public const string GoneError = "닫힌 옆 질문이에요. 새로 물어보세요.";
    public const string EndedError = "이어 묻기는 끝났어요. 새로 물어보세요.";
    private const string StoppedNote = "멈췄어요.";

    /// <summary>답한 뒤 말이 없으면 claude를 끝내는 시간 (글은 남는다).</summary>
    public TimeSpan IdleFor { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>답 하나의 상한.</summary>
    public TimeSpan AnswerLimit { get; set; } = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SideAsk> _asks = new(StringComparer.Ordinal);
    private readonly HashSet<SideAsk> _starting = []; // claude를 띄우는 중 — 그사이 닫힌 것도 있다
    private bool _disposed;

    private sealed class Turn(string question)
    {
        public readonly string Question = question;
        public readonly StringBuilder Answer = new();
        public readonly List<string> Pages = [];
        public string? Note;
    }

    /// <summary>방 하나의 옆 질문. 칸은 모두 <see cref="_gate"/> 안에서만.</summary>
    private sealed class SideAsk(string roomId, string sessionId)
    {
        public readonly string Id = Guid.NewGuid().ToString("N")[..12];
        public readonly string RoomId = roomId;
        public readonly string SessionId = sessionId; // 본 대화 — 사용량을 여기에 더한다
        public readonly List<Turn> Turns = [];
        public ClaudeSession? Session;
        public bool Busy, Stopped;
        /// <summary>앱이 claude를 끝내는 까닭 (답 상한).</summary>
        public string? EndWhy;
        public string? Doing;
        public DateTimeOffset LastAt = DateTimeOffset.Now;
        /// <summary>지금 답의 상한. 답이 끝나면 치운다.</summary>
        public Timer? Limit;
    }

    /// <summary>새로 묻는다 — 이 방의 앞 옆 질문은 지운다. 앱 전체가 꽉 찼으면 가장 오래 쉰 다른 방의 claude를 끝낸다.</summary>
    /// <param name="spec">띄울 claude (<see cref="ClaudeArgs.SideAsk"/>).</param>
    /// <param name="prompt">안내를 붙인 첫 말 (<see cref="Prompt"/>).</param>
    /// <returns>오류 문구. null이면 받음.</returns>
    public string? Ask(string roomId, string sessionId, string question, string prompt, ProcessSpec spec)
    {
        SideAsk ask;
        SideAsk? old, rested = null;
        ClaudeSession? oldSession, restedSession = null;
        lock (_gate)
        {
            if (_disposed) return "앱이 끝나는 중이에요.";
            old = _asks.GetValueOrDefault(roomId);
            if (old?.Busy == true) return BusyError;
            var open = _asks.Values.Where(a => a != old && (a.Busy || a.Session is not null)).ToList();
            if (open.Count >= MaxOpen)
            {
                rested = open.Where(a => !a.Busy).MinBy(a => a.LastAt);
                if (rested is null) return $"옆 질문은 한 번에 {MaxOpen}개까지 답해요. 다른 방의 옆 질문이 끝난 뒤 물어보세요.";
                (restedSession, rested.Session) = (rested.Session, null);
            }
            oldSession = old?.Session;
            ask = new(roomId, sessionId) { Busy = true, Turns = { new Turn(question) } };
            _asks[roomId] = ask;
            _starting.Add(ask);
        }
        oldSession?.Stop();
        restedSession?.Stop();
        if (rested is not null) Show(rested.RoomId);
        Show(roomId);
        _ = Task.Run(() => RunAsync(ask, spec, prompt));
        return null;
    }

    /// <summary>앞 옆 질문에 이어 묻는다.</summary>
    /// <param name="prompt">안내를 붙인 말 (<see cref="FollowUp"/>).</param>
    public string? More(string roomId, string? id, string question, string prompt)
    {
        SideAsk ask;
        ClaudeSession session;
        Turn turn;
        lock (_gate)
        {
            if (Find(roomId, id) is not { } found) return GoneError;
            if (found.Busy) return BusyError;
            if (found.Session is null) return EndedError;
            (ask, session, turn) = (found, found.Session, new Turn(question));
            ask.Turns.Add(turn);
            (ask.Busy, ask.Stopped) = (true, false);
        }
        Show(roomId);
        _ = Task.Run(async () =>
        {
            if (await session.SendAsync(prompt) == SendStatus.Sent) LimitTurn(ask, turn, session);
            else Finish(ask, turn, EndedError); // 그사이 쉬는 시간이 다 됐다
        });
        return null;
    }

    /// <summary>답을 멈춘다. claude가 물음을 받은 뒤면 살려 두어 이어 물을 수 있고, 받기 전이면 끝낸다.</summary>
    public async Task StopAsync(string roomId, string? id)
    {
        SideAsk ask;
        Turn turn;
        ClaudeSession? session;
        lock (_gate)
        {
            if (Find(roomId, id) is not { Busy: true } found) return;
            (ask, turn, session) = (found, found.Turns[^1], found.Session); // 띄우는 중이면(session 없음) RunAsync가 Stopped를 보고 끝낸다
            ask.Stopped = true;
        }
        if (session is null || session.InterruptUserTurn() is { } asked && await asked) return;
        lock (_gate) if (!ask.Busy || ask.Turns[^1] != turn) return; // 그사이 답이 끝났다 — 이어 물을 수 있게 둔다
        session.Stop();
    }

    /// <summary>지운다. id가 없으면 이 방의 것을 무엇이든.</summary>
    public void Close(string roomId, string? id = null)
    {
        ClaudeSession? session;
        lock (_gate)
        {
            if (!_asks.TryGetValue(roomId, out var ask) || id is not null && ask.Id != id) return;
            _asks.Remove(roomId);
            session = ask.Session; // 띄우는 중이면 RunAsync가 지워진 것을 보고 끝낸다
        }
        session?.Stop();
        Show(roomId);
    }

    /// <summary>답하는 옆 질문 수 — 띄우는 중에 닫힌 것도 claude가 뜰 수 있어 센다.</summary>
    public int Answering { get { lock (_gate) return _asks.Values.Count(a => a.Busy) + _starting.Count(a => !Current(a)); } }

    /// <summary>쉬는 claude를 모두 끝낸다 — CLI를 바꾸기 전에. 글은 남는다.</summary>
    public void EndIdle()
    {
        List<(string Room, ClaudeSession Session)> idle = [];
        lock (_gate)
            foreach (var ask in _asks.Values.Where(a => !a.Busy && a.Session is not null))
            {
                idle.Add((ask.RoomId, ask.Session!));
                ask.Session = null;
            }
        foreach (var (room, session) in idle)
        {
            session.Stop();
            Show(room);
        }
    }

    /// <summary>snapshot용 (방 잠금 안에서).</summary>
    public SideAskView? Snapshot(string roomId)
    {
        lock (_gate)
            return _asks.GetValueOrDefault(roomId) is { } ask
                ? new(ask.Id, [.. ask.Turns.Select(t => new SideAskTurn(t.Question, t.Answer.ToString(), t.Note, [.. t.Pages]))], ask.Busy, ask.Session is not null, ask.Doing)
                : null;
    }

    public void Dispose()
    {
        List<ClaudeSession?> sessions;
        lock (_gate)
        {
            _disposed = true;
            sessions = [.. _asks.Values.Select(a => a.Session)];
            _asks.Clear();
        }
        foreach (var session in sessions) session?.Stop();
    }

    /// <summary>
    /// 첫 말: 옆 질문이라는 안내 + 물음. 방의 --append-system-prompt처럼 주면 이어받은 대화에 기록된 규칙 글이 쓰여 무시된다 (2.1.358 실측).
    /// </summary>
    /// <param name="roomBusy">방이 답하는 중 — 결과가 아직 없는 도구 호출을 CLI가 "끊김"으로 적어 준다.</param>
    public static string Prompt(string question, bool roomBusy) =>
        "<system-reminder>\n이 말은 옆 질문이다. 지금은 본 대화를 베낀 따로인 대화이고, 여기서 한 말은 본 대화에 전해지지 않는다. " +
        "물음에만 짧게 답하고, 본 대화에서 하던 일을 이어서 하지 않는다. 쓸 수 있는 것은 파일 읽기 · 찾기와 웹뿐이고, 파일 고치기 · 명령 실행 · 다른 도구는 쓸 수 없다. " +
        "고치거나 실행해야 하는 것을 물으면 본 대화에서 시키라고 말한다.\n" +
        (roomBusy ? "본 대화는 지금도 따로 답하는 중이다. 결과가 없거나 끊긴 것으로 적힌 도구 호출은 끊긴 것이 아니라 본 대화에서 아직 도는 중이다.\n" : "") +
        "</system-reminder>\n\n" + question;

    /// <summary>이어 묻는 말. 안내가 앞에 있어야 '/'로 시작하는 물음이 CLI 명령이 되지 않는다 — /model은 모델이 바뀌고 /clear는 이어받은 대화를 잃는다 (2.1.358 실측).</summary>
    public static string FollowUp(string question) =>
        "<system-reminder>\n옆 질문에 이어서 묻는 말이다. 본 대화는 그사이 더 나아갔을 수 있고, 그 내용은 여기 전해지지 않는다.\n</system-reminder>\n\n" + question;

    private SideAsk? Find(string roomId, string? id) => _asks.GetValueOrDefault(roomId) is { } ask && ask.Id == id ? ask : null;

    private bool Current(SideAsk ask) => _asks.GetValueOrDefault(ask.RoomId) == ask;

    /// <summary>지금 상태를 통째로 알린다. 닫혔으면 빈 알림.</summary>
    private void Show(string roomId) => rooms.InRoom(roomId, () => new LiveEvent("side-ask") { SideAsk = Snapshot(roomId) });

    private async Task RunAsync(SideAsk ask, ProcessSpec spec, string prompt)
    {
        var turn = ask.Turns[0];
        var timings = ClaudeSession.DefaultTimings with { IdleGrace = IdleFor };
        bool unwanted;
        lock (_gate) unwanted = ask.Stopped || !Current(ask);
        var (session, error) = unwanted ? (null, StoppedNote)
            : await ClaudeSession.StartAsync(ClaudeSession.WithReplay(spec), prompt, ev => On(ask, ev), (p, ct) => DecideAsync(ask, p, ct), timings);
        lock (_gate)
        {
            _starting.Remove(ask);
            ask.Session = session;
            unwanted = ask.Stopped || !Current(ask);
        }
        if (session is null)
        {
            Finish(ask, turn, error);
            return;
        }
        if (unwanted) session.Stop();
        else LimitTurn(ask, turn, session);
        Show(ask); // 이제 이어 물을 수 있다 — 첫 답이 벌써 끝났을 수도 있다
        var exit = await session.Completion;
        Turn last;
        bool cut;
        lock (_gate)
        {
            if (ask.Session == session) ask.Session = null;
            (last, cut) = (ask.Turns[^1], ask.Busy);
        }
        if (cut) Finish(ask, last, exit.Error ?? (exit.Stderr is { } said ? RoomList.Cut(said.Trim(), 300) : null) ?? $"claude가 답을 마치기 전에 끝났어요 (종료 코드 {exit.ExitCode}).");
        else Show(ask);
    }

    /// <summary>답 하나가 <see cref="AnswerLimit"/>를 넘으면 claude를 끝낸다.</summary>
    private void LimitTurn(SideAsk ask, Turn turn, ClaudeSession session)
    {
        lock (_gate)
            if (ask.Busy && ask.Turns[^1] == turn) ask.Limit = new Timer(_ => Over(), null, AnswerLimit, Timeout.InfiniteTimeSpan);

        void Over()
        {
            lock (_gate)
            {
                if (!ask.Busy || ask.Turns[^1] != turn || session.Completion.IsCompleted) return;
                ask.EndWhy = $"답이 {AnswerLimit.TotalMinutes:0}분을 넘어 끝냈어요.";
            }
            session.Stop();
        }
    }

    /// <summary>답 하나를 끝낸다 — 사용자가 멈춘 답이면 까닭 대신 "멈춤".</summary>
    private void Finish(SideAsk ask, Turn turn, string? why)
    {
        lock (_gate)
        {
            if (!ask.Busy || ask.Turns[^1] != turn) return;
            turn.Note = why is null ? null : ask.Stopped ? StoppedNote : ask.EndWhy ?? why;
            ask.Busy = false;
            ask.Doing = null;
            ask.Limit?.Dispose();
            ask.LastAt = DateTimeOffset.Now;
        }
        Show(ask);
    }

    private void Show(SideAsk ask)
    {
        lock (_gate) if (!Current(ask)) return;
        Show(ask.RoomId);
    }

    private void On(SideAsk ask, StreamEvent ev)
    {
        switch (ev)
        {
            case RateLimitEvent limits:
                rooms.SaveLimits(limits);
                break;
            case DeltaEvent delta:
                Say(ask, delta.Text);
                break;
            case TextBlockStartEvent: // 도구를 쓴 뒤의 글은 새 문단으로
                Say(ask, "\n\n");
                break;
            case UsageEvent { Tools: [.., var tool] }:
                Do(ask, tool.Detail is { Length: > 0 } detail ? $"{tool.Name} {detail}" : tool.Name);
                break;
            case RetryEvent retry:
                Do(ask, $"API 재시도 {retry.Attempt}회 ({retry.Error})");
                break;
            case TurnEndedEvent { User: true } end:
                var result = end.Result;
                if (result.Use > 0) rooms.Used(ask.SessionId, result.Use);
                Turn turn;
                lock (_gate)
                {
                    turn = ask.Turns[^1];
                    if (result.Ok && turn.Answer.Length == 0) turn.Answer.Append(result.Text);
                }
                Finish(ask, turn, result.Ok ? null : result.Text is { Length: > 0 } said ? said : $"답하지 못했어요 ({result.Subtype}).");
                break;
        }
    }

    private void Say(SideAsk ask, string text) => rooms.InRoom(ask.RoomId, () =>
    {
        lock (_gate)
        {
            var turn = ask.Turns[^1];
            if (!Current(ask) || !ask.Busy || turn.Answer.Length == 0 && (text = text.TrimStart()).Length == 0) return null;
            turn.Answer.Append(text);
            ask.Doing = null;
            return new LiveEvent("side-ask-delta") { Text = text };
        }
    });

    private void Do(SideAsk ask, string doing)
    {
        lock (_gate) ask.Doing = doing;
        Show(ask);
    }

    /// <summary>
    /// CLI가 앱에 묻는 것: 웹 찾기와 공개 사이트 열기만 허용하고(방과 같은 주소 검사) 나머지는 카드 없이 거절한다.
    /// 고치기 · 명령 도구는 아예 주지 않는다 (<see cref="ClaudeArgs.SideAsk"/>). 연 주소는 옆 질문 칸에만 보인다 — 승인 기록에 남기면 본 대화의 줄이 된다.
    /// </summary>
    private async Task<string> DecideAsync(SideAsk ask, ToolPermission asked, CancellationToken ct)
    {
        if (asked.Tool == ClaudeArgs.WebSearchTool) return PermissionDecision.Allow(asked.InputJson);
        if (asked.Tool != ClaudeArgs.WebFetchTool)
            return PermissionDecision.Deny("옆 질문에서는 작업 폴더와 첨부 폴더 밖을 읽거나 다른 도구를 쓸 수 없습니다. 다시 시도하지 말고, 아는 것으로 답하세요.");
        if ((WebFetchSites.WhyNot(TerminalMcp.ParseString(asked.InputJson, "url"), out var url) ?? await rooms.WhyNotResolved(url!, ct)) is { } why)
            return PermissionDecision.Deny($"{why} 이 주소는 가져오지 않습니다. 같은 요청을 다시 하지 마세요.");
        lock (_gate) ask.Turns[^1].Pages.Add(url!.AbsoluteUri);
        Show(ask);
        return PermissionDecision.Allow(System.Text.Json.JsonSerializer.Serialize(new { url = url!.AbsoluteUri, prompt = TerminalMcp.ParseString(asked.InputJson, "prompt") ?? "" }));
    }
}
