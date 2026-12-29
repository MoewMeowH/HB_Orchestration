using HB.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>예약 작업 돌리기: 때가 되면 새 방에서 돌고, 볼 것이 있을 때만 알리고, 사람이 없는 동안의 카드는 바로 거절한다. 진짜 claude 대신 TestData/fake-claude.ps1.</summary>
public sealed class ScheduleRunTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-sched-").FullName;
    private readonly ChatOptions _options;
    private readonly RoomStore _rooms;
    private readonly UsageLimits _limits;
    private readonly ScheduleStore _store;
    private readonly List<RoomHub> _hubs = [];
    private readonly List<ScheduleRunner> _runners = [];
    private readonly UserTodos _todos;
    private RoomHub _hub;
    private ScheduleRunner _runner;

    /// <summary>예약을 만든 때와 첫 때 (6시간마다 — 다음 정각).</summary>
    private static readonly DateTimeOffset Made = new(DateTime.Now.Date.AddHours(1));
    private static readonly DateTimeOffset Due = Made.AddHours(5);

    public ScheduleRunTests()
    {
        foreach (var folder in (string[])["ws", "projects/F--ws", "data"]) Directory.CreateDirectory(Path.Combine(_dir, folder));
        File.WriteAllText(Path.Combine(_dir, "ws", ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws") },
        };
        _rooms = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _limits = new UsageLimits(() => Path.Combine(_dir, "data"));
        _store = new ScheduleStore(Path.Combine(_dir, "data", "schedules.json"));
        _todos = new UserTodos(Path.Combine(_dir, "data", "user-todos.json"));
        (_hub, _runner) = Start();
    }

    public void Dispose()
    {
        foreach (var runner in _runners) runner.Close();
        foreach (var hub in _hubs) hub.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>앱을 켠다 (다시 켜면 새 허브 · 새 돌리기, 저장소는 그대로).</summary>
    private (RoomHub Hub, ScheduleRunner Runner) Start(TimeSpan? maxRun = null)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude.ps1");
        var hub = new RoomHub(_rooms, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Queues = new RoomQueues(() => Path.Combine(_dir, "data")),
            Limits = _limits,
            Todos = _todos,
            Log = new ApprovalLog(() => Path.Combine(_dir, "data")),
            ProcessFactory = (_, spec, workspace) => new ProcessSpec("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, spec.SessionId, Path.Combine(_dir, "tasks"), TranscriptOf(spec.SessionId)], workspace),
        };
        var runner = new ScheduleRunner(_store, _rooms, hub, Options.Create(_options), NullLogger<ScheduleRunner>.Instance)
        {
            Poll = TimeSpan.FromMilliseconds(100), MaxRun = maxRun ?? TimeSpan.FromMinutes(5),
        };
        _hubs.Add(hub);
        _runners.Add(runner);
        return (hub, runner);
    }

    private string TranscriptOf(string session) => Path.Combine(_dir, "projects", "F--ws", session + ".jsonl");

    private string Make(string task, string name = "밤 시험", PermissionLevel level = PermissionLevel.App, string workspace = "ws", string model = "opus")
    {
        Assert.Null(_store.Save(null, new ScheduleSpec(name, "run: " + task, null, new ScheduleWhen(ScheduleKind.Hours, null, null, 6), workspace, level, model, null), Made));
        return _store.All()[^1].Id;
    }

    private ScheduleRun Last(string id) => _store.Get(id)!.Runs[0];

    private static async Task Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, what);
            await Task.Delay(20);
        }
    }

    private async Task<ScheduleRun> Ended(string id)
    {
        await Until(() => Last(id).Outcome != ScheduleOutcome.Running && Last(id).EndedAt is not null, "예약 작업이 끝나지 않음");
        return Last(id);
    }

    /// <summary>방이 열려 첫 말을 받을 때까지.</summary>
    private async Task<Room> Opened(string id)
    {
        await Until(() => Last(id).RoomId is { } room && _hub.IsBusy(room), "예약 방이 열리지 않음");
        return _rooms.Get(Last(id).RoomId!)!;
    }

    private void EndFlow(Room room) => File.WriteAllText(TranscriptOf(room.SessionId) + ".flow", "\"ok\"\nend\n");

    private Room RoomOf(ScheduleRun run) => _rooms.Get(run.RoomId!)!;

    [Fact]
    public async Task Quiet_RunsInItsOwnRoom_AndTellsNoOne()
    {
        var id = Make("say 1");
        _runner.Tick(Due.AddSeconds(-1));
        Assert.Empty(_store.Get(id)!.Runs);

        _runner.Tick(Due);
        Assert.Equal(Due.AddHours(6), _store.Get(id)!.NextAt);
        var run = await Ended(id);
        Assert.Equal((ScheduleOutcome.Quiet, null, 0), (run.Outcome, run.Text, run.Blocked));
        var room = RoomOf(run);
        Assert.True(room.OffList);
        Assert.True(room.AskRunMode);
        Assert.Equal((PermissionLevel.App, "opus", $"밤 시험 · {Due:MM-dd} 06:00"), (room.Level, room.Model, room.Title));
        Assert.Empty(_runner.Alerts);

        _runner.Tick(Due.AddMinutes(1)); // 같은 때에 두 번 돌지 않는다
        Assert.Single(_store.Get(id)!.Runs);
    }

    /// <summary>알린 글이 없어도 사용자에게 부탁한 일이 남았으면 알리고 방을 꺼낸다.</summary>
    [Fact]
    public async Task Quiet_WithTodoLeft_Rings()
    {
        var id = Make("flow");
        _runner.Tick(Due);
        var room = await Opened(id);
        Assert.Null(_todos.Apply(room.Id, [new("눈으로 확인하기")], [], DateTimeOffset.Now).Error);
        EndFlow(room);
        var run = await Ended(id);
        Assert.Equal((ScheduleOutcome.Alert, "부탁한 일 1개를 남겼어요."), (run.Outcome, run.Text));
        await Until(() => _runner.Alerts.Count == 1, "알리지 않음");
        Assert.False(RoomOf(run).OffList);
    }

    [Fact]
    public async Task Notice_RingsOnce_WhenTheRunEnds()
    {
        var id = Make("flow");
        _runner.Tick(Due);
        var room = await Opened(id);
        Assert.Null(_runner.Notify(room.Id, "시험 2개 실패"));
        Assert.Null(_runner.Notify(room.Id, "로그는 답에 있음"));
        Assert.Contains("너무 깁니다", _runner.Notify(room.Id, new string('가', ScheduleStore.MaxTextChars)));
        Assert.Contains("비었습니다", _runner.Notify(room.Id, " \u200b\n"));
        Assert.Empty(_runner.Alerts); // 도는 중에는 울리지 않는다
        Assert.True(_rooms.Get(room.Id)!.OffList);

        EndFlow(room);
        var run = await Ended(id);
        Assert.Equal((ScheduleOutcome.Alert, "시험 2개 실패\n로그는 답에 있음"), (run.Outcome, run.Text));
        await Until(() => _runner.Alerts.Count > 0, "알림이 없음");
        var alert = Assert.Single(_runner.Alerts);
        Assert.Equal((run.Id, "밤 시험", run.Text, room.Id, false), (alert.Id, alert.Name, alert.Text, alert.RoomId, alert.Failed));
        Assert.False(_rooms.Get(room.Id)!.OffList);
        Assert.Contains("이미 끝났습니다", _runner.Notify(room.Id, "늦은 글"));
        Assert.Contains("예약 작업 방에서만", _runner.Notify(_rooms.Create("ws", PermissionLevel.Read, "opus", null).Id, "글"));
    }

    [Theory]
    [InlineData("fail", "boom")]
    [InlineData("nomcp", "알리기 도구가 붙지 않아")]
    [InlineData("limit 3600", "한도")]
    public async Task Failure_IsToldEvenWhenTheConductorSaidNothing(string mode, string why)
    {
        var id = Make(mode);
        _runner.Tick(Due);
        var run = await Ended(id);
        Assert.Equal(ScheduleOutcome.Failed, run.Outcome);
        Assert.Contains(why, run.Text);
        await Until(() => _runner.Alerts.Count > 0, "알림이 없음");
        Assert.True(Assert.Single(_runner.Alerts).Failed);
        Assert.False(RoomOf(run).OffList);
    }

    [Fact]
    public async Task Away_RefusesCardsAtOnce_AndCountsThem()
    {
        var id = Make("away");
        _runner.Tick(Due);
        var run = await Ended(id);
        Assert.Equal((ScheduleOutcome.Quiet, 2), (run.Outcome, run.Blocked));
        var room = RoomOf(run);
        using var said = System.Text.Json.JsonDocument.Parse(File.ReadAllText(TranscriptOf(room.SessionId)));
        foreach (var kind in (string[])["bash", "ask"])
        {
            var answer = said.RootElement.GetProperty(kind);
            Assert.Equal("deny", answer.GetProperty("behavior").GetString());
            Assert.Equal(RoomCards.AwayText, answer.GetProperty("message").GetString());
        }
        var log = File.ReadAllText(Path.Combine(_dir, "data", "approvals.jsonl"));
        Assert.Equal(2, log.Split(RoomCards.AwayLabel).Length - 1);
    }

    [Fact]
    public async Task Speaking_TakesTheRoomOver_AndCardsComeBack()
    {
        var id = Make("flow");
        _runner.Tick(Due);
        var room = await Opened(id);
        Assert.Null(_runner.Notify(room.Id, "울리지 않을 글"));
        Assert.Null(_hub.Send(room.Id, "approve"));
        var now = _rooms.Get(room.Id)!;
        Assert.Equal((false, false), (now.OffList, now.Unattended));
        Assert.Contains("사용자가 이 방에서", _runner.Notify(room.Id, "글"));
        Assert.Equal(ScheduleOutcome.Taken, (await Ended(id)).Outcome);
        Assert.Empty(_runner.Alerts);

        EndFlow(room);
        await Until(() => _hub.ActivityOf(room.Id) == RoomActivity.Approval, "카드가 뜨지 않음");
        Assert.Equal(0, _hub.RefusedIn(room.Id));
        _hub.Stop(room.Id);
    }

    [Fact]
    public async Task Stopping_IsTheUsersOwnDoing()
    {
        var id = Make("sleep");
        _runner.Tick(Due);
        var room = await Opened(id);
        _hub.Stop(room.Id);
        Assert.Equal(ScheduleOutcome.Taken, (await Ended(id)).Outcome);
        Assert.Empty(_runner.Alerts);
    }

    [Fact]
    public async Task TooLong_IsStopped_AndTold()
    {
        (_hub, _runner) = Start(maxRun: TimeSpan.FromSeconds(1));
        var id = Make("bghang"); // 답은 끝났지만 백그라운드 작업이 끝나지 않는다
        _runner.Tick(Due);
        var run = await Ended(id);
        Assert.Equal(ScheduleOutcome.Failed, run.Outcome);
        Assert.Contains("넘어 멈춤", run.Text);
        await Until(() => !_hub.IsResting(run.RoomId!), "멈추지 않음");
    }

    [Fact]
    public async Task Background_IsWaitedFor()
    {
        var id = Make("bgmisc-then"); // 모르는 낱말 — 아래 bgagent와 견주는 보통 끝
        _runner.Tick(Due);
        Assert.Equal(ScheduleOutcome.Quiet, (await Ended(id)).Outcome);

        var agent = Make("bgagent", "서브"); // 답이 끝난 뒤 서브에이전트가 승인을 묻고, 거절되면 두 번째 답이 오류로 끝난다
        Assert.Null(_runner.RunNow(agent, Due));
        var run = await Ended(agent);
        Assert.Equal((ScheduleOutcome.Failed, 1), (run.Outcome, run.Blocked));
    }

    /// <summary>첫 답은 잘 끝났지만 백그라운드 작업이 끝난 뒤의 답을 받지 못했다 — 조용히 끝난 것으로 적으면 사용자는 통과로 읽는다.</summary>
    [Fact]
    public async Task Background_ProcessDies_IsTold()
    {
        var id = Make("bgdie");
        _runner.Tick(Due);
        var run = await Ended(id);
        Assert.Equal(ScheduleOutcome.Failed, run.Outcome);
        Assert.Contains("백그라운드 작업", run.Text);
        await Until(() => _runner.Alerts.Count > 0, "알림이 없음");
        Assert.False(RoomOf(run).OffList);
    }

    /// <summary>백그라운드 작업을 기다리는 중 끊긴 것: 방 설정이 바뀐 것은 알리고, 사용자가 멈춘 것은 알리지 않는다.</summary>
    [Theory]
    [InlineData("settings", ScheduleOutcome.Failed)]
    [InlineData("stop", ScheduleOutcome.Taken)]
    [InlineData("wrapup", ScheduleOutcome.Taken)]
    public async Task Background_Cut_DependsOnWho(string by, ScheduleOutcome expected)
    {
        var id = Make("bghang");
        _runner.Tick(Due);
        var room = await Opened(id);
        await Until(() => !_hub.IsBusy(room.Id) && _hub.HasRestingTasks(room.Id), "답 뒤에 쉬지 않음");
        if (by == "wrapup") _hub.WrapUp(room.Id);
        else if (by == "stop") _hub.Stop(room.Id);
        else _hub.EndRest(room.Id, by);
        Assert.Equal(expected, (await Ended(id)).Outcome);
    }

    /// <summary>방을 목록에 꺼내지 못했으면 끝으로 적지 않고 다시 한다 — 적어 버리면 못 끝낸 방이 숨은 채로 남는다.</summary>
    [Fact]
    public void End_WaitsUntilTheRoomIsListed()
    {
        var id = Make("say 1");
        var claimed = _store.Claim(id, Due).Run!;
        var room = _rooms.Create("ws", PermissionLevel.App, "opus", "밤 시험", shape: r => r with { Schedule = new ScheduleMark(id, claimed.Id) });
        using (new FileStream(Path.Combine(_dir, "data", "rooms.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _runner.Recover(Due);
            Assert.Equal(ScheduleOutcome.Running, Last(id).Outcome);
            Assert.Empty(_runner.Alerts);
        }
        _runner.Recover(Due);
        Assert.Equal((ScheduleOutcome.Failed, false), (Last(id).Outcome, _rooms.Get(room.Id)!.OffList));
        Assert.Single(_runner.Alerts);
    }

    /// <summary>건너뛴 기록에 밀려난 조용한 방도 바로 치운다.</summary>
    [Fact]
    public async Task Skipped_PushesOldQuietRoomOut()
    {
        var id = Make("say 1");
        _runner.Tick(Due);
        var quiet = RoomOf(await Ended(id));
        for (var i = 1; i < ScheduleStore.MaxRuns; i++)
        {
            Assert.Null(_store.Claim(id, Due, keepNext: true).Error);
            Assert.Null(_store.Update(Last(id).Id, r => r with { Outcome = ScheduleOutcome.Quiet }));
        }
        _limits.SaveClaude(new RateLimitEvent([new("seven_day", 93, Due.AddDays(2), "allowed_warning")], null, null), Due);
        _runner.Tick(Due.AddHours(6));
        Assert.Equal(ScheduleOutcome.Skipped, Last(id).Outcome);
        Assert.NotNull(_rooms.Get(quiet.Id)!.DeletedAt);
    }

    [Fact]
    public async Task Exit_MidRun_IsToldNextTime_AndNotRunAgain()
    {
        var id = Make("flow");
        _runner.Tick(Due);
        var room = await Opened(id);
        Assert.Null(_runner.Notify(room.Id, "시험 1개 실패"));
        _runner.Close();
        _hub.Dispose();
        await Task.Delay(500);
        Assert.Equal(ScheduleOutcome.Running, Last(id).Outcome);

        (_hub, _runner) = Start();
        _runner.Recover(Due.AddMinutes(5));
        var run = Last(id);
        Assert.Equal(ScheduleOutcome.Failed, run.Outcome);
        Assert.StartsWith("도는 중에 앱이 꺼짐", run.Text);
        Assert.Contains("시험 1개 실패", run.Text);
        Assert.Equal(room.Id, Assert.Single(_runner.Alerts).RoomId);
        Assert.False(_rooms.Get(room.Id)!.OffList);
        _runner.Tick(Due.AddMinutes(6));
        Assert.Single(_store.Get(id)!.Runs);
    }

    [Fact]
    public async Task OneAtATime_OthersWait_AndTheSameOneIsSkipped()
    {
        var (first, second) = (Make("flow", "하나"), Make("say 1", "둘"));
        _runner.Tick(Due);
        var room = await Opened(first);
        _runner.Tick(Due.AddMinutes(1));
        Assert.Empty(_store.Get(second)!.Runs);
        Assert.Contains("도는 중", _runner.RunNow(second, Due));
        Assert.Contains("도는 중", _runner.Delete(first, Due));

        _runner.Tick(Due.AddHours(6)); // 앞 번이 아직 돈다
        Assert.Equal(ScheduleOutcome.Skipped, Last(first).Outcome);
        Assert.Equal(Due.AddHours(12), _store.Get(first)!.NextAt);

        EndFlow(room);
        await Until(() => _store.Get(first)!.Running is null, "끝나지 않음");
        _runner.Tick(Due.AddHours(6).AddMinutes(1));
        Assert.Equal(ScheduleOutcome.Quiet, (await Ended(second)).Outcome); // 기다리던 것은 한 번만
        Assert.Single(_store.Get(second)!.Runs);
    }

    [Fact]
    public async Task Limit_AndDailyCount_SkipOnlyTheScheduledRuns()
    {
        _limits.SaveClaude(new RateLimitEvent([new("seven_day", 93, Due.AddDays(2), "allowed_warning")], null, null), Due);
        var id = Make("say 1");
        _runner.Tick(Due);
        Assert.Equal((ScheduleOutcome.Skipped, "7일 한도 93%"), (Last(id).Outcome, Last(id).Text));
        Assert.Empty(_runner.Alerts);
        Assert.Empty(_rooms.All());

        Assert.Null(_runner.RunNow(id, Due));
        Assert.Equal(ScheduleOutcome.Quiet, (await Ended(id)).Outcome);
        Assert.Equal(Due.AddHours(6), _store.Get(id)!.NextAt);
        await Until(() => _store.Get(id)!.Running is null, "끝나지 않음");

        for (var i = _store.StartedOn(Due); i < ScheduleRunner.MaxPerDay; i++)
        {
            Assert.Null(_store.Claim(id, Due, keepNext: true).Error);
            Assert.Null(_store.Update(Last(id).Id, r => r with { Outcome = ScheduleOutcome.Quiet }));
        }
        _limits.SaveClaude(new RateLimitEvent([new("seven_day", 10, Due.AddDays(2), "allowed")], null, null), Due.AddMinutes(1));
        _runner.Tick(Due.AddHours(6));
        Assert.Contains("24번", Last(id).Text);
        _runner.Tick(Due.AddHours(18)); // 다음 날은 다시
        Assert.NotEqual(ScheduleOutcome.Skipped, Last(id).Outcome);
        await Ended(id);
    }

    [Fact]
    public async Task HeldStarts_Wait_WithoutLosingTheTime()
    {
        var id = Make("say 1");
        using (_hub.TryHoldStarts(out _))
        {
            _runner.Tick(Due);
            Assert.Equal(RoomHub.StartsHeldError, _runner.RunNow(id, Due));
            Assert.Empty(_store.Get(id)!.Runs);
        }
        _runner.Tick(Due.AddMinutes(1));
        Assert.Equal(ScheduleOutcome.Quiet, (await Ended(id)).Outcome);
    }

    [Fact]
    public async Task PausedOrOff_RunsOnlyByHand()
    {
        var id = Make("say 1");
        Assert.Null(_store.Pause(true, Made));
        _runner.Tick(Due);
        Assert.Null(_store.Pause(false, Made));
        Assert.Null(_store.Switch(id, false, Made));
        _runner.Tick(Due);
        Assert.Empty(_store.Get(id)!.Runs);
        Assert.Null(_runner.RunNow(id, Due));
        Assert.Equal(ScheduleOutcome.Quiet, (await Ended(id)).Outcome);
    }

    [Fact]
    public async Task GoneFolderOrModel_IsTold_WithoutARoom()
    {
        var id = Make("say 1", workspace: "gone");
        _runner.Tick(Due);
        var run = await Ended(id);
        Assert.Equal((ScheduleOutcome.Failed, null, "허용 목록에 없는 작업 폴더예요."), (run.Outcome, run.RoomId, run.Text));
        await Until(() => _runner.Alerts.Count > 0, "알림이 없음");
        Assert.Null(Assert.Single(_runner.Alerts).RoomId);
        Assert.Empty(_rooms.All());
    }

    [Fact]
    public async Task QuietRooms_GoToTheTrash_WithTheirRecord()
    {
        var id = Make("say 1");
        _runner.Tick(Due);
        var quiet = RoomOf(await Ended(id));
        Assert.Null(_runner.RunNow(id, Due));
        var spoken = RoomOf(await Ended(id));
        Assert.Null(_hub.Send(spoken.Id, "say 1"));
        await Until(() => !_hub.IsBusy(spoken.Id), "답이 끝나지 않음");
        Assert.Null(_runner.Delete(id, Due));
        Assert.NotNull(_rooms.Get(quiet.Id)!.DeletedAt);
        Assert.Null(_rooms.Get(spoken.Id)!.DeletedAt);

        _rooms.Update(quiet.Id, r => r.Restored()); // 되살리면 목록에 나오고 다시 치우지 않는다
        _runner.Recover(Due);
        Assert.Equal((null, false), (_rooms.Get(quiet.Id)!.DeletedAt, _rooms.Get(quiet.Id)!.OffList));
    }

    [Fact]
    public void Prompt_IsShownAsTheAppsWords_AndCarriesTheRules()
    {
        var spec = new ScheduleSpec("밤 시험", "시험을 돌려 줘", "실패가 있을 때만", new ScheduleWhen(ScheduleKind.Daily, "02:00", null, null), "ws", PermissionLevel.App, "opus", null);
        var text = ScheduleRunner.Prompt(spec);
        Assert.Equal("예약 작업", RoomRelay.Speaker(text));
        Assert.StartsWith("[예약 작업] 밤 시험\n", text);
        Assert.Contains("알릴 기준: 실패가 있을 때만\n", text);
        Assert.Contains("시킨 일을 하지 못했으면", text);
        Assert.EndsWith("\n\n시험을 돌려 줘", text);
        Assert.Contains("알릴 기준: 사용자가 알아야", ScheduleRunner.Prompt(spec with { Notify = " " }));
    }

    [Theory]
    [InlineData("", "일", "이름")]
    [InlineData("한\n줄", "일", "줄바꿈")]
    [InlineData("이름", " ", "시킬 일")]
    [InlineData("이름", "일\n[첨부] F:\\a.txt", "앱이 붙이는 줄")]
    public void Check_RefusesBadWords(string name, string task, string why) =>
        Assert.Contains(why, ScheduleRunner.Check(new(name, task, null, new(ScheduleKind.Daily, "02:00", null, null), "ws", PermissionLevel.Read, "opus", null), _options));

    [Fact]
    public void Check_AllowsReadAndAppOnly()
    {
        ScheduleSpec Spec(PermissionLevel level) => new("이름", "일", null, new(ScheduleKind.Daily, "02:00", null, null), "ws", level, "opus", null);
        Assert.Null(ScheduleRunner.Check(Spec(PermissionLevel.Read), _options));
        Assert.Null(ScheduleRunner.Check(Spec(PermissionLevel.App), _options));
        Assert.Contains("읽기 · 앱", ScheduleRunner.Check(Spec(PermissionLevel.Command), _options));
        Assert.Contains("모델", ScheduleRunner.Check(Spec(PermissionLevel.Read) with { Model = "없는 모델" }, _options));
        Assert.Contains("추론 강도", ScheduleRunner.Check(Spec(PermissionLevel.Read) with { Effort = "x" }, _options));
    }
}
