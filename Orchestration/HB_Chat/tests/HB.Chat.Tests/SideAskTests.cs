using System.Diagnostics;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>옆 질문: RoomHub + SideAsks, 방의 claude는 fake-claude-session.ps1 · 옆 질문의 claude는 fake-side-ask.ps1.</summary>
public sealed class SideAskTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-sideask-" + Guid.NewGuid().ToString("N"));
    private readonly RoomStore _store;
    private readonly RoomHub _hub;
    private readonly UsageShares _shares;
    private readonly ChatOptions _options;
    private string? _claude; // 옆 질문이 띄울 프로그램 (없으면 가짜)
    private Action? _asking; // 방을 확인한 뒤, 옆 질문을 올리기 전에

    public SideAskTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "ws"));
        Directory.CreateDirectory(Path.Combine(_dir, "projects", "p"));
        File.WriteAllText(Path.Combine(_dir, "ws", ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws") },
            ApprovalTimeoutSeconds = 20,
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _shares = new UsageShares(() => Path.Combine(_dir, "projects"), () => Path.Combine(_dir, "codex"));
        ProcessSpec Fake(string script, string workspace, params string[] args) =>
            new("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "TestData", script), .. args], workspace);
        _hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Log = new ApprovalLog(() => _options.DataFolder),
            Shares = _shares,
            // 실제 DNS 없이 — private.로 시작하는 이름만 사설망으로 풀린다고 본다
            WebFetchResolveCheck = (u, _) => Task.FromResult<string?>(u.Host.StartsWith("private.", StringComparison.Ordinal) ? "사설망 주소로 풀려요." : null),
            ProcessFactory = (_, spec, workspace) => Fake("fake-claude-session.ps1", workspace, spec.SessionId),
            SideAskFactory = (_, workspace) =>
            {
                _asking?.Invoke();
                return _claude is { } path ? new ProcessSpec(path, [], workspace) : Fake("fake-side-ask.ps1", workspace);
            },
            SessionTimings = new() { IdleGrace = TimeSpan.Zero, CloseGrace = TimeSpan.FromSeconds(1) },
        };
    }

    public void Dispose()
    {
        _hub.Dispose();
        ChatApp.DeleteFolder(_dir);
    }

    /// <summary>한 번 말한 방.</summary>
    private Room Talked(PermissionLevel level = PermissionLevel.Command, Func<Room, Room>? shape = null)
    {
        var room = _store.Create("ws", level, "opus", null, shape: shape);
        File.WriteAllText(Transcript(room), ChatApp.User("안녕", 0) + "\n");
        return room;
    }

    private string Transcript(Room room) => Path.Combine(_dir, "projects", "p", room.SessionId + ".jsonl");
    private string Gate(string name) => Path.Combine(_dir, name);
    private void Open(string name) => File.WriteAllText(Gate(name), "");
    private SideAskView? Now(Room room) => _hub.SideAsks.Snapshot(room.Id);

    private static async Task UntilAsync(Func<bool> met, string what)
    {
        var until = DateTime.UtcNow + Wait;
        while (!met())
        {
            Assert.True(DateTime.UtcNow < until, "기다리다 끝남: " + what);
            await Task.Delay(30);
        }
    }

    private async Task<SideAskView> AnsweredAsync(Room room)
    {
        await UntilAsync(() => Now(room) is { Busy: false }, "답 끝");
        return Now(room)!;
    }

    private async Task<string> AskAsync(Room room, string question, string? id = null)
    {
        Assert.Null(_hub.AskSide(room.Id, question, id));
        return (await AnsweredAsync(room)).Turns[^1].Answer;
    }

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [Theory]
    [InlineData(false)] // 답하는 중
    [InlineData(true)]  // 승인 카드를 기다리는 중
    public async Task AsksWhileRoomIsBusy_RoomGoesOnUntouched(bool card)
    {
        var room = Talked();
        var before = File.ReadAllText(Transcript(room));
        var ch = _hub.Subscribe(room.Id);
        Assert.Null(_hub.Send(room.Id, card ? "ask" : $"fgfile {Gate("room")}"));
        LiveEvent? asked = null;
        List<LiveEvent> seen = [];
        async Task ReadUntil(Func<LiveEvent, bool> last)
        {
            using var cts = new CancellationTokenSource(Wait);
            await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
            {
                seen.Add(ev);
                if (ev.Kind == "approval") asked = ev;
                if (last(ev)) return;
            }
        }
        if (card) await ReadUntil(e => e.Kind == "approval");
        else await ReadUntil(e => e.Kind == "start");
        seen.Clear();

        Assert.Null(_hub.AskSide(room.Id, "prompt", null));
        await ReadUntil(e => e.SideAsk is { Busy: false });
        var answer = seen[^1].SideAsk!.Turns.Single();
        Assert.Equal("prompt", answer.Question);
        Assert.Contains("본 대화는 지금도 따로 답하는 중이다", answer.Answer); // 도는 도구가 "끊김"으로 보이는 까닭을 알려 준다
        Assert.DoesNotContain(seen, e => e.Kind is "end" or "start" or "approval-end" or "error");
        Assert.True(_hub.IsBusy(room.Id));
        Assert.Equal(before, File.ReadAllText(Transcript(room)));
        // 새로 연 화면도 본 대화의 상태와 옆 질문을 함께 받는다
        var late = _hub.Subscribe(room.Id);
        Assert.True(late.Reader.TryRead(out var snapshot));
        Assert.True(snapshot!.Busy);
        Assert.Equal("prompt", snapshot.SideAsk!.Turns.Single().Question);

        if (card) Assert.Null(_hub.Decide(room.Id, asked!.Approval!.Id, ApprovalChoice.Allow, null));
        else Open("room");
        await ReadUntil(e => e.Kind == "end");
        Assert.True(seen[^1].Ok);
        Assert.NotNull(Now(room)); // 본 답이 끝나도 옆 질문은 남는다
        Assert.DoesNotContain("본 대화는 지금도", (await FreshAsync(room, "prompt")).Turns[0].Answer);
    }

    private async Task<SideAskView> FreshAsync(Room room, string question)
    {
        await UntilAsync(() => !_hub.IsBusy(room.Id), "방 풀림");
        await AskAsync(room, question);
        return Now(room)!;
    }

    [Fact]
    public async Task FollowUp_SameProcess_NewQuestionReplacesIt()
    {
        var room = Talked();
        var ch = _hub.Subscribe(room.Id);
        Assert.Equal("안녕하세요", await AskAsync(room, "say 안녕하세요"));
        var first = Now(room)!;
        var pid = int.Parse(await AskAsync(room, "pid", first.Id));
        Assert.Equal(pid.ToString(), await AskAsync(room, "pid", first.Id));
        Assert.Equal(["say 안녕하세요", "pid", "pid"], Now(room)!.Turns.Select(t => t.Question));
        Assert.True(Now(room)!.Open);
        Assert.DoesNotContain("쓸 수 있는 것은", await AskAsync(room, "prompt", first.Id)); // 긴 안내는 첫 말에만
        Assert.StartsWith("<system-reminder>", Now(room)!.Turns[^1].Answer); // '/'로 시작하는 물음이 CLI 명령이 되지 않게

        // 글 조각과 통째 알림을 차례로 이으면 지금 상태와 같다
        SideAskView? view = null;
        while (ch.Reader.TryRead(out var ev))
            if (ev.Kind == "side-ask-delta") view = view! with { Turns = [.. view.Turns.SkipLast(1), view.Turns[^1] with { Answer = view.Turns[^1].Answer + ev.Text }] };
            else if (ev.Kind == "side-ask") view = ev.SideAsk;
        Assert.Equal(Now(room)!.Turns.Select(t => t.Answer), view!.Turns.Select(t => t.Answer));

        Assert.Equal("echo 새로", await AskAsync(room, "새로"));
        Assert.NotEqual(first.Id, Now(room)!.Id);
        Assert.Single(Now(room)!.Turns);
        await UntilAsync(() => !Alive(pid), "앞 claude 끝남");
        Assert.Equal(SideAsks.GoneError, _hub.AskSide(room.Id, "이어서", first.Id));
    }

    [Fact]
    public async Task Stop_KeepsHalfAnswer_AndStaysOpen()
    {
        var room = Talked();
        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("never")}", null));
        await UntilAsync(() => Now(room)!.Turns[0].Answer == "half", "답 앞부분");
        Assert.Equal(SideAsks.BusyError, _hub.AskSide(room.Id, "또", null));
        Assert.Equal(SideAsks.BusyError, _hub.AskSide(room.Id, "또", Now(room)!.Id));
        await _hub.StopSideAsk(room.Id, "다른 id");
        Assert.True(Now(room)!.Busy);
        await _hub.StopSideAsk(room.Id, Now(room)!.Id);
        var stopped = await AnsweredAsync(room);
        Assert.Equal(("half", "멈췄어요.", true), (stopped.Turns[0].Answer, stopped.Turns[0].Note, stopped.Open));
        Assert.Equal("다음", await AskAsync(room, "say 다음", stopped.Id));
        Assert.Null(Now(room)!.Turns[1].Note);
    }

    [Fact]
    public async Task StopOrCloseWhileStarting_LeavesNothingRunning()
    {
        var room = Talked();
        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("never")}", null));
        await _hub.StopSideAsk(room.Id, Now(room)!.Id);
        Assert.Equal("멈췄어요.", (await AnsweredAsync(room)).Turns[0].Note);

        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("never")}", null));
        _hub.CloseSideAsk(room.Id, Now(room)!.Id);
        Assert.Null(Now(room));
        await Task.Delay(1500); // 늦게 뜬 claude가 되살리지 않는다
        Assert.Null(Now(room));
        Assert.Equal(0, _hub.SideAsks.Answering);
    }

    /// <summary>묻자마자 닫거나 멈추면 claude를 띄우지도 않는다. 그 틈에 CLI를 바꾸지 않게 띄우기를 그만둘 때까지 센다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedOrStoppedBeforeStart_NeverStarts(bool close)
    {
        var started = Gate("started");
        var rooms = new Rooms();
        using var asks = new SideAsks(rooms);
        var during = -1;
        rooms.First = () => // 올린 뒤 첫 알림 — 아직 띄우기 전
        {
            if (close) asks.Close("r");
            else _ = asks.StopAsync("r", asks.Snapshot("r")!.Id);
            during = asks.Answering;
        };
        Assert.Null(asks.Ask("r", "s", "물음", "물음", new("cmd.exe", ["/c", "echo", "1", ">", started], _dir)));
        Assert.Equal(1, during);
        await UntilAsync(() => asks.Answering == 0, "그만둠");
        await Task.Delay(700); // 띄웠다면 파일이 생길 시간
        Assert.False(File.Exists(started));
        Assert.Equal(close ? null : "멈췄어요.", asks.Snapshot("r")?.Turns[0].Note);
    }

    private sealed class Rooms : ISideAskRooms
    {
        public Action? First;
        public void InRoom(string roomId, Func<LiveEvent?> change)
        {
            change();
            Interlocked.Exchange(ref First, null)?.Invoke();
        }
        public Task<string?> WhyNotResolved(Uri url, CancellationToken ct) => Task.FromResult<string?>(null);
        public void SaveLimits(RateLimitEvent limits) { }
        public void Used(string sessionId, double use) { }
    }

    [Fact]
    public async Task RoomTrashedWhileAsking_LeavesNothing()
    {
        var room = Talked();
        _asking = () =>
        {
            _store.Update(room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
            _hub.CloseSideAsk(room.Id);
        };
        Assert.Contains("휴지통", _hub.AskSide(room.Id, "pid", null));
        Assert.Null(Now(room));
        await UntilAsync(() => _hub.SideAsks.Answering == 0, "그만둠");
    }

    [Fact]
    public async Task FollowUp_ChecksTheFolderAgain()
    {
        var room = Talked();
        await AskAsync(room, "say 하나");
        _options.Workspaces.Remove("ws");
        Assert.Contains("허용 목록", _hub.AskSide(room.Id, "say 둘", Now(room)!.Id));
        Assert.Single(Now(room)!.Turns);
    }

    [Fact]
    public async Task Close_Idle_Dispose_EndTheProcess()
    {
        var room = Talked();
        var pid = int.Parse(await AskAsync(room, "pid"));
        _hub.CloseSideAsk(room.Id, "다른 id"); // 앞 옆 질문의 늦은 닫기
        Assert.NotNull(Now(room));
        _hub.CloseSideAsk(room.Id, Now(room)!.Id);
        Assert.Null(Now(room));
        await UntilAsync(() => !Alive(pid), "닫으면 끝남");

        _hub.SideAsks.IdleFor = TimeSpan.FromSeconds(1);
        pid = int.Parse(await AskAsync(room, "pid"));
        await UntilAsync(() => Now(room) is { Open: false } && !Alive(pid), "쉬면 끝남");
        Assert.Equal(pid.ToString(), Now(room)!.Turns[0].Answer); // 글은 남는다
        Assert.Null(Now(room)!.Turns[0].Note);
        Assert.Equal(SideAsks.EndedError, _hub.AskSide(room.Id, "이어서", Now(room)!.Id));

        _hub.SideAsks.IdleFor = TimeSpan.FromMinutes(10);
        pid = int.Parse(await AskAsync(room, "pid"));
        Assert.True(Alive(pid));
        _hub.Dispose();
        await UntilAsync(() => !Alive(pid), "앱이 끝나면 끝남");
    }

    [Fact]
    public async Task AnswerLimit_EndsIt()
    {
        var room = Talked();
        _hub.SideAsks.AnswerLimit = TimeSpan.FromSeconds(3);
        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("never")}", null));
        var view = await AnsweredAsync(room);
        Assert.Contains("분을 넘어 끝냈어요", view.Turns[0].Note);
        await UntilAsync(() => Now(room) is { Open: false }, "끝남");
    }

    /// <summary>앞 답의 상한이 이어 물은 답을 끊지 않는다.</summary>
    [Fact]
    public async Task AnswerLimit_IsPerAnswer()
    {
        var room = Talked();
        _hub.SideAsks.AnswerLimit = TimeSpan.FromSeconds(6);
        await AskAsync(room, "say 하나");
        _hub.SideAsks.AnswerLimit = TimeSpan.FromMinutes(10);
        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("late")}", Now(room)!.Id));
        await Task.Delay(TimeSpan.FromSeconds(7));
        Open("late");
        Assert.Equal(("half done", null), ((await AnsweredAsync(room)).Turns[^1].Answer, Now(room)!.Turns[^1].Note));
    }

    [Fact]
    public async Task Failures_ShowWhy()
    {
        var room = Talked();
        await AskAsync(room, "die");
        Assert.Equal(("fake died", false), (Now(room)!.Turns[0].Note, Now(room)!.Open));
        _claude = Path.Combine(_dir, "no-claude.exe");
        await AskAsync(room, "물음");
        Assert.NotEmpty(Now(room)!.Turns[0].Note!);
        _claude = null;
        Assert.Equal("다시", await AskAsync(room, "say 다시"));
    }

    [Fact]
    public async Task ThreeAtOnce_OldestRestingGivesWay()
    {
        Room[] rooms = [Talked(), Talked(), Talked(), Talked()];
        Assert.Equal(SideAsks.MaxOpen, rooms.Length - 1);
        foreach (var room in rooms[..3]) Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("all")}", null));
        Assert.Contains("한 번에 3개까지", _hub.AskSide(rooms[3].Id, "say 넷째", null));
        Assert.Null(Now(rooms[3]));
        Open("all");
        foreach (var room in rooms[..3]) Assert.Equal("half done", (await AnsweredAsync(room)).Turns[0].Answer);
        await UntilAsync(() => rooms[..3].All(r => Now(r)!.Open), "셋 다 이어 물을 수 있음");
        await AskAsync(rooms[0], "say 최근", Now(rooms[0])!.Id);

        Assert.Equal("넷째", await AskAsync(rooms[3], "say 넷째"));
        Assert.True(Now(rooms[0])!.Open);
        Assert.Single(rooms[1..3], r => !Now(r)!.Open); // 가장 오래 쉰 하나만
        Assert.All(rooms[1..3], r => Assert.Equal("half done", Now(r)!.Turns[0].Answer));
    }

    [Fact]
    public async Task PressedTwice_OneAnswer()
    {
        var room = Talked();
        var said = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(() => _hub.AskSide(room.Id, "say 하나" + i, null))));
        Assert.Single(said, s => s is null);
        Assert.Single(said, s => s == SideAsks.BusyError);
        await AnsweredAsync(room);
        Assert.Single(Now(room)!.Turns);
    }

    [Fact]
    public async Task HoldingStarts_WaitsForAnswer_EndsResting()
    {
        var room = Talked();
        Assert.Null(_hub.AskSide(room.Id, $"wait {Gate("hold")}", null));
        Assert.Null(_hub.TryHoldStarts(out var active));
        Assert.Equal(1, active);
        Open("hold");
        await UntilAsync(() => Now(room) is { Busy: false, Open: true }, "쉼");
        using (_hub.TryHoldStarts(out active))
        {
            Assert.Equal(0, active);
            Assert.False(Now(room)!.Open);
            Assert.Equal(RoomHub.StartsHeldError, _hub.AskSide(room.Id, "say 1", null));
        }
        Assert.Equal("1", await AskAsync(room, "say 1"));
    }

    [Theory]
    [InlineData("WebSearch query 날씨", "allow", null)]
    [InlineData("WebFetch url https://example.com/a", "allow", "https://example.com/a")]
    [InlineData("WebFetch url https://private.example.com/", "deny: 사설망 주소로 풀려요.", null)]
    [InlineData("WebFetch url http://127.0.0.1:5290/", "deny: ", null)]
    [InlineData("Read file_path C:/secret.txt", "deny: 옆 질문에서는", null)]
    [InlineData("Bash command dir", "deny: 옆 질문에서는", null)]
    public async Task Permissions_OnlyPublicWeb_NoCard_NoRecord(string ask, string answer, string? page)
    {
        var room = Talked(PermissionLevel.App); // 방의 단계와 상관없이
        var ch = _hub.Subscribe(room.Id);
        Assert.StartsWith(answer, await AskAsync(room, "ask " + ask));
        Assert.Equal(page is null ? [] : [page], Now(room)!.Turns[0].Pages);
        while (ch.Reader.TryRead(out var ev)) Assert.NotEqual("approval", ev.Kind);
        Assert.Empty(Directory.EnumerateFiles(_options.DataFolder, "approvals*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Use_AddedToTheRoomOnce()
    {
        var room = Talked();
        await AskAsync(room, "use 10");
        await AskAsync(room, "use 4", Now(room)!.Id);
        Assert.Equal([(room.SessionId, 70.0)], _shares.Used(false, 5, DateTimeOffset.Now).Select(u => (u.Session, u.Total))); // (10 + 4) × 5
    }

    /// <summary>글자 수는 되지만 CLI가 한 줄로 못 받는 크기 (한글은 한 글자가 3바이트).</summary>
    [Fact]
    public async Task TooManyBytes_Refused_FirstAndFollowUp()
    {
        var room = Talked();
        var big = new string('가', 50_000);
        Assert.Contains("120KB까지", _hub.AskSide(room.Id, big, null));
        Assert.Null(Now(room));
        await AskAsync(room, "say 하나");
        Assert.Contains("120KB까지", _hub.AskSide(room.Id, big, Now(room)!.Id));
        Assert.Single(Now(room)!.Turns);
    }

    [Fact]
    public void Refusals_SayWhy()
    {
        var room = Talked();
        Assert.Contains("적어", _hub.AskSide(room.Id, "  ", null));
        Assert.Contains("너무 길어요", _hub.AskSide(room.Id, new string('가', RoomHub.MaxPromptChars + 1), null));
        Assert.Contains("없는 방", _hub.AskSide("000000000000", "물음", null));
        Assert.Equal(SideAsks.GoneError, _hub.AskSide(room.Id, "물음", "없는id"));
        Assert.Contains("아직 대화가 없어요", _hub.AskSide(_store.Create("ws", PermissionLevel.Read, "opus", null).Id, "물음", null));
        Assert.Contains("복제한 방", _hub.AskSide(_store.Create("ws", PermissionLevel.Read, "opus", null, forkOf: room.SessionId).Id, "물음", null));
        Assert.Contains("Codex", _hub.AskSide(Talked(shape: r => r with { Engine = RoomEngines.Codex }).Id, "물음", null));
        Assert.Contains("휴지통", _hub.AskSide(Talked(shape: r => r with { DeletedAt = DateTimeOffset.Now }).Id, "물음", null));
        Assert.Contains("허용 목록", _hub.AskSide(Talked(shape: r => r with { Workspace = "gone" }).Id, "물음", null));
        Assert.Equal(0, _hub.SideAsks.Answering);
    }
}
