using System.Net;
using System.Text.Json.Nodes;
using HB.Chat;
using HB.Chat.Pages;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>예약 작업 화면이 쓰는 주소와, 도는 중이거나 조용히 끝난 방이 보이지 않아야 하는 곳. 진짜 claude 대신 TestData/fake-claude.ps1.</summary>
public sealed class SchedulePageTests : IDisposable
{
    private readonly ChatApp app = new();
    private readonly AppClient http;
    public SchedulePageTests() => http = new(app);
    public void Dispose() { http.Dispose(); app.Dispose(); }

    private Task<SchedulesJson> PageAsync() => http.GetAsync<SchedulesJson>("/?handler=SchedulesJson");
    private Task<(HttpStatusCode Code, string Text)> PostAsync(string handler, params (string, string)[] form) => http.PostAsync("/?handler=" + handler, form);

    /// <summary>화면이 보내는 양식 — 다른 칸은 change로 바꾼다.</summary>
    private static (string, string)[] Form(params (string Key, string Value)[] change) =>
        [.. new (string Key, string Value)[] { ("name", "밤 시험"), ("task", "run: say 1"), ("kind", "Daily"), ("time", "02:00"), ("workspace", "ws"), ("level", "Read"), ("model", "opus"), ("effort", "") }
            .Where(f => change.All(c => c.Key != f.Key)), .. change];

    private async Task<ScheduleJson> MadeAsync(params (string, string)[] change)
    {
        var (code, text) = await PostAsync("ScheduleSave", Form(change));
        Assert.True(code == HttpStatusCode.OK, text);
        return (await PageAsync()).Items[^1];
    }

    /// <summary>지금 한 번 돌리고 끝난 기록.</summary>
    private async Task<ScheduleRunJson> RanAsync(string id)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("ScheduleRun", ("id", id))).Code);
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; ; await Task.Delay(100))
        {
            var run = (await PageAsync()).Items.Single(s => s.Id == id).Runs[0];
            if (run.Outcome != "Running") return run;
            Assert.True(DateTime.UtcNow < until, "예약 작업이 끝나지 않음");
        }
    }

    [Fact]
    public async Task Make_Edit_Switch_Pause_Delete()
    {
        var made = await MadeAsync(("kind", "Weekly"), ("days", "1"), ("days", "5"), ("notify", " 실패만 "));
        Assert.Equal(("밤 시험", "Weekly", "02:00", "실패만", "Read", true), (made.Name, made.Kind, made.Time, made.Notify, made.Level, made.On));
        Assert.Equal([1, 5], made.Days);
        Assert.Null(made.Problem);
        Assert.True(made.NextAt > DateTimeOffset.Now);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("ScheduleSave", Form(("id", made.Id), ("name", "새 이름"), ("kind", "Hours"), ("hours", "6"), ("level", "App")))).Code);
        var edited = Assert.Single((await PageAsync()).Items);
        Assert.Equal((made.Id, "새 이름", "Hours", 6, "App", null), (edited.Id, edited.Name, edited.Kind, edited.Hours, edited.Level, edited.Notify));

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("ScheduleSwitch", ("id", made.Id), ("on", "false"))).Code);
        Assert.False((await PageAsync()).Items[0].On);
        foreach (var on in new[] { true, false })
        {
            Assert.Equal(HttpStatusCode.OK, (await PostAsync("SchedulePause", ("on", on ? "true" : "false"))).Code);
            Assert.Equal(on, (await PageAsync()).Paused);
        }
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("ScheduleDelete", ("id", made.Id))).Code);
        Assert.Empty((await PageAsync()).Items);
        foreach (var handler in new[] { "ScheduleSwitch", "ScheduleDelete", "ScheduleRun" })
        {
            var (code, text) = await PostAsync(handler, ("id", made.Id), ("on", "true"));
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Contains(ScheduleStore.Gone, WebUtility.HtmlDecode(text));
        }
    }

    [Theory]
    [InlineData("name", "", "이름을")]
    [InlineData("task", " ", "시킬 일을")]
    [InlineData("time", "25:00", null)]
    [InlineData("kind", "Weekly", null)] // 요일을 고르지 않음
    [InlineData("workspace", "없는 폴더", "작업 폴더")]
    [InlineData("level", "Command", "권한")]
    [InlineData("model", "gpt", "모델")]
    public async Task Save_RefusesWithReason(string key, string value, string? why)
    {
        var (code, text) = await PostAsync("ScheduleSave", Form((key, value)));
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.NotEmpty(text);
        if (why is not null) Assert.Contains(why, WebUtility.HtmlDecode(text));
        Assert.Empty((await PageAsync()).Items);
    }

    [Fact]
    public async Task Next_TellsTimeOrReason()
    {
        var next = await http.GetAsync<ScheduleNextJson>("/?handler=ScheduleNextJson&kind=Hours&hours=6");
        Assert.Null(next.Error);
        Assert.InRange(next.NextAt!.Value, DateTimeOffset.Now, DateTimeOffset.Now.AddHours(7));
        next = await http.GetAsync<ScheduleNextJson>("/?handler=ScheduleNextJson&kind=Weekly&time=02:00");
        Assert.Null(next.NextAt);
        Assert.NotEmpty(next.Error!);
    }

    /// <summary>조용히 끝난 방: 예약 화면에서만 열린다. 앱을 끌 때 도는 일로 세도록 /api/rooms에는 표시와 함께 남는다.</summary>
    [Fact]
    public async Task QuietRoom_IsHiddenEverywhereButTheRecord()
    {
        var lead = app.Room("총괄");
        var run = await RanAsync((await MadeAsync(("name", "조용한 예약"))).Id);
        Assert.Equal(("Quiet", null), (run.Outcome, run.Text));
        var id = run.RoomId!;
        Assert.True(app.Store.Get(id)!.OffList);
        var row = (await http.GetAsync<JsonArray>("/api/rooms")).Single(r => (string)r!["id"]! == id)!;
        Assert.True((bool)row["offList"]!);
        Assert.Equal(HttpStatusCode.OK, (await http.Http.GetAsync($"/Room/{id}?handler=MessagesJson")).StatusCode);

        var list = app.Services.GetRequiredService<RoomList>();
        Assert.Empty(list.Search("조용한 예약", quick: true));
        Assert.DoesNotContain(id, await http.Http.GetStringAsync($"/?handler=SubPickJson&room={lead.Id}"));
        Assert.Empty(app.Services.GetRequiredService<ScheduleRunner>().Alerts);

        // 고정하면 목록에 나온다 — 나온 방은 기록에서 밀려나도 치우지 않는다
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{id}?handler=Pin", ("on", "true"))).Code);
        Assert.Equal((true, false), (app.Store.Get(id)!.Pinned, app.Store.Get(id)!.OffList));
    }

    /// <summary>못 끝낸 방은 목록에 나오고, PC가 받아 갈 알림이 생긴다. 방을 만들기 전에 막힌 것은 방 없이.</summary>
    [Fact]
    public async Task FailedRoom_IsListed_AndAlertIsGiven()
    {
        var failed = await RanAsync((await MadeAsync(("name", "막히는 예약"), ("task", "run: fail"))).Id);
        Assert.Equal("Failed", failed.Outcome);
        Assert.False(app.Store.Get(failed.RoomId!)!.OffList);
        Assert.NotEmpty(app.Services.GetRequiredService<RoomList>().Search("막히는 예약", quick: false));

        var alert = Assert.Single(await http.GetAsync<JsonArray>("/api/schedules/alerts"))!;
        Assert.Equal((failed.Id, "예약 못 끝냄 · 막히는 예약", failed.RoomId), ((string)alert["id"]!, (string)alert["title"]!, (string?)alert["roomId"]));
        Assert.Equal(failed.Text, (string?)alert["text"]);
    }
}

/// <summary>예약 작업 화면 (넓은 창 · 좁은 창).</summary>
public sealed class ReactScheduleTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private async Task<ChatPage> OpenAsync(string path, int width = 1440)
    {
        var page = await browser.OpenAsync(app.NewUrl(path), width, 900, ".hdr-title");
        await page.EvalAsync("(() => { window.asked = []; window.confirm = (t) => { asked.push(t); return true; }; })()");
        return page;
    }

    /// <summary>앞 시험이 남긴 예약을 지운다 (앱을 같이 쓴다).</summary>
    private ScheduleStore Empty()
    {
        var store = app.Services.GetRequiredService<ScheduleStore>();
        foreach (var old in store.All()) Assert.Null(store.Delete(old.Id));
        return store;
    }

    private static Task<string> TextAsync(ChatPage page, string selector) => page.EvalAsync<string>($"document.querySelector({Js(selector)}).textContent");
    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "light", "dark" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
    }

    [ReactFact]
    public async Task Make_Edit_SwitchOff_PauseAll_Delete()
    {
        var store = Empty();
        await using var page = await OpenAsync("/");
        await ClickAsync(page, ".side-foot a[href='/?schedule=1']");
        await page.WaitForAsync("document.querySelector('.hdr-title').textContent === '예약 작업' && document.querySelector('.sched-top .primary')", "예약 화면");
        Assert.Equal("/?schedule=1", await page.EvalAsync<string>("location.pathname + location.search"));
        Assert.False(await page.EvalAsync<bool>("document.querySelector('.sched-top').textContent.includes('모두 멈추기')")); // 아직 멈출 것이 없다

        await ClickAsync(page, ".sched-top .primary");
        await page.WaitForAsync("document.querySelector('.sched-form')", "만들기");
        Assert.Equal("Read", await page.EvalAsync<string>("document.querySelector('[name=level]:checked').value"));
        await TypeAsync(page, ".sched-form [name=name]", "밤 시험");
        await TypeAsync(page, ".sched-form [name=task]", "시험을 돌려 줘");
        await ClickAsync(page, ".sched-form [value=Weekly]");
        await page.WaitForAsync("document.querySelectorAll('[name=days]:checked').length === 5", "평일");
        for (var day = 1; day <= 5; day++) await ClickAsync(page, $"[name=days][value='{day}']");
        await page.WaitForAsync("document.querySelector('.sched-when [role=status]').textContent.includes('요일')", "요일을 고르라는 안내");
        await ClickAsync(page, "[name=days][value='6']");
        await TypeAsync(page, ".sched-form [name=time]", "03:30");
        await page.WaitForAsync("/다음: .*3:30/.test(document.querySelector('.sched-when [role=status]').textContent)", "다음 때");
        await ClickAsync(page, ".sched-form [value=App]");
        await page.WaitForAsync("document.querySelector('.sched-form').textContent.includes('카드가 필요한 일은 바로 거절해요')", "앱 권한 안내");
        await ClickAsync(page, ".sched-form .primary");
        await page.WaitForAsync("document.querySelector('[data-schedule]')", "만든 예약");
        var made = Assert.Single(store.All());
        Assert.Equal((ScheduleKind.Weekly, "03:30", PermissionLevel.App), (made.Spec.When.Kind, made.Spec.When.At, made.Spec.Level));
        Assert.Equal([6], made.Spec.When.Days);
        Assert.Contains("앱 단계", await TextAsync(page, ".sched-meta"));

        await ClickAsync(page, "[data-schedule] .btn", "고치기");
        await page.WaitForAsync("document.querySelector('.sched-form [name=task]')?.value === '시험을 돌려 줘' && document.querySelector('[name=time]').value === '03:30'", "고치기 칸이 채워짐");
        await TypeAsync(page, ".sched-form [name=name]", "새벽 시험");
        await ClickAsync(page, ".sched-form .primary");
        await page.WaitForAsync("document.querySelector('.sched-head b')?.textContent === '새벽 시험'", "고친 이름");

        await ClickAsync(page, "[data-schedule] [role=switch]");
        await page.WaitForAsync("document.querySelector('.sched-meta').textContent.includes('꺼짐')", "꺼짐");
        await ClickAsync(page, "[data-schedule] [role=switch]");
        await page.WaitForAsync("document.querySelector('.sched-meta').textContent.includes('다음: ')", "다시 켜짐");
        await ClickAsync(page, ".sched-top .btn", "모두 멈추기");
        await page.WaitForAsync("document.querySelector('.banner.warn')?.textContent.includes('모두 멈춰 뒀어요') && document.querySelector('.sched-meta').textContent.includes('멈춤')", "모두 멈춤");
        await ClickAsync(page, ".sched-top .btn", "다시 켜기");
        await page.WaitForAsync("!document.querySelector('.banner.warn')", "다시 돎");

        await ClickAsync(page, "[data-schedule] .btn", "지우기");
        await page.WaitForAsync("!document.querySelector('[data-schedule]')", "지워짐");
        Assert.Contains("새벽 시험", await page.EvalAsync<string>("asked[0]"));
        page.AssertNoErrors();
    }

    /// <summary>지금 한 번 돌리기: 조용히 끝나면 기록만 남고 왼쪽 목록에는 나오지 않는다. 못 끝내면 나온다. 기록의 까닭과 "대화 보기"가 열린다.</summary>
    [ReactTheory]
    [InlineData(1440)]
    [InlineData(384)]
    public async Task RunNow_ShowsRecord_AndListsOnlyWhatNeedsEyes(int width)
    {
        app.Room("늘 있는 방"); // 가짜 claude가 기록을 쓸 폴더도 만든다
        var store = Empty();
        string Make(string name, string task)
        {
            Assert.Null(store.Save(null, new ScheduleSpec(name, "run: " + task, null, new ScheduleWhen(ScheduleKind.Hours, null, null, 12), "ws", PermissionLevel.Read, "opus", null), DateTimeOffset.Now));
            return store.All()[^1].Id;
        }
        var (quiet, fails) = (Make("조용한 예약", "say 1"), Make("아주 길어서 좁은 창에서는 한 줄에 다 들어가지 않는 이름을 가진 못 끝내는 예약", "fail"));
        await using var page = await OpenAsync("/?schedule=1", width);
        foreach (var (id, label) in new[] { (quiet, "조용히 끝남"), (fails, "못 끝냄") })
        {
            await page.WaitForAsync($"document.querySelector('[data-schedule=\"{id}\"]')", "예약");
            await ClickAsync(page, $"[data-schedule='{id}'] .btn", "지금 한 번 돌리기");
            await page.WaitForAsync($"document.querySelector('[data-schedule=\"{id}\"] .sched-meta').textContent.includes('지금 도는 중')", "도는 중", ChatPage.TurnWait);
            await page.WaitForAsync($"document.querySelector('[data-schedule=\"{id}\"] .sched-runs')?.textContent.includes('{label}')", label, ChatPage.TurnWait);
        }
        await ShotAsync(page, $"schedule-list-{width}");
        var (hidden, shown) = (store.Get(quiet)!.Runs[0].RoomId!, store.Get(fails)!.Runs[0].RoomId!);
        await page.WaitForAsync($"document.querySelector('.sidebar [data-room=\"{shown}\"]')", "못 끝낸 방이 목록에");
        Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('[data-room=\"{hidden}\"]')"));
        Assert.Equal("", await page.EvalAsync<string>("[...document.querySelectorAll('.sched *, .sched-top *')].filter(e => { const r = e.getBoundingClientRect(); return r.width && (r.right > innerWidth || r.left < 0); }).map(e => e.outerHTML.slice(0, 80)).join('|')"));

        await ClickAsync(page, $"[data-schedule='{quiet}'] .sched-runs a");
        await page.WaitForAsync($"location.pathname === '/Room/{hidden}' && document.querySelector('.history')?.textContent.includes('say-1')", "조용히 끝난 대화");
        page.AssertNoErrors();
    }

    /// <summary>좁은 창에서도 만들기 칸이 창 밖으로 나가지 않는다.</summary>
    [ReactFact]
    public async Task Form_FitsNarrow()
    {
        await using var page = await OpenAsync("/?schedule=1", 384);
        await page.WaitForAsync("document.querySelector('.sched-top .primary')", "예약 목록");
        await ClickAsync(page, ".sched-top .primary");
        await page.WaitForAsync("document.querySelector('.sched-form')", "만들기");
        await ClickAsync(page, ".sched-form [value=Weekly]");
        await page.WaitForAsync("document.querySelector('[name=days]')", "요일");
        await ShotAsync(page, "schedule-form-384");
        Assert.Equal("", await page.EvalAsync<string>("[...document.querySelectorAll('.sched-form *')].filter(e => { const r = e.getBoundingClientRect(); return r.width && (r.right > innerWidth || r.left < 0); }).map(e => e.outerHTML.slice(0, 80)).join('|')"));
        page.AssertNoErrors();
    }
}
