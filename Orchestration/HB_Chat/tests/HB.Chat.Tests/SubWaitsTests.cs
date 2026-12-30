using HB.Chat;
using HB.Chat.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>총괄 화면에 모아 보이는 "작업방이 기다려요": 무엇을 기다리는 것으로 보는지, 거기서 한 답이 그 작업방에만 가는지.</summary>
public sealed class SubWaitsTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>, IDisposable
{
    private readonly AppClient _client = new(app);
    public void Dispose() => _client.Dispose();

    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();

    private Room Lead(string title) => app.Store.Create("ws", PermissionLevel.App, "opus", title, shape: r => r with { Project = true });

    private Room Sub(Room lead, string title, params string[] lines)
    {
        var room = app.Room(title, lines);
        return app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command, IsSub = true, Lead = lead.Id, LastRunAt = lines.Length > 0 ? DateTimeOffset.Now : null })!;
    }

    private Task<List<SubWaitJson>> Waits(Room lead) => _client.GetAsync<List<SubWaitJson>>($"/Room/{lead.Id}?handler=SubWaitsJson");

    [Fact]
    public async Task Stopped_IsAnswerWithoutReport()
    {
        var lead = Lead("분류 총괄");
        var asked = ChatApp.Base.AddSeconds(1);
        RoomReport Report(RoomReportKind kind, int seconds) => new("r1", kind, "보고", asked.AddSeconds(seconds));
        Room Told(string title, RoomReport? report) => app.Store.Update(Sub(lead, title, ChatApp.User("해 줘", 1), ChatApp.Conductor("계획이에요 [[icon:질문]]\n\n진행할까요?", 2)).Id, r => r with { Report = report })!;

        var silent = Told("보고 없음", null);
        Told("보고함", Report(RoomReportKind.Done, 1));
        Told("막힘을 보고함", Report(RoomReportKind.Blocked, 1));
        var again = Told("더 맡긴 뒤 보고 없음", Report(RoomReportKind.Done, -1));
        Sub(lead, "아직 첫 말 없음");
        app.Store.Update(Told("합치는 중", null).Id, r => r with { Merging = true });
        var failed = Told("실패", null);
        app.Store.Update(failed.Id, r => r with { LastError = "한도에 걸림" });
        var cut = Told("앱이 꺼져 첫 답이 끊김", null);
        app.Store.Update(cut.Id, r => r with { LastRunAt = null, Cut = new("c1", CutReason.App, asked) });
        app.Store.Update(Told("한도가 풀리면 잇기로 함", null).Id, r => r with { Cut = new("c2", CutReason.Limit, asked) { ReserveAt = DateTimeOffset.Now.AddHours(1) } });
        var stale = Told("끝을 보고하고 더 받은 뒤 합치기 결과가 옴", Report(RoomReportKind.NotMerged, 1) with { SaidAt = asked.AddSeconds(-1) });

        var unsent = Told("보고한 뒤 온 말이 시작도 못 함", Report(RoomReportKind.Done, 1));
        app.Store.Update(unsent.Id, r => r with { LastError = "워크트리를 맞추지 못함" });
        app.Store.Update(Told("사용자가 중지함", null).Id, r => r with { Stopped = true });

        var waits = await Waits(lead);
        Assert.Equal([silent.Id, again.Id, failed.Id, cut.Id, stale.Id, unsent.Id], waits.Select(w => w.Id));
        Assert.All(waits, w => Assert.Empty(w.Approvals));
        Assert.Equal((false, "계획이에요 \n\n진행할까요?"), (waits[0].Stopped!.Failed, waits[0].Stopped!.Text));
        Assert.Equal((true, "한도에 걸림"), (waits[2].Stopped!.Failed, waits[2].Stopped!.Text));
        Assert.Equal((true, "앱이 꺼지면서 이 답이 끊겼어요"), (waits[3].Stopped!.Failed, waits[3].Stopped!.Text));

        app.Store.Update(lead.Id, r => r with { Project = false });
        Assert.Empty(await Waits(lead));
    }

    /// <summary>막힘을 보고한 뒤 앱이 쉬는 동안 요약해도 새로 시킨 말로 보지 않는다.</summary>
    [Fact]
    public async Task IdleCompaction_IsNotNewAsk()
    {
        var lead = Lead("요약 총괄");
        var sub = Sub(lead, "요약한 방", ChatApp.User("해 줘", 1), ChatApp.Conductor("막혔어요", 2), ChatApp.User("<command-name>/compact</command-name>\n<command-message>compact</command-message>\n<command-args></command-args>", 30));
        app.Store.Update(sub.Id, r => r with { Report = new("r1", RoomReportKind.Blocked, "막힘", ChatApp.Base.AddSeconds(2)) });
        Assert.Empty(await Waits(lead));
    }

    [ReactFact]
    public async Task CardAnsweredInLead_GoesToThatSubOnly()
    {
        var lead = Lead("카드 총괄");
        var (one, two) = (Sub(lead, "작업방 하나"), Sub(lead, "작업방 둘"));
        app.Store.Update(lead.Id, r => r with { WakeOff = true });
        await using var page = await ReactScreenTests.OpenRoomAsync(browser, app, lead.Id);
        var (ends, other) = (Hub.Subscribe(one.Id), Hub.Subscribe(two.Id));
        Hub.Send(one.Id, "approve please");
        Hub.Send(two.Id, "approve please");
        string In(Room r) => $"[data-wait=\"{r.Id}\"]";
        await page.WaitForAsync($"document.querySelector('{In(one)} .approve-cmd')?.textContent === 'git status' && document.querySelector('{In(two)} .approve-cmd')", "두 작업방의 카드", ChatPage.TurnWait);
        Assert.Equal("작업방이 기다려요 2", await page.EvalAsync<string>("document.querySelector('.sub-waits-head span').textContent"));
        Assert.Equal(0, await page.EvalAsync<int>("document.querySelectorAll('.feed [data-card]').length")); // 총괄 대화의 카드가 아니다
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, "sub-waits-cards.png"));

        await ReactScreenTests.TypeAsync(page, $"{In(one)} .reason", "그건 하지 마");
        await ReactScreenTests.ClickAsync(page, $"{In(one)} .acts .btn", "거절");
        Assert.Contains("그건 하지 마", await End(ends));
        await page.WaitForAsync($"!document.querySelector('{In(one)} .approve-card') && document.querySelector('{In(two)} .approve-card')", "답한 카드만 사라짐");
        Assert.Equal((RoomNow.Approval, RoomNow.Idle), (Hub.StateOf(two.Id).Now, Hub.StateOf(lead.Id).Now));

        await ReactScreenTests.ClickAsync(page, $"{In(two)} .acts .btn", "허용");
        Assert.DoesNotContain("그건 하지 마", await End(other));
        Assert.Null(app.Store.Get(lead.Id)!.LastRunAt); // 총괄 지휘자는 거치지 않는다
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Stopped_ReplyGoesToSub_AndCanBePutAway()
    {
        var lead = Lead("답장 총괄");
        var sub = Sub(lead, "멈춘 방", ChatApp.User("계획부터 보여 줘", 1), ChatApp.Conductor("이렇게 할게요. 진행할까요?", 2));
        await using var page = await ReactScreenTests.OpenRoomAsync(browser, app, lead.Id);
        await page.WaitForAsync("document.querySelector('.sub-waits .plan-text')?.textContent.includes('진행할까요?')", "멈춘 답");
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, "sub-waits-stopped.png"));
        var events = Hub.Subscribe(sub.Id);
        await ReactScreenTests.TypeAsync(page, ".sub-waits-reply textarea", "say 1");
        await ReactScreenTests.ClickAsync(page, ".sub-waits-reply .btn", "보내기");
        await End(events);
        await page.WaitForAsync("document.querySelector('.sub-waits .plan-text') && !document.querySelector('.sub-waits .plan-text').textContent.includes('진행할까요?') && document.querySelector('.sub-waits-reply textarea').value === ''", "새 답으로 바뀜", ChatPage.TurnWait);
        Assert.Null(app.Store.Get(lead.Id)!.LastRunAt);

        await ReactScreenTests.ClickAsync(page, ".sub-waits-top .btn", "치우기");
        await page.WaitForAsync("!document.querySelector('.sub-waits')", "치움");
        page.AssertNoErrors();
    }

    private static async Task<string> End(System.Threading.Channels.Channel<LiveEvent> events)
    {
        using var cancel = new CancellationTokenSource(ChatPage.TurnWait);
        LiveEvent ev;
        do ev = await events.Reader.ReadAsync(cancel.Token); while (ev.Kind != "end");
        return ev.Text ?? "";
    }
}
