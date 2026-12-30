using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>끊긴 답의 줄과 단추 (실제 브라우저).</summary>
public sealed class ReactCutTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Cut = ".system.cut-line", Text = "document.querySelector('" + Cut + "')?.innerText ?? ''";
    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();
    private static Task PressAsync(ChatPage page, string label) =>
        page.EvalAsync<bool>($"[...document.querySelectorAll('{Cut} button')].find(b => b.textContent === '{label}').click(), true");
    private static Task<string> ButtonsAsync(ChatPage page) => page.EvalAsync<string>($"[...document.querySelectorAll('{Cut} button')].map(b => b.textContent).join('|')");
    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name));
    }

    private async Task<Room> LimitedAsync(string title)
    {
        var room = app.Store.Create("ws", PermissionLevel.Read, "opus", title);
        Assert.Null(Hub.Send(room.Id, "limit 3600"));
        await IdleAsync(room);
        return room;
    }

    private async Task IdleAsync(Room room)
    {
        var until = DateTime.UtcNow + ChatPage.TurnWait;
        while (Hub.IsBusy(room.Id))
        {
            Assert.True(DateTime.UtcNow < until, "방이 풀리지 않음");
            await Task.Delay(50);
        }
    }

    [ReactFact]
    public async Task Limit_ReserveCancelContinue()
    {
        var room = await LimitedAsync("한도에 걸린 방");
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, Cut);
        Assert.Matches(@"구독 한도\(5시간\)에 걸려 끊겼어요 · .*\d\d:\d\d에 풀려요", await page.EvalAsync<string>(Text));
        Assert.Equal("이어서 하기|풀리면 이어서 하기|닫기", await ButtonsAsync(page));
        Assert.False(await page.EvalAsync<bool>("document.body.innerText.includes('마지막 실행 실패')")); // 같은 말을 두 번 하지 않는다
        await ShotAsync(page, "cut-limit.png");

        await PressAsync(page, "풀리면 이어서 하기");
        await page.WaitForAsync($"({Text}).includes('에 이어서 해요')", "예약됨", ChatPage.TurnWait);
        Assert.Equal("지금 이어서 하기|예약 취소", await ButtonsAsync(page));
        await ShotAsync(page, "cut-reserved.png");
        await page.ResizeAsync(420, 900); // 좁은 창에서도 단추가 잘리지 않는다
        Assert.True(await page.EvalAsync<bool>($"(() => {{ const c = document.querySelector('{Cut}'); return c.scrollWidth <= c.clientWidth; }})()"));
        await page.ResizeAsync(1440, 900);
        await PressAsync(page, "예약 취소");
        await page.WaitForAsync($"({Text}).includes('에 풀려요')", "예약 취소됨", ChatPage.TurnWait);
        Assert.Null(app.Store.Get(room.Id)!.Cut!.ReserveAt);

        await PressAsync(page, "이어서 하기");
        await page.WaitForAsync($"!document.querySelector('{Cut}')", "이어서 함", ChatPage.TurnWait);
        await IdleAsync(room);
        Assert.Equal((null, true), (app.Store.Get(room.Id)!.Cut, app.Store.Get(room.Id)!.LastError is null));
    }

    /// <summary>화면을 열어 둔 채 한도가 풀리면 "풀려요"와 예약 단추가 사라진다.</summary>
    [ReactFact]
    public async Task Limit_LinePassesTheReset()
    {
        var room = await LimitedAsync("곧 풀리는 방");
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, Cut);
        app.Store.Update(room.Id, r => r with { Cut = r.Cut! with { ResetsAt = DateTimeOffset.Now.AddSeconds(4) } });
        Assert.Null(Hub.Unreserve(room.Id, app.Store.Get(room.Id)!.Cut!.Id)); // 화면이 새 시각을 받게
        await page.WaitForAsync($"document.querySelectorAll('{Cut} button').length === 2 && !({Text}).includes('풀려요')", "풀림", ChatPage.TurnWait);
        Assert.Equal("이어서 하기|닫기", await ButtonsAsync(page));
    }

    /// <summary>앱이 건 예약은 RND 사이클 스위치를 끄면 열린 화면에서도 바로 사라진다.</summary>
    [ReactFact]
    public async Task AppReservation_LeavesWithTheSwitch()
    {
        var room = await LimitedAsync("연구 방");
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.App, Rnd = true, Cut = r.Cut! with { ReserveAt = r.Cut.ResetsAt, Auto = 1 } });
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, Cut);
        Assert.Equal("지금 이어서 하기|예약 취소", await ButtonsAsync(page));
        const string Rnd = "[...document.querySelectorAll('.switch-chip')].find(b => b.textContent === 'RND 사이클')";
        await page.WaitForAsync($"!!({Rnd})", "스위치", ChatPage.TurnWait);
        await page.EvalAsync<bool>($"({Rnd}).click(), true");
        await page.WaitForAsync($"({Text}).includes('에 풀려요')", "예약 사라짐", ChatPage.TurnWait);
        Assert.Equal("이어서 하기|풀리면 이어서 하기|닫기", await ButtonsAsync(page));
    }

    /// <summary>잇는 말은 앱이 쓴 글이라 내 말풍선이 아니라 이름 붙은 상자로 보인다.</summary>
    [ReactFact]
    public async Task ResumeText_IsNotMyBubble()
    {
        var room = app.Room("이은 방", ChatApp.User("해 줘", 0), ChatApp.Conductor("하던 중", 1),
            ChatApp.User(RoomRelay.ResumeHead + "\n\n앞 답이 앱이 꺼지면서 도중에 끊겼어요.", 2), ChatApp.Conductor("이어서 했어요", 3));
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, ".history .relay");
        Assert.Equal("이어서 하기", await page.EvalAsync<string>("document.querySelector('.history .relay').ariaLabel"));
        Assert.Equal(1, await page.EvalAsync<int>("document.querySelectorAll('.history .msg.user').length"));
        await ShotAsync(page, "cut-continued.png");
    }

    [ReactFact]
    public async Task Exit_LineFitsAPhone_AndCloses()
    {
        var room = await LimitedAsync("앱이 꺼진 방");
        app.Store.Update(room.Id, r => r with { Cut = new RoomCut("cut", CutReason.App, DateTimeOffset.Now) { Note = "잇지 못했어요: 시험" } });
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 390, 800, Cut);
        Assert.Contains("앱이 꺼지면서 이 답이 끊겼어요", await page.EvalAsync<string>(Text));
        Assert.Equal("이어서 하기|닫기", await ButtonsAsync(page));
        Assert.True(await page.EvalAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await ShotAsync(page, "cut-app.png");
        await PressAsync(page, "닫기");
        await page.WaitForAsync($"!document.querySelector('{Cut}')", "닫힘", ChatPage.TurnWait);
        Assert.Null(app.Store.Get(room.Id)!.Cut);
    }
}
