using System.Threading.Channels;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>끊긴 답 잇기: 답하는 도중 앱이 꺼졌거나 구독 한도에 걸린 방에 줄이 남고, 누르거나 예약한 것만 잇는다. 진짜 claude 대신 TestData/fake-claude.ps1.</summary>
public sealed class RoomCutTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-cut-").FullName;
    private readonly ChatOptions _options;
    private readonly RoomStore _store;
    private readonly UsageLimits _limits;
    private readonly List<RoomHub> _hubs = [];
    private readonly Room _room;

    public RoomCutTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "ws"));
        Directory.CreateDirectory(Path.Combine(_dir, "projects", "F--ws"));
        Directory.CreateDirectory(Path.Combine(_dir, "data"));
        File.WriteAllText(McpFile, """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws") },
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _limits = new UsageLimits(() => Path.Combine(_dir, "data"));
        _room = _store.Create("ws", PermissionLevel.Command, "opus", null);
    }

    public void Dispose()
    {
        foreach (var hub in _hubs) hub.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string McpFile => Path.Combine(_dir, "ws", ".mcp.json");
    private Room Now => _store.Get(_room.Id)!;
    private string TranscriptOf(string session) => Path.Combine(_dir, "projects", "F--ws", session + ".jsonl");

    private RoomHub Start()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude.ps1");
        var hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Queues = new RoomQueues(() => Path.Combine(_dir, "data")),
            Limits = _limits,
            ProcessFactory = (_, spec, workspace) => new ProcessSpec("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, spec.SessionId, Path.Combine(_dir, "tasks"), TranscriptOf(spec.SessionId)], workspace),
        };
        _hubs.Add(hub);
        return hub;
    }

    private static async Task<LiveEvent> Until(Channel<LiveEvent> ch, string kind)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
            if (ev.Kind == kind) return ev;
        throw new InvalidOperationException("알림이 끝남");
    }

    private async Task<LiveEvent> Say(RoomHub hub, string text)
    {
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Send(_room.Id, text));
        var end = await Until(ch, "end");
        await Until(ch, "idle");
        hub.Unsubscribe(_room.Id, ch);
        return end;
    }

    /// <summary>되돌리기 · 미리보기는 답을 준 뒤에 방을 푼다.</summary>
    private async Task Freed(RoomHub hub)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (hub.IsBusy(_room.Id))
        {
            Assert.True(DateTime.UtcNow < until, "방이 풀리지 않음");
            await Task.Delay(20);
        }
    }

    /// <summary>답하는 도중 앱이 꺼진 방 (말은 대화에 들어갔다).</summary>
    private async Task CutByExit()
    {
        var hub = Start();
        await Say(hub, "say 1");
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Send(_room.Id, "hangpid"));
        await Until(ch, "approval");
        hub.Dispose();
        // 앱은 말이 대화에 들어간 것을 보고 큐 파일에서 뺀다 — 가짜 CLI는 그 줄을 내지 않는다
        Assert.True(Assert.Single(new RoomQueues(() => Path.Combine(_dir, "data")).Read(_room.Id)!).Unsure);
        File.Delete(Path.Combine(_dir, "data", "room-queue", _room.Id + ".json"));
    }

    private async Task<RoomHub> CutByLimit(int? seconds = 3600)
    {
        var hub = Start();
        await Say(hub, seconds is { } s ? $"limit {s}" : "limit");
        return hub;
    }

    [Fact]
    public async Task Exit_LeavesACut_ThatOneClickContinues()
    {
        await CutByExit();
        var started = Now.RunStartedAt;
        var hub = Start();
        hub.MarkCuts();
        var cut = Now.Cut!;
        Assert.Equal((CutReason.App, started!.Value), (cut.Reason, cut.StartedAt));
        Assert.Null(Now.RunStartedAt);

        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Continue(_room.Id, cut.Id));
        Assert.Contains("답하는 중", hub.Continue(_room.Id, cut.Id)); // 두 번 누르기
        var prompt = (await Until(ch, "start")).Prompt!;
        Assert.Equal("이어서 하기", RoomRelay.Speaker(prompt));
        Assert.StartsWith("앞 답이 앱이 꺼지면서", RoomRelay.Body(prompt));
        Assert.DoesNotContain("보고", prompt);
        Assert.True((await Until(ch, "end")).Ok);
        await Until(ch, "idle");
        Assert.Null(Now.Cut);
        Assert.Contains("이미 이었거나", hub.Continue(_room.Id, cut.Id));
    }

    [Fact]
    public async Task Exit_ClosedCut_DoesNotComeBack()
    {
        await CutByExit();
        var hub = Start();
        hub.MarkCuts();
        Assert.Null(hub.DismissCut(_room.Id, Now.Cut!.Id));
        Start().MarkCuts();
        Assert.Null(Now.Cut);
        // 닫은 뒤의 다음 말에 "앞 실행이 끊겼어요" · "앱 밖에서 바뀌었어요"가 뜨지 않는다
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Send(_room.Id, "hello"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
        {
            Assert.NotEqual("notice", ev.Kind);
            if (ev.Kind == "idle") break;
        }
    }

    /// <summary>말이 대화에 들어갔는지 모르면 "보내지 못한 말"이 맡고, 대화가 늘지 않았으면 이을 답이 없다.</summary>
    [Fact]
    public async Task Exit_NoCut_WhenTheMessageMayNotHaveArrived()
    {
        var hub = Start();
        await Say(hub, "say 1");
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Send(_room.Id, "hangpid"));
        await Until(ch, "approval");
        hub.Dispose();
        Start().MarkCuts();
        Assert.Null(Now.Cut);

        File.Delete(Path.Combine(_dir, "data", "room-queue", _room.Id + ".json"));
        _store.Update(_room.Id, r => r with { KnownSize = new FileInfo(TranscriptOf(r.SessionId)).Length });
        Start().MarkCuts();
        Assert.Null(Now.Cut);
        Assert.NotNull(Now.RunStartedAt);
    }

    /// <summary>예전에 남은 "보냈는지 확실하지 않은 말"은 이번에 끊긴 답과 상관없다.</summary>
    [Fact]
    public async Task Exit_GetsACut_EvenWithAnOlderUnsureMessage()
    {
        async Task Hang(RoomHub hub)
        {
            var ch = hub.Subscribe(_room.Id);
            Assert.Null(hub.Send(_room.Id, "hangpid"));
            await Until(ch, "approval");
            hub.Dispose();
        }
        await Hang(Start());
        var second = Start();
        second.MarkCuts();
        Assert.Null(Now.Cut);
        await Say(second, "say 1");
        await Hang(second);
        // 둘째 말은 대화에 들어갔다 — 첫 말만 남는다
        var files = new RoomQueues(() => Path.Combine(_dir, "data"));
        var left = files.Read(_room.Id)!;
        Assert.Equal(2, left.Count);
        files.Save(_room.Id, [left[0]]);
        Start().MarkCuts();
        Assert.Equal(CutReason.App, Now.Cut?.Reason);
    }

    /// <summary>앱이 꺼지면 예약은 없어진다 — 말없이 없애지 않고, "이미 보고했으니"를 가르는 때도 첫 끊김 그대로.</summary>
    [Fact]
    public void Exit_OverAReservedCut_SaysTheReservationIsGone()
    {
        var first = DateTimeOffset.Now.AddHours(-1);
        var codex = _store.Create("ws", PermissionLevel.Command, "gpt-test", null, shape: r => r with
        {
            Engine = RoomEngines.Codex, RunStartedAt = DateTimeOffset.Now,
            Cut = new RoomCut("cut", CutReason.Limit, first) { ReserveAt = DateTimeOffset.Now.AddHours(1) },
        });
        Start().MarkCuts();
        var cut = _store.Get(codex.Id)!.Cut!;
        Assert.Equal((CutReason.App, first, null), (cut.Reason, cut.StartedAt, cut.ReserveAt));
        Assert.Contains("예약은 없앴어요", cut.Note);
    }

    [Fact]
    public void Exit_CodexRoom_GetsACut_TrashedRoomDoesNot()
    {
        var codex = _store.Create("ws", PermissionLevel.Command, "gpt-test", null, shape: r => r with { Engine = RoomEngines.Codex, RunStartedAt = DateTimeOffset.Now });
        var trashed = _store.Create("ws", PermissionLevel.Command, "gpt-test", null,
            shape: r => r with { Engine = RoomEngines.Codex, RunStartedAt = DateTimeOffset.Now, DeletedAt = DateTimeOffset.Now });
        Start().MarkCuts();
        Assert.Equal(CutReason.App, _store.Get(codex.Id)!.Cut!.Reason);
        Assert.Null(_store.Get(trashed.Id)!.Cut);
        Assert.Null(Now.Cut);
    }

    [Fact]
    public async Task Limit_LeavesACut_WithItsWindow()
    {
        var hub = Start();
        var end = await Say(hub, "limit 3600");
        Assert.Equal((false, "구독 한도(5시간)에 걸려 끊겼어요", null), (end.Ok, end.Text, end.Prompt));
        var cut = Now.Cut!;
        Assert.Equal((CutReason.Limit, "5시간", null), (cut.Reason, cut.Window, cut.ReserveAt));
        Assert.InRange(cut.ResetsAt!.Value, DateTimeOffset.Now.AddMinutes(58), DateTimeOffset.Now.AddMinutes(61));
        Assert.Equal(end.Text, Now.LastError);

        // 새 말을 보내 답을 받으면 사라진다
        await Say(hub, "hello");
        Assert.Null(Now.Cut);

        // 보통 실패는 끊긴 답이 아니다
        await Say(hub, "fail");
        Assert.Null(Now.Cut);
    }

    /// <summary>한도 창 알림은 한 프로세스에서 처음에만 오고, 다른 모델의 막힌 창이 섞여 오기도 한다 — 이 턴이 걸린 창을 쓴다.</summary>
    [Theory]
    [InlineData("again")]
    [InlineData("other")]
    public async Task Limit_UsesTheWindowThatStoppedThisTurn(string how)
    {
        await Say(Start(), "limit 3600 " + how);
        var cut = Now.Cut!;
        Assert.Equal("5시간", cut.Window);
        Assert.InRange(cut.ResetsAt!.Value, DateTimeOffset.Now.AddMinutes(58), DateTimeOffset.Now.AddMinutes(61));
    }

    [Fact]
    public async Task Limit_Closed_TakesTheFailureLineAway()
    {
        var hub = await CutByLimit();
        Assert.NotNull(Now.LastError);
        Assert.Null(hub.DismissCut(_room.Id, Now.Cut!.Id));
        Assert.Equal((null, null), (Now.Cut, Now.LastError));
    }

    [Fact]
    public async Task Limit_UnknownWindow_CannotBeReserved()
    {
        var hub = await CutByLimit(seconds: null);
        Assert.Equal("구독 한도에 걸려 끊겼어요", RoomHub.CutText(Now.Cut!));
        Assert.Contains("알 수 없어", hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));

        _store.Update(_room.Id, r => r with { Cut = r.Cut! with { ResetsAt = DateTimeOffset.Now.AddMinutes(-1) } });
        Assert.Contains("지났어요", hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));
        Assert.Null(Now.Cut!.ReserveAt);
    }

    /// <summary>잇는 말은 새 일이 아니다 — 앞선 보고가 그대로 유효하다. 앱이 남긴 합치기 결과는 그 답의 보고가 아니다.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public async Task Limit_Subroom_IsToldNotToReportAgain(int saidAfter, bool told)
    {
        _store.Update(_room.Id, r => r with { IsSub = true });
        var hub = await CutByLimit();
        _store.Update(_room.Id, r => r with { Report = new RoomReport("r1", RoomReportKind.Done, "끝", r.Cut!.StartedAt.AddSeconds(2)) { SaidAt = r.Cut.StartedAt.AddSeconds(saidAfter) } });
        var asked = Now.AskedAt;
        Assert.NotNull(asked);
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Continue(_room.Id, Now.Cut!.Id));
        Assert.Equal(told, (await Until(ch, "start")).Prompt!.Contains("이미 보고했으니"));
        await Until(ch, "idle");
        Assert.Equal((asked, told), (Now.AskedAt, RoomList.Reported(Now)));
    }

    /// <summary>RND 사이클을 켠 방은 5시간 안에 풀리는 한도면 앱이 예약해 둔다 — 단추를 누를 사용자가 없다. 다른 방은 예약하지 않는다.</summary>
    [Theory]
    [InlineData(true, 3600, true)]
    [InlineData(true, 6 * 3600, false)]
    [InlineData(true, null, false)]
    [InlineData(false, 3600, false)]
    public async Task Limit_InARndRoom_IsReserved(bool rnd, int? seconds, bool reserved)
    {
        _store.Update(_room.Id, r => r with { Level = PermissionLevel.App, Rnd = rnd });
        var hub = await CutByLimit(seconds: seconds);
        Assert.Equal(reserved ? Now.Cut!.ResetsAt!.Value.AddMinutes(1) : null, Now.Cut!.ReserveAt);
        if (!reserved) return;
        var ch = hub.Subscribe(_room.Id);
        hub.RunReservations(Now.Cut.ReserveAt!.Value.AddSeconds(1));
        Assert.StartsWith("앞 답이 구독 한도에", RoomRelay.Body((await Until(ch, "start")).Prompt!));
        await Until(ch, "idle");
    }

    /// <summary>저절로 잇달아 잇는 것은 세 번까지고 까닭이 남는다. 이미 지난 때로는 예약하지 않는다.</summary>
    [Fact]
    public void Limit_InARndRoom_StopsAfterAFewResumes()
    {
        static RoomCut Next(RoomCut? cut, int minutes) => RoomHub.NextCut(cut, new RunResult(false, false, "까닭", null, null, null, 0, 0, null) { Limit = new("5시간", DateTimeOffset.Now.AddMinutes(minutes)) },
            said: true, resume: cut is not null, DateTimeOffset.Now, rnd: true)!;
        var cut = Next(null, 60);
        for (var i = 1; i <= RndCycle.MaxResumes; i++, cut = Next(cut, 60)) Assert.Equal((i, true), (cut.Auto, cut.ReserveAt is not null));
        Assert.Null(cut.ReserveAt);
        Assert.Contains("저절로 잇지 않아요", cut.Note);
        Assert.Null(Next(null, -1).ReserveAt);
    }

    /// <summary>앱이 건 예약은 RND 사이클을 끄면 멈추고 다시 켜면 산다. 사용자가 누른 예약은 스위치와 상관없다.</summary>
    [Fact]
    public async Task Reservation_ByTheApp_StopsWithTheSwitch()
    {
        void Rnd(bool on) => _store.Update(_room.Id, r => r with { Level = PermissionLevel.App, Rnd = on });
        Rnd(true);
        var hub = await CutByLimit();
        var at = Now.ReserveAt!.Value;
        Rnd(false);
        hub.RunReservations(at.AddSeconds(1));
        Assert.Equal((false, null), (hub.IsBusy(_room.Id), Now.ReserveAt));
        Rnd(true);
        Assert.Equal(at, Now.ReserveAt);
        Rnd(false);
        Assert.Null(hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));
        Assert.Equal(at, Now.ReserveAt);
    }

    /// <summary>앱이 건 예약은 다른 한도에 막혀 있어도 그것이 곧 풀리면 그때로 미룬다. 오래 걸리면 까닭을 남기고 그만둔다.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(6, false)]
    public async Task Reservation_ByTheApp_WaitsForTheOtherLimit(int hours, bool waits)
    {
        _store.Update(_room.Id, r => r with { Level = PermissionLevel.App, Rnd = true });
        var hub = await CutByLimit();
        var at = Now.ReserveAt!.Value;
        var other = at.AddHours(hours);
        _limits.SaveClaude(new RateLimitEvent([new("seven_day", 100, other, "rejected")], "rejected", false));
        hub.RunReservations(at.AddSeconds(1));
        Assert.Equal((false, waits ? other.AddMinutes(1) : null, waits), (hub.IsBusy(_room.Id), Now.ReserveAt, Now.Cut!.Note is null));
    }

    /// <summary>예약하지 않으면 저절로 가지 않고, 예약하면 풀리고 1분 뒤 한 번만 간다.</summary>
    [Fact]
    public async Task Reservation_ContinuesOnce_AfterTheReset()
    {
        var hub = await CutByLimit();
        var ch = hub.Subscribe(_room.Id);
        var reset = Now.Cut!.ResetsAt!.Value;
        hub.RunReservations(reset.AddMinutes(2));
        Assert.False(hub.IsBusy(_room.Id));

        Assert.Null(hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));
        await Until(ch, "cut");
        Assert.Equal(reset.AddMinutes(1), Now.Cut!.ReserveAt);
        hub.RunReservations(reset.AddSeconds(30));
        Assert.False(hub.IsBusy(_room.Id));

        // 새 실행을 막는 동안(CLI 올리기)은 기다린다
        using (hub.TryHoldStarts(out _))
        {
            hub.RunReservations(reset.AddMinutes(2));
            Assert.Equal((false, reset.AddMinutes(1)), (hub.IsBusy(_room.Id), Now.Cut!.ReserveAt));
        }

        hub.RunReservations(reset.AddMinutes(2));
        Assert.Null(Now.Cut?.ReserveAt);
        var resume = RoomRelay.Body((await Until(ch, "start")).Prompt!);
        Assert.StartsWith("앞 답이 구독 한도에", resume);
        Assert.Contains("됐는지 먼저 확인", resume);
        await Until(ch, "idle");
        Assert.Null(Now.Cut);
        hub.RunReservations(reset.AddMinutes(4));
        Assert.False(hub.IsBusy(_room.Id));
    }

    [Fact]
    public async Task Reservation_Cancelled_DoesNotRun()
    {
        var hub = await CutByLimit();
        var id = Now.Cut!.Id;
        Assert.Null(hub.Reserve(_room.Id, id, DateTimeOffset.Now));
        Assert.Null(hub.Unreserve(_room.Id, id));
        hub.RunReservations(Now.Cut!.ResetsAt!.Value.AddMinutes(2));
        Assert.Equal((false, id), (hub.IsBusy(_room.Id), Now.Cut!.Id));
    }

    [Theory]
    [InlineData("late", "30분 넘게")]
    [InlineData("other", "다른 한도")]
    [InlineData("grown", "앱 밖에서")]
    public async Task Reservation_GivesUp_WithAReason(string why, string note)
    {
        var hub = await CutByLimit();
        var reset = Now.Cut!.ResetsAt!.Value;
        Assert.Null(hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));
        if (why == "other") _limits.SaveClaude(new RateLimitEvent([new("seven_day", 100, reset.AddDays(1), "rejected")], "rejected", false));
        if (why == "grown") File.AppendAllText(TranscriptOf(Now.SessionId), """{"type":"user"}""" + "\n");
        hub.RunReservations(reset.AddMinutes(why == "late" ? 40 : 2));
        Assert.False(hub.IsBusy(_room.Id));
        Assert.Null(Now.Cut!.ReserveAt);
        Assert.Contains(note, Now.Cut.Note);
        Assert.Null(hub.Continue(_room.Id, Now.Cut.Id)); // 직접 누르면 된다
    }

    /// <summary>다른 모델에만 걸리는 한도는 이 방의 예약을 막지 않는다.</summary>
    [Fact]
    public async Task Reservation_IgnoresAnotherModelsLimit()
    {
        var hub = await CutByLimit();
        var reset = Now.Cut!.ResetsAt!.Value;
        Assert.Null(hub.Reserve(_room.Id, Now.Cut!.Id, DateTimeOffset.Now));
        _limits.SaveClaude(new RateLimitEvent([new("seven_day_overage_included", 100, reset.AddDays(1), "rejected")], "rejected", false));
        var ch = hub.Subscribe(_room.Id);
        hub.RunReservations(reset.AddMinutes(2));
        Assert.Null(Now.Cut?.Note);
        await Until(ch, "idle");
        Assert.Null(Now.Cut);
    }

    /// <summary>여러 방은 1분 간격으로 하나씩, 이른 예약부터.</summary>
    [Fact]
    public async Task Reservations_GoOneByOne()
    {
        var hub = Start();
        var now = DateTimeOffset.Now;
        Room Reserved(int minutesAgo) => _store.Create("ws", PermissionLevel.Command, "opus", null, shape: r => r with
        {
            Cut = new RoomCut("cut", CutReason.Limit, now) { ReserveAt = now.AddMinutes(-minutesAgo) },
        });
        var (second, first) = (Reserved(1), Reserved(5));
        var ch = hub.Subscribe(first.Id);
        hub.RunReservations(now);
        await Until(ch, "start");
        hub.RunReservations(now.AddSeconds(30));
        Assert.NotNull(_store.Get(second.Id)!.Cut!.ReserveAt);
        hub.RunReservations(now.AddSeconds(60));
        Assert.Null(_store.Get(second.Id)!.Cut?.ReserveAt);
        await Until(ch, "idle");
    }

    /// <summary>시작하지 못한 "이어서 하기"는 줄이 남아 다시 누를 수 있다 — 입력칸이나 "보내지 못한 말"로 가지 않는다.</summary>
    [Fact]
    public async Task Continue_NotStarted_KeepsTheCut()
    {
        var hub = await CutByLimit();
        var id = Now.Cut!.Id;
        File.Delete(McpFile);
        var ch = hub.Subscribe(_room.Id);
        Assert.Null(hub.Continue(_room.Id, id));
        var end = await Until(ch, "end");
        Assert.Equal((false, null, null), (end.Ok, end.Prompt, end.Unsent));
        await Until(ch, "idle");
        Assert.Equal(id, Now.Cut!.Id);
        Assert.StartsWith("잇지 못했어요", Now.Cut.Note);
    }

    /// <summary>저절로 이은 수는 앱이 이을 때만 이어 센다 — 사용자가 직접 이으면 처음부터.</summary>
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public async Task Continue_ByTheUser_StartsTheCountOver(bool byTheApp, int count)
    {
        _store.Update(_room.Id, r => r with { Level = PermissionLevel.App, Rnd = true });
        var hub = await CutByLimit();
        _store.Update(_room.Id, r => r with { Cut = r.Cut! with { Auto = 2 } });
        File.Delete(McpFile); // 시작하지 못하면 이으려던 줄이 그대로 남는다
        var ch = hub.Subscribe(_room.Id);
        if (byTheApp) hub.RunReservations(Now.ReserveAt!.Value.AddSeconds(1));
        else Assert.Null(hub.Continue(_room.Id, Now.Cut!.Id));
        await Until(ch, "idle");
        Assert.Equal(count, Now.Cut!.Auto);
    }

    /// <summary>이은 답이 또 끝나지 못하면 줄이 남는다 — 사용자가 멈춘 것은 빼고. 또 한도에 걸린 줄은 첫 끊김의 때를 잇는다.</summary>
    [Fact]
    public void Continue_ThatFailsAgain_KeepsTheCut()
    {
        var first = DateTimeOffset.Now.AddHours(-5);
        var cut = new RoomCut("cut", CutReason.App, first);
        static RunResult Ended(bool ok, bool cancelled = false, LimitHit? limit = null) => new(ok, cancelled, ok ? null : "까닭", null, null, null, 0, 0, null) { Limit = limit };
        RoomCut? Next(RunResult result, bool said = true, bool resume = true) => RoomHub.NextCut(cut, result, said, resume, DateTimeOffset.Now, rnd: false);

        var failed = Next(Ended(false))!;
        Assert.Equal((cut.Id, true), (failed.Id, failed.Note is { Length: > 0 }));
        var limited = Next(Ended(false, limit: new("5시간", DateTimeOffset.Now)))!;
        Assert.Equal((CutReason.Limit, first), (limited.Reason, limited.StartedAt));
        Assert.Null(Next(Ended(true)));
        Assert.Null(Next(Ended(false, cancelled: true)));
        Assert.Null(Next(Ended(false), resume: false)); // 새 말은 끊긴 답을 대신한다
        Assert.Same(cut, Next(Ended(true), said: false, resume: false)); // 하위 방 보고 · 자동 답
    }

    /// <summary>되돌리면 줄도 사라지고, 되살리면 예약 없이 돌아온다.</summary>
    [Fact]
    public async Task Undo_TakesTheCutAway_RedoBringsItBack()
    {
        var hub = Start();
        await Say(hub, "edit");
        await Say(hub, "edit");
        var cut = new RoomCut("cut", CutReason.Limit, DateTimeOffset.Now) { Window = "5시간", ReserveAt = DateTimeOffset.Now.AddHours(1) };
        _store.Update(_room.Id, r => r with { Cut = cut });
        var (ask, _) = await hub.PreviewUndoAsync(_room.Id);
        await Freed(hub);
        var (undone, error) = await hub.UndoAsync(_room.Id, ask!.Ask, files: false);
        Assert.Null(error);
        Assert.Null(Now.Cut);
        await Freed(hub);
        Assert.Null((await hub.RedoAsync(_room.Id, undone!.Step)).Error);
        Assert.Equal(cut with { ReserveAt = null }, Now.Cut);
    }
}
