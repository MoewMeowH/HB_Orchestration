using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HB.Chat.Tests;

/// <summary>폰 알림: 무엇을 언제 알리는지 · 어디로 보내는지 · 알림 쿠키로 무엇이 열리는지. 푸시 서버에는 보내지 않는다.</summary>
public sealed class RemotePushTests(RemoteApp remote) : IClassFixture<RemoteApp>, IDisposable
{
    private const string Google = "https://fcm.googleapis.com/fcm/send/";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-push-" + Guid.NewGuid().ToString("N"));
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly List<(string To, string? Ttl, string? Urgency)> _sent = [];
    private HttpStatusCode _reply = HttpStatusCode.Created;
    private TimeSpan _later;
    private TimeSpan? _pcIdle = TimeSpan.Zero;
    private readonly AppRebuild _rebuild = new(null);

    private ChatApp App => remote.App;
    private RoomHub Hub => App.Services.GetRequiredService<RoomHub>();
    private ScheduleRunner Schedules => App.Services.GetRequiredService<ScheduleRunner>();

    public void Dispose()
    {
        _http.Dispose();
        ChatApp.DeleteFolder(_dir);
    }

    private RemoteDevices Open()
    {
        Directory.CreateDirectory(_dir);
        return new(Path.Combine(_dir, "remote-devices.json"), () => DateTimeOffset.Now + _later);
    }

    /// <summary>이 시험만 쓰는 알림 (앱의 알림은 5초마다 스스로 돌아 차례를 정할 수 없다). 방 · 카드는 앱의 것.</summary>
    private RemotePush Push(RemoteDevices devices) => new(devices, App.Store, Hub, App.Services.GetRequiredService<RoomList>(), App.Services.GetRequiredService<ChatTranscripts>(), Schedules, _rebuild, NullLogger<RemotePush>.Instance)
    {
        Send = (ask, _) =>
        {
            Assert.Null(ask.Content); // 푸시 회사에는 내용이 가지 않는다
            Assert.Equal("news", ask.Headers.GetValues("Topic").Single());
            _sent.Add((ask.RequestUri!.ToString(), ask.Headers.GetValues("TTL").Single(), ask.Headers.GetValues("Urgency").Single()));
            return Task.FromResult(_reply);
        },
        PcIdle = () => _pcIdle,
    };

    /// <summary>새 기기로 들어와 알림을 켠 브라우저의 알림 쿠키.</summary>
    private static string TurnOn(RemoteDevices devices, byte key, string to = "one", bool ends = true)
    {
        Assert.Null(devices.SetPush(RemoteDevicesTests.Add(devices, key), Google + to, ends, null, out var cookie));
        return cookie!;
    }

    /// <summary>브라우저가 받아 가서 띄운 알림.</summary>
    private static IReadOnlyList<RemotePush.Notice> Take(RemotePush push, RemoteDevices devices, string cookie)
    {
        var mine = devices.ByPush(cookie)!;
        var given = push.Give(mine);
        push.Shown(mine);
        return given;
    }

    private async Task<(Room Room, WaitingCard Card)> CardAsync(string title, string prompt = "approve please")
    {
        var room = App.Store.Create("ws", PermissionLevel.Command, "opus", title);
        Hub.Send(room.Id, prompt);
        await Until(() => Hub.CardsOf(room.Id).Count == 1);
        return (room, Hub.CardsOf(room.Id)[0]);
    }

    private async Task<Room> EndedAsync(string? title, string prompt)
    {
        var room = App.Room(title);
        Hub.Send(room.Id, prompt);
        await Until(() => Hub.StateOf(room.Id) is { Now: RoomNow.Idle, LastEnd: not null });
        return room;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; !done(); await Task.Delay(50)) Assert.True(DateTime.UtcNow < until, "시간 안에 되지 않음");
    }

    [Fact]
    public async Task Card_SignalsOnce_WhenNobodyAnswersForAWhile()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var (room, _) = await CardAsync("카드 방");
        await push.LookAsync(default);
        Assert.Empty(_sent);

        _later = push.Wait;
        await push.LookAsync(default);
        await push.LookAsync(default);
        var sent = Assert.Single(_sent);
        Assert.Equal((Google + "one", "high"), (sent.To, sent.Urgency));
        Assert.InRange(int.Parse(sent.Ttl!), 3400, 3600); // 카드가 끝날 때까지

        var notice = Assert.Single(Take(push, devices, cookie));
        Assert.Equal(("승인 요청 · 카드 방", room.Id, "/Room/" + room.Id), (notice.Title, notice.Tag, notice.Url));
        Assert.Empty(Take(push, devices, cookie));
        Hub.Stop(room.Id);
    }

    /// <summary>PC를 1분 안 만졌으면 카드는 바로 알린다. 폰에서 그 방을 보고 있거나 안 만진 시간을 모르면 기다린다.</summary>
    [Theory]
    [InlineData(60, false, true)]
    [InlineData(60, true, false)]
    [InlineData(59, false, false)]
    [InlineData(null, false, false)]
    public async Task Card_SignalsAtOnce_WhenPcIsLeftAlone(int? idle, bool watched, bool atOnce)
    {
        _pcIdle = idle is { } s ? TimeSpan.FromSeconds(s) : null;
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var (room, _) = await CardAsync("급한 카드");
        push.Watch("0123456789ab"); // 다른 방을 보는 것은 상관없다
        if (watched) push.Watch(room.Id);
        await push.LookAsync(default);
        Assert.Equal(atOnce ? 1 : 0, _sent.Count);
        if (watched)
        {
            push.Watch(room.Id); // 화면 둘에서 보다가 하나만 가림
            push.Unwatch(room.Id);
            await push.LookAsync(default);
            Assert.Empty(_sent);
            push.Unwatch(room.Id);
            await push.LookAsync(default);
        }
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Single(_sent); // 늦게라도 한 번만
        Assert.Equal("승인 요청 · 급한 카드", Assert.Single(Take(push, devices, cookie)).Title);
        Hub.Stop(room.Id);
    }

    /// <summary>작업방의 카드는 프로젝트의 총괄 화면에도 뜬다 — 폰에서 총괄 방을 보고 있으면 바로 울리지 않는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardOfSubRoom_Waits_WhileLeadIsWatched(bool project)
    {
        _pcIdle = RemotePush.Away;
        var devices = Open();
        var push = Push(devices);
        TurnOn(devices, 1);
        var lead = App.Store.Create("ws", PermissionLevel.App, "opus", "총괄", shape: r => r with { Project = project });
        var (room, _) = await CardAsync("작업방 카드");
        App.Store.Update(room.Id, r => r with { IsSub = true, Lead = lead.Id });
        push.Watch(lead.Id);
        await push.LookAsync(default);
        Assert.Equal(project ? 0 : 1, _sent.Count);
        Hub.Stop(room.Id);
    }

    /// <summary>답 끝 · 실패 · 예약 작업은 PC를 안 만지고 있어도 기다린다 — 알림이 잦아지지 않게.</summary>
    [Fact]
    public async Task EndsAndSchedules_StillWait_WhenPcIsLeftAlone()
    {
        _pcIdle = TimeSpan.FromHours(1);
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var ended = await EndedAsync("끝난 방", "say 1");
        var failed = await EndedAsync("실패한 방", "fail");
        var run = await RanAsync("막히는 예약", "fail");
        await push.LookAsync(default);
        Assert.Empty(_sent);
        _later = push.Wait * 2;
        await push.LookAsync(default);
        Assert.Equal(["답 끝 · 끝난 방", "실패 · 실패한 방", "예약 못 끝냄 · 막히는 예약"], Take(push, devices, cookie).Select(n => n.Title).Order());
        foreach (var id in new[] { ended.Id, failed.Id, run.RoomId! }) App.Store.Update(id, r => r with { ReadUpTo = 1000 });
    }

    [Fact]
    public void PcIdle_IsReadFromWindows() => Assert.InRange(RemotePush.IdleTime() ?? TimeSpan.MinValue, TimeSpan.Zero, TimeSpan.FromDays(24));

    /// <summary>폰이 방 화면을 띄운 동안만 보고 있는 것으로 센다. PC 화면은 세지 않는다.</summary>
    [Fact]
    public async Task OpenRoomOnPhone_IsWatched_UntilItLeaves()
    {
        var push = App.Services.GetRequiredService<RemotePush>();
        var room = App.Room("보는 방");
        using var pc = await _http.GetAsync(App.NewUrl("/events/" + room.Id), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, pc.StatusCode);
        Assert.False(push.IsWatched(room));
        using (var ask = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{remote.Port}/events/{room.Id}"))
        {
            ask.Headers.Host = RemoteApp.Host;
            ask.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
            ask.Headers.Add("Cookie", remote.Cookie);
            using var phone = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.OK, phone.StatusCode);
            Assert.True(push.IsWatched(room));
        }
        await Until(() => !push.IsWatched(room));
    }

    [Fact]
    public async Task Card_AnsweredInTime_IsSilent_AndAnsweredLaterHasNoTitle()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var (first, card) = await CardAsync("금방 답함");
        Assert.Null(Hub.Decide(first.Id, card.Id, ApprovalChoice.Allow, null));
        await Until(() => Hub.StateOf(first.Id).Now == RoomNow.Idle);
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);

        var (second, late) = await CardAsync("질문 방", "ask");
        _later = push.Wait * 2;
        await push.LookAsync(default);
        Assert.Single(_sent);
        Assert.True(late.Question);
        Hub.Stop(second.Id); // 신호가 가는 사이 PC에서 끝냄
        await Until(() => Hub.CardsOf(second.Id).Count == 0);
        Assert.Empty(Take(push, devices, cookie));
    }

    [Theory]
    [InlineData("say 1", "답 끝 · ")]
    [InlineData("fail", "실패 · ")]
    public async Task AnswerEnd_Signals_WhenUnread(string prompt, string kind)
    {
        var devices = Open();
        var push = Push(devices);
        var all = TurnOn(devices, 1, "all");
        var cards = TurnOn(devices, 2, "cards", ends: false);
        var room = await EndedAsync("끝난 방", prompt);
        await push.LookAsync(default);
        Assert.Empty(_sent);
        _later = push.Wait;
        await push.LookAsync(default);
        await push.LookAsync(default);
        var sent = Assert.Single(_sent);
        Assert.Equal((Google + "all", "normal"), (sent.To, sent.Urgency));
        Assert.Equal(kind + "끝난 방", Assert.Single(Take(push, devices, all)).Title);
        Assert.Empty(Take(push, devices, cards));
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    [Fact]
    public async Task AnswerEnd_ReadOrStopped_IsSilent()
    {
        var devices = Open();
        var push = Push(devices);
        TurnOn(devices, 1);
        var read = await EndedAsync("읽은 방", "say 1");
        App.Store.Update(read.Id, r => r with { ReadUpTo = 1000 });
        var (stopped, _) = await CardAsync("멈춘 방");
        Hub.Stop(stopped.Id);
        await Until(() => Hub.StateOf(stopped.Id).Now == RoomNow.Idle);
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);
    }

    /// <summary>하위 방의 답은 총괄 방에 보고로 가므로 알리지 않는다. 사람이 봐야 하는 실패와 카드는 알린다.</summary>
    [Fact]
    public async Task SubRoom_SignalsFailuresAndCards_NotEnds()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var lead = App.Room("총괄");
        var ended = await EndedAsync("하위 답", "say 1");
        var failed = await EndedAsync("하위 실패", "fail");
        var (asking, _) = await CardAsync("하위 카드");
        foreach (var room in new[] { ended, failed, asking }) App.Store.Update(room.Id, r => r with { IsSub = true, Lead = lead.Id });
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Equal(["승인 요청 · 하위 카드", "실패 · 하위 실패"], Take(push, devices, cookie).Select(n => n.Title).Order());
        Hub.Stop(asking.Id);
        foreach (var room in new[] { ended, failed }) App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    /// <summary>백그라운드 작업을 기다리느라 끝난 답은 작업이 끝나면 이어지므로 알리지 않는다. 이어지지 않으면 그때부터 세어 알린다.</summary>
    [Fact]
    public async Task EndWaitingForTasks_IsSilent_UntilTheyAreGone()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var room = await EndedAsync("기다리는 방", "say 1");
        Hub.Send(room.Id, "bghang");
        await Until(() => Hub.RestingTasks(room.Id) == 1);
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);

        Hub.Stop(room.Id);
        await Until(() => !Hub.HasRestingTasks(room.Id));
        await push.LookAsync(default);
        Assert.Empty(_sent); // 작업이 막 끝났다 — 이어지는 답이 곧 시작한다
        _later = push.Wait * 2;
        await push.LookAsync(default);
        Assert.Single(_sent);
        Assert.Equal("답 끝 · 기다리는 방", Assert.Single(Take(push, devices, cookie)).Title);
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    /// <summary>예약을 만들어 지금 한 번 돌린 기록. notify가 있으면 도는 중에 지휘자가 그 글로 알린 것으로 한다.</summary>
    private async Task<ScheduleRun> RanAsync(string name, string task, string? notify = null, string? workspace = null)
    {
        var store = App.Services.GetRequiredService<ScheduleStore>();
        Directory.CreateDirectory(Path.GetDirectoryName(App.TranscriptPath("x"))!); // 가짜 claude가 기록을 쓸 폴더
        Assert.Null(store.Save(null, new ScheduleSpec(name, "run: " + task, null, new ScheduleWhen(ScheduleKind.Hours, null, null, 12), workspace ?? "ws", PermissionLevel.Read, "opus", null), DateTimeOffset.Now));
        var id = store.All()[^1].Id;
        Assert.Null(Schedules.RunNow(id, DateTimeOffset.Now));
        if (notify is not null)
        {
            await Until(() => store.Get(id)!.Runs[0].RoomId is { } opened && Hub.IsBusy(opened));
            var room = App.Store.Get(store.Get(id)!.Runs[0].RoomId!)!;
            Assert.Null(Schedules.Notify(room.Id, notify));
            File.WriteAllText(App.TranscriptPath(room.SessionId) + ".flow", "\"ok\"\nend\n");
        }
        await Until(() => store.Get(id)!.Runs[0].Outcome != ScheduleOutcome.Running);
        return store.Get(id)!.Runs[0];
    }

    /// <summary>폰에서 누른 다시 빌드의 결과는 기다리지 않고 급한 신호로 한 번. 폰 화면에서 먼저 봤으면 띄우지 않는다.</summary>
    [Fact]
    public async Task Rebuild_SignalsAtOnce_Once_UnlessSeen()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1, ends: false);
        _rebuild.Finish(new(false, "빌드하지 못해 전에 빌드한 앱으로 켰어요", "a.cs(1,2): error"));
        await push.LookAsync(default);
        await push.LookAsync(default);
        Assert.Equal("high", Assert.Single(_sent).Urgency);
        Assert.Equal(new RemotePush.Notice("빌드하지 못해 전에 빌드한 앱으로 켰어요", "rebuild", "/"), Assert.Single(Take(push, devices, cookie))); // 까닭은 싣지 않는다
        Assert.Empty(Take(push, devices, cookie));

        _rebuild.Finish(new(true, "다시 빌드하고 켰어요", null));
        await push.LookAsync(default);
        Assert.Equal(2, _sent.Count);
        _rebuild.Seen();
        Assert.Empty(Take(push, devices, cookie));
    }

    /// <summary>예약 작업은 답 끝을 받지 않기로 한 폰에도 한 번 알린다. 알릴 것 없이 끝난 것은 조용하다.</summary>
    [Fact]
    public async Task Schedule_SignalsOnce_EvenWithoutEnds_QuietIsSilent()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1, ends: false);
        Assert.Equal(ScheduleOutcome.Quiet, (await RanAsync("조용한 예약", "say 1")).Outcome);
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);

        var told = await RanAsync("밤 시험", "flow", "시험 2개 실패");
        _later = TimeSpan.Zero;
        await push.LookAsync(default);
        Assert.Empty(_sent); // PC에서 볼 틈을 준다
        _later = push.Wait * 2;
        await push.LookAsync(default);
        await push.LookAsync(default);
        Assert.Equal("normal", Assert.Single(_sent).Urgency);
        Assert.Equal(new RemotePush.Notice("예약 알림 · 밤 시험", told.RoomId!, "/Room/" + told.RoomId), Assert.Single(Take(push, devices, cookie))); // 알린 글은 싣지 않는다
        Assert.Empty(Take(push, devices, cookie));
    }

    /// <summary>답 끝도 받는 폰에 같은 방을 두 번 알리지 않는다. PC에서 읽었거나 이어받았으면 띄우지 않는다.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Schedule_Failed_ShowsOnce_UnlessSeenOnPc(bool read, bool taken)
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var run = await RanAsync("막히는 예약", "fail");
        Assert.Equal(ScheduleOutcome.Failed, run.Outcome);
        _later = push.Wait * 2;
        await push.LookAsync(default);
        Assert.Single(_sent);
        if (read) App.Store.Update(run.RoomId!, r => r with { ReadUpTo = 1000 });
        if (taken) App.Store.Update(run.RoomId!, r => r with { Schedule = r.Schedule! with { Taken = true } });
        Assert.Equal(read || taken ? [] : ["예약 못 끝냄 · 막히는 예약"], Take(push, devices, cookie).Select(n => n.Title));
        App.Store.Update(run.RoomId!, r => r with { ReadUpTo = 1000 });
    }

    /// <summary>방을 만들기 전에 막힌 예약은 예약 화면을 연다.</summary>
    [Fact]
    public async Task Schedule_WithoutRoom_OpensSchedulePage()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1, ends: false);
        var run = await RanAsync("없는 폴더 예약", "say 1", workspace: "없는 폴더");
        Assert.Null(run.RoomId);
        _later = push.Wait * 2;
        await push.LookAsync(default);
        Assert.Equal(new RemotePush.Notice("예약 못 끝냄 · 없는 폴더 예약", "schedule-" + run.Id, "/?schedule=1"), Assert.Single(Take(push, devices, cookie)));
    }

    /// <summary>폰이 받아 가다 끊겼으면 다음에 다시 준다. 그 사이 새로 온 것은 띄웠다고 해도 남는다.</summary>
    [Fact]
    public async Task Notice_IsKept_UntilShown()
    {
        var devices = Open();
        var push = Push(devices);
        var mine = devices.ByPush(TurnOn(devices, 1))!;
        var (first, _) = await CardAsync("먼저");
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Equal("승인 요청 · 먼저", Assert.Single(push.Give(mine)).Title);
        Assert.Equal("승인 요청 · 먼저", Assert.Single(push.Give(mine)).Title);
        var (second, _) = await CardAsync("나중");
        _later += push.Wait;
        await push.LookAsync(default);
        push.Shown(mine);
        Assert.Equal("승인 요청 · 나중", Assert.Single(push.Give(mine)).Title);
        push.Shown(mine);
        Assert.Empty(push.Give(mine));
        Hub.Stop(first.Id);
        Hub.Stop(second.Id);
    }

    /// <summary>실행이 시작도 못 하면 말이 기록에 남지 않는다 — 앞 답을 다 읽은 방이면 안 읽은 줄이 하나도 없다. 화면에서 본 실패는 알리지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_BeforeAnythingIsWritten_Signals_UnlessSeen(bool seen)
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var room = await EndedAsync("막힌 방", "say 1");
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000, Workspace = "없는 폴더" });
        var before = Hub.StateOf(room.Id).LastEnd;
        Hub.Send(room.Id, "say 2");
        await Until(() => Hub.StateOf(room.Id) is { Now: RoomNow.Idle } now && now.LastEnd != before);
        if (seen) Hub.MarkSeen(room.Id);
        _later = push.Wait;
        await push.LookAsync(default);
        if (seen)
        {
            Assert.Empty(_sent);
            return;
        }
        Assert.Single(_sent);
        Assert.Equal("실패 · 막힌 방", Assert.Single(Take(push, devices, cookie)).Title);
    }

    /// <summary>밀려 있던 답 끝도 받지 않는다.</summary>
    [Fact]
    public async Task ChoosingCardsOnly_DropsWaitingEnds()
    {
        var devices = Open();
        var push = Push(devices);
        var login = RemoteDevicesTests.Add(devices, 1);
        Assert.Null(devices.SetPush(login, Google + "one", true, null, out var cookie));
        var room = await EndedAsync("밀린 답", "say 1");
        _reply = HttpStatusCode.ServiceUnavailable;
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Single(_sent);
        Assert.Null(devices.SetPush(login, Google + "one", false, cookie, out _));
        _later += TimeSpan.FromSeconds(31);
        await push.LookAsync(default);
        Assert.Single(_sent);
        Assert.Empty(Take(push, devices, cookie!));
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    /// <summary>이름이 없으면 목록은 첫 말을 제목으로 보인다 — 알림은 로그인이 끝난 뒤에도 뜨므로 대화 글을 싣지 않는다.</summary>
    [Fact]
    public async Task UnnamedRoom_HidesItsFirstWords()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var room = await EndedAsync(null, "say 1");
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Equal("say 1", App.Services.GetRequiredService<RoomList>().Summarize(App.Store.Get(room.Id)!).Title);
        Assert.Equal("답 끝 · 이름 없는 방", Assert.Single(push.Give(devices.ByPush(cookie)!)).Title);
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    /// <summary>빠른 질문은 폰에서 열리지 않는다 — 방으로 만들면 그때부터 알린다.</summary>
    [Fact]
    public async Task QuickAsk_IsSilent_UntilKeptAsRoom()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var (asking, _) = await CardAsync("빠른 카드");
        var ended = await EndedAsync("빠른 답", "say 1");
        foreach (var room in new[] { asking, ended }) App.Store.Update(room.Id, r => r with { Quick = true });
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);

        App.Store.Update(asking.Id, r => r with { Quick = false });
        await push.LookAsync(default);
        Assert.Single(_sent);
        Assert.Equal("승인 요청 · 빠른 카드", Assert.Single(Take(push, devices, cookie)).Title);
        Hub.Stop(asking.Id);
    }

    [Fact]
    public async Task OldEnd_IsNotShownLater()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var room = await EndedAsync("어제 답", "say 1");
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Single(_sent);
        _later += TimeSpan.FromDays(1);
        Assert.Empty(Take(push, devices, cookie));
        App.Store.Update(room.Id, r => r with { ReadUpTo = 1000 });
    }

    [Fact]
    public async Task SlowBrowser_DoesNotDelayOthers()
    {
        var devices = Open();
        var push = Push(devices);
        TurnOn(devices, 1, "slow");
        TurnOn(devices, 2, "fast");
        var (room, _) = await CardAsync("느린 폰");
        var slow = new TaskCompletionSource<HttpStatusCode>();
        var fast = new TaskCompletionSource();
        push.Send = (ask, _) =>
        {
            if (ask.RequestUri!.ToString().EndsWith("slow")) return slow.Task;
            fast.SetResult();
            return Task.FromResult(HttpStatusCode.Created);
        };
        _later = push.Wait;
        var look = push.LookAsync(default);
        await fast.Task.WaitAsync(ChatPage.TurnWait);
        slow.SetResult(HttpStatusCode.Created);
        await look;
        Hub.Stop(room.Id);
    }

    /// <summary>파일을 손으로 고쳐 기기만 지웠거나 주소가 깨졌으면 그 알림은 되살리지 않는다.</summary>
    [Theory]
    [InlineData("\"devices\"", "\"id\": \"", "\"id\": \"0")]
    [InlineData("\"pushes\"", "https://fcm", "http://fcm")]
    public void Saved_WithoutDeviceOrServer_IsDropped(string from, string old, string edited)
    {
        var devices = Open();
        var cookie = TurnOn(devices, 1);
        Assert.NotNull(Open().ByPush(cookie));
        var path = Path.Combine(_dir, "remote-devices.json");
        var text = File.ReadAllText(path);
        var at = text.IndexOf(old, text.IndexOf(from, StringComparison.Ordinal), StringComparison.Ordinal);
        File.WriteAllText(path, text[..at] + edited + text[(at + old.Length)..]);
        var again = Open();
        Assert.Null(again.LoadError);
        Assert.Null(again.ByPush(cookie));
        Assert.Empty(again.Pushes());
    }

    [Fact]
    public async Task ThingsBeforeTurningOn_AreSilent()
    {
        var devices = Open();
        var push = Push(devices);
        var (room, _) = await CardAsync("켜기 전");
        TurnOn(devices, 1);
        _later = push.Wait;
        await push.LookAsync(default);
        Assert.Empty(_sent);
        Hub.Stop(room.Id);
    }

    [Fact]
    public async Task Failure_RetriesAFewTimes_AndGoneTurnsOff()
    {
        var devices = Open();
        var push = Push(devices);
        var cookie = TurnOn(devices, 1);
        var (room, _) = await CardAsync("못 보냄");
        _reply = HttpStatusCode.ServiceUnavailable;
        _later = push.Wait;
        await push.LookAsync(default);
        await push.LookAsync(default); // 바로 다시 하지는 않는다
        Assert.Single(_sent);
        for (var i = 0; i < 5; i++)
        {
            _later += TimeSpan.FromSeconds(31);
            await push.LookAsync(default);
        }
        Assert.Equal(RemotePush.MaxTries, _sent.Count);
        Assert.NotNull(devices.ByPush(cookie));

        _reply = HttpStatusCode.Gone;
        var (other, _) = await CardAsync("끝난 신청");
        _later += push.Wait;
        await push.LookAsync(default);
        Assert.Null(devices.ByPush(cookie));
        Assert.Null(Open().ByPush(cookie));
        Hub.Stop(room.Id);
        Hub.Stop(other.Id);
    }

    /// <summary>구글 계정에 저장된 열쇠는 폰과 다른 PC가 같이 쓴다 — 그래도 알림은 브라우저마다 따로다.</summary>
    [Fact]
    public void Browsers_TurnOnSeparately_AndCutDeviceTurnsAllOff()
    {
        var devices = Open();
        var phone = RemoteDevicesTests.Add(devices, 1);
        Assert.Null(devices.LogIn(RemoteDevicesTests.Key(1), out var pc));
        Assert.Null(devices.SetPush(phone, Google + "phone", true, null, out var a));
        Assert.Null(devices.SetPush(pc, Google + "pc", true, null, out var b));
        Assert.Equal((true, true), (devices.ByPush(a)!.Ends, devices.ByPush(b)!.Ends));

        Assert.Null(devices.SetPush(phone, Google + "phone", false, a, out var same)); // 받을 것만 바꿈
        Assert.Null(same);
        Assert.False(devices.ByPush(a)!.Ends);
        Assert.Null(devices.SetPush(phone, Google + "phone2", true, a, out var moved)); // 같은 브라우저가 새로 신청함
        Assert.Null(devices.ByPush(a));
        Assert.Equal([Google + "pc", Google + "phone2"], devices.Pushes().Select(p => p.Address).Order());

        var again = Open();
        Assert.Equal(Google + "phone2", again.ByPush(moved)!.Address);
        Assert.Null(again.PushKey(out var key));
        Assert.Null(Open().PushKey(out var kept));
        Assert.Equal(key, kept);
        Assert.Null(again.Remove(again.All().Single().Id));
        Assert.Empty(again.Pushes());
        Assert.Empty(Open().Pushes());
        Assert.Equal(RemoteGate.NeedsLogin, again.SetPush(phone, Google + "phone", true, null, out _));
    }

    /// <summary>PC의 기기 목록에서 끄기 — 열쇠를 같이 쓰는 다른 브라우저의 알림과 로그인은 그대로다.</summary>
    [Fact]
    public void Browser_IsNamed_AndTurnedOffAlone()
    {
        var devices = Open();
        var phone = RemoteDevicesTests.Add(devices, 1);
        Assert.Null(devices.LogIn(RemoteDevicesTests.Key(1), out var pc));
        Assert.Null(devices.SetPush(phone, Google + "phone", true, null, out var a, " SM-F966N\n"));
        Assert.Null(devices.SetPush(pc, Google + "pc", true, null, out var b, "Windows"));
        Assert.Null(devices.SetPush(pc, Google + "pc", false, b, out _, "Windows")); // 받을 것만 바꿈
        Assert.Equal(["SM-F966N", "Windows"], Open().Pushes().Select(p => p.Name));

        var off = devices.ByPush(b)!.Hash;
        Assert.Null(devices.EndPush(off));
        Assert.Contains("이미 꺼졌거나", devices.EndPush(off)); // 목록을 연 뒤 그 브라우저가 새로 켰으면 껐다고 하지 않는다
        Assert.Equal((null, "SM-F966N"), (devices.ByPush(b)?.Name, devices.ByPush(a)?.Name));
        Assert.NotNull(devices.Find(pc));
        Assert.Equal("SM-F966N", Assert.Single(Open().Pushes()).Name);
    }

    /// <summary>이름을 적기 전의 파일 — 읽지 못하면 아무 기기도 들어오지 못한다.</summary>
    [Fact]
    public void Saved_WithoutName_StillOpens()
    {
        var cookie = TurnOn(Open(), 1);
        var file = Path.Combine(_dir, "remote-devices.json");
        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.True(saved["pushes"]![0]!.AsObject().Remove("name"));
        File.WriteAllText(file, saved.ToJsonString());
        var again = Open();
        Assert.Null(again.LoadError);
        Assert.NotNull(again.ByPush(cookie));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://wns2-pn1p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]
    [InlineData("https://me@fcm.googleapis.com/abc", false)]
    [InlineData("https://fcm.googleapis.com.example.com/abc", false)]
    [InlineData("https://evilnotify.windows.com/abc", false)]
    [InlineData("https://127.0.0.1/abc", false)]
    [InlineData("/fcm/send/abc", false)]
    [InlineData(null, false)]
    public void OnlyBrowserPushServers(string? address, bool ok) => Assert.Equal(ok, RemotePush.IsPushServer(address));

    [Fact]
    public void Signature_NamesTheServer_AndEndsWithinADay()
    {
        using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var parts = RemotePush.Authorization(made.ExportPkcs8PrivateKey(), new(Google + "abc"), now).Split(["vapid t=", ", k="], StringSplitOptions.RemoveEmptyEntries);
        var jwt = parts[0].Split('.');
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(jwt[1]))!;
        Assert.Equal("https://fcm.googleapis.com", (string)claims["aud"]!);
        Assert.InRange((long)claims["exp"]!, now.ToUnixTimeSeconds() + 60, now.AddHours(24).ToUnixTimeSeconds());
        var point = Base64Url.DecodeFromChars(parts[1]);
        using var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
        Assert.True(ec.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), Base64Url.DecodeFromChars(jwt[2]), HashAlgorithmName.SHA256));
    }

    /// <summary>폰 입구로 온 요청. cookie = 로그인 · 알림 쿠키.</summary>
    private async Task<(HttpStatusCode Code, string Text, string? Cookie)> Phone(string path, string cookie, object? body = null, bool post = true)
    {
        using var ask = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, $"http://127.0.0.1:{remote.Port}{path}");
        ask.Headers.Host = RemoteApp.Host;
        ask.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        if (cookie != "") ask.Headers.Add("Cookie", cookie);
        if (post) ask.Headers.Add("Origin", "https://" + RemoteApp.Host);
        if (body is not null) ask.Content = JsonContent.Create(body);
        using var res = await _http.SendAsync(ask);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(), res.Headers.TryGetValues("Set-Cookie", out var set) ? set.Single().Split(';')[0] : null);
    }

    [Fact]
    public async Task Phone_TurnsOnAndOff_AndNoticeCookieOpensTitlesOnly()
    {
        var push = App.Services.GetRequiredService<RemotePush>();
        var signals = 0;
        push.Send = (_, _) => { Interlocked.Increment(ref signals); return Task.FromResult(HttpStatusCode.Created); };

        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/push", "", post: false)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/push/on", "", new { address = Google + "x", ends = true })).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/remote/notices", remote.Cookie)).Code);
        Assert.Equal(HttpStatusCode.BadRequest, (await Phone("/push/on", remote.Cookie, new { address = "https://example.com/x", ends = true })).Code);
        Assert.Empty(remote.Devices.Pushes());

        var before = JsonNode.Parse((await Phone("/push", remote.Cookie, post: false)).Text)!;
        Assert.Equal((65, false), (Base64Url.DecodeFromChars((string)before["key"]!).Length, (bool)before["on"]!));
        var (on, why, cookie) = await Phone("/push/on", remote.Cookie, new { address = Google + "x", ends = false });
        Assert.True(on == HttpStatusCode.NoContent, why);
        Assert.StartsWith(RemotePush.Cookie + "=", cookie);
        var both = $"{remote.Cookie}; {cookie}";
        var after = JsonNode.Parse((await Phone("/push", both, post: false)).Text)!;
        Assert.Equal((true, false), ((bool)after["on"]!, (bool)after["ends"]!));
        Assert.False((bool)JsonNode.Parse((await Phone("/push", remote.Cookie, post: false)).Text)!["on"]!); // 같은 열쇠로 들어온 다른 브라우저

        Assert.Equal(HttpStatusCode.NoContent, (await Phone("/push/check", both)).Code);
        Assert.Equal(1, signals);
        var notice = Assert.Single(JsonNode.Parse((await Phone("/remote/notices", cookie!)).Text)!.AsArray())!; // 로그인이 끝난 뒤에도
        Assert.Equal(("알림을 켰어요", "/", "pc"), ((string)notice["title"]!, (string)notice["url"]!, (string)notice["pc"]!));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/remote/notices/shown", remote.Cookie)).Code);
        Assert.Equal(HttpStatusCode.NoContent, (await Phone("/remote/notices/shown", cookie!)).Code);
        Assert.Empty(JsonNode.Parse((await Phone("/remote/notices", cookie!)).Text)!.AsArray());
        foreach (var path in new[] { "/push", "/api/rooms", "/?handler=SideJson" }) Assert.Equal(HttpStatusCode.Unauthorized, (await Phone(path, cookie!, post: false)).Code);

        Assert.Equal(HttpStatusCode.NoContent, (await Phone("/push/off", both)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/remote/notices", cookie!)).Code);
        var (change, off, _) = await Phone("/push/on", both, new { address = Google + "x", ends = true, change = true });
        Assert.True(change == HttpStatusCode.BadRequest && off.Contains("알림이 꺼져 있어요"), off); // 받을 것만 바꾸는 요청은 꺼진 알림을 켜지 않는다
        Assert.Empty(remote.Devices.Pushes());
    }

    /// <summary>브라우저는 앱 정보를 쿠키 없이 받고, 알림 띄우는 코드는 로그인이 끝난 뒤에도 새로 받는다.</summary>
    [Theory]
    [InlineData("/sw.js", "text/javascript")]
    [InlineData("/manifest.webmanifest", "application/manifest+json")]
    [InlineData("/app-192.png", "image/png")]
    [InlineData("/app-512.png", "image/png")]
    public async Task AppFiles_OpenBeforeLogin(string path, string type)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{remote.Port}{path}");
        ask.Headers.Host = RemoteApp.Host;
        ask.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        using var res = await _http.SendAsync(ask);
        Assert.Equal((HttpStatusCode.OK, type), (res.StatusCode, res.Content.Headers.ContentType?.MediaType));
    }

    [Fact]
    public async Task Check_Refused_TurnsOff()
    {
        App.Services.GetRequiredService<RemotePush>().Send = (_, _) => Task.FromResult(HttpStatusCode.Forbidden);
        var cookie = (await Phone("/push/on", remote.Cookie, new { address = Google + "y", ends = true })).Cookie;
        var (code, why, _) = await Phone("/push/check", $"{remote.Cookie}; {cookie}");
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Contains("403", why);
        Assert.Empty(remote.Devices.Pushes());
    }

    [Fact]
    public async Task PcAddress_HasNoNotices()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(App.NewUrl("/push"))).StatusCode);
        foreach (var path in new[] { "/remote/notices", "/remote/notices/shown", "/push/on", "/push/check", "/push/off" })
        {
            using var ask = new HttpRequestMessage(HttpMethod.Post, App.NewUrl(path)) { Content = JsonContent.Create(new { address = Google + "x", ends = true }) };
            ask.Headers.Add("Origin", App.NewUrl("/").GetLeftPart(UriPartial.Authority));
            Assert.Equal(HttpStatusCode.NotFound, (await _http.SendAsync(ask)).StatusCode);
        }
    }
}
