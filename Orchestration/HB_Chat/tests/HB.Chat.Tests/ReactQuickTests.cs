using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>빠른 질문의 화면: 미니 창 머리 단추 · 찍은 그림 붙이기 · 큰 창에서 보이는 곳.</summary>
public sealed class ReactQuickTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Title = "document.querySelector('.hdr-title').textContent";
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();

    private Room Quick(string title, params string[] lines) => app.Store.Update(app.Room(title, lines).Id, r => r with { Quick = true, LastRunAt = DateTimeOffset.Now })!;

    private async Task<ChatPage> OpenAsync(string path, int width, int height)
    {
        var page = await browser.OpenAsync(app.NewUrl(path), width, height, ".hdr-title");
        await page.EvalAsync("(() => { window.asked = []; window.told = []; window.confirm = (t) => { asked.push(t); return window.answer ?? true; }; window.alert = (t) => { told.push(t); }; })()");
        return page;
    }

    private Task<ChatPage> MiniAsync(Room room, int width = 364, int height = 491) => OpenAsync($"/Room/{room.Id}?view=mini", width, height);

    /// <summary>다른 방 배지까지 있어도 머리는 한 줄이고 단추가 창 밖으로 나가지 않는다.</summary>
    [ReactTheory]
    [InlineData(364, 491)]
    [InlineData(284, 251)]
    public async Task Mini_HeadFitsOneLine(int width, int height)
    {
        var busy = app.Store.Update(app.Room("기다리는 방").Id, r => r with { Level = PermissionLevel.Command })!;
        await using var page = await MiniAsync(Quick("이름이 꽤 긴 빠른 질문 하나를 열어 봐요", ChatApp.User("q", 0), ChatApp.Conductor("답", 1)), width, height);
        await page.WaitForAsync("document.querySelectorAll('.hdr .btn').length === 2", "단추 둘");
        try
        {
            Hub.Send(busy.Id, "approve please");
            await page.WaitForAsync("document.querySelector('.wait-badge.other')", "다른 방 배지", ChatPage.TurnWait);
            Assert.Equal("", await page.EvalAsync<string>("[...document.querySelectorAll('.hdr > *')].filter(e => { const r = e.getBoundingClientRect(), h = document.querySelector('.hdr').getBoundingClientRect(); " +
                "return r.left < 0 || r.right > innerWidth || r.top < h.top || r.bottom > h.bottom; }).map(e => e.outerHTML.slice(0, 80)).join('|')"));
            Assert.InRange(await page.EvalAsync<double>("document.querySelector('.hdr').getBoundingClientRect().height"), 30, 40);
            if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, $"quick-{width}.png"));
        }
        finally { Hub.Stop(busy.Id); }
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Mini_KeepMakesRoom_NormalRoomHasNoButtons()
    {
        var room = Quick("남길 질문", ChatApp.User("q", 0));
        await using var page = await MiniAsync(room);
        await page.WaitForAsync("document.querySelectorAll('.hdr .btn').length === 2", "단추 둘");
        await ClickAsync(page, ".hdr .btn", "방으로 만들기");
        await page.WaitForAsync("!document.querySelector('.hdr .btn')", "보통 방이면 단추가 없다");
        Assert.False(app.Store.Get(room.Id)!.Quick);
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Mini_DeleteAsksFirst()
    {
        var room = Quick("지울 질문", ChatApp.User("q", 0));
        await using var page = await MiniAsync(room);
        await page.WaitForAsync("document.querySelector('.hdr [aria-label=지우기]')", "지우기");
        await page.EvalAsync("window.answer = false");
        await ClickAsync(page, ".hdr [aria-label=지우기]");
        Assert.Contains("되살릴 수 없어요", await page.EvalAsync<string>("asked.join()"));
        Assert.NotNull(app.Store.Get(room.Id));
        await page.EvalAsync("window.answer = true");
        await ClickAsync(page, ".hdr [aria-label=지우기]");
        await page.WaitForAsync("location.pathname === '/'", "방을 떠남 — 데스크톱이 이것을 보고 다른 방을 연다");
        Assert.Null(app.Store.Get(room.Id));
        page.AssertNoErrors(removed: room.Id); // 화면을 열며 보낸 읽음 표시 · 알림 연결이 지운 뒤에 닿을 수 있다
    }

    /// <summary>세션 기록이 남으면 어디에 남았는지 알리고 방은 떠난다.</summary>
    [ReactFact]
    public async Task Mini_DeleteTellsLeftFiles()
    {
        var room = Quick("기록이 잡힌 질문", ChatApp.User("q", 0));
        await using var page = await MiniAsync(room);
        await page.WaitForAsync("document.querySelector('.hdr [aria-label=지우기]')", "지우기");
        using (File.Open(app.TranscriptPath(room.SessionId), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await ClickAsync(page, ".hdr [aria-label=지우기]");
            await page.WaitForAsync("told.length === 1 && told[0].includes('" + room.SessionId + "')", "남은 자리", ChatPage.TurnWait);
        }
        await page.WaitForAsync("location.pathname === '/'", "방을 떠남");
    }

    /// <summary>찍은 그림은 한 번만 붙는다 — 새로고침해도 초안에 남은 것 하나뿐이고, 못 찾으면 알리고 보통 때처럼 쓴다.</summary>
    [ReactFact]
    public async Task Shot_AttachesOnce_MissingOneTells()
    {
        var room = Quick("");
        var folder = Directory.CreateDirectory(Attachments.Folder(Path.Combine(app.Dir, "data"), room.Id)).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "화면 1.png"), Png);
        await using var page = await OpenAsync($"/Room/{room.Id}?view=mini&shot={Uri.EscapeDataString("화면 1.png")}", 364, 491);
        await page.WaitForAsync("document.querySelectorAll('.attach-chip').length === 1 && document.querySelector('.attach-chip').textContent.includes('화면 1.png')", "붙음");
        Assert.Equal("?view=mini", await page.EvalAsync<string>("location.search"));
        await page.WaitForAsync("document.activeElement.matches('#text')", "바로 칠 수 있다");
        await page.EvalAsync("window.old = true");
        await page.EvalAsync("setTimeout(() => location.reload())");
        await page.WaitForAsync("!window.old && document.querySelectorAll('.attach-chip').length === 1", "새로고침 뒤");

        await TypeAsync(page, "#text", "이 그림이 뭐예요?");
        await ClickAsync(page, ".island-acts .btn.primary");
        await page.WaitForAsync("!document.querySelector('.attach-chip') && document.querySelector('.feed').textContent.includes('이 그림이 뭐예요?')", "보냄", ChatPage.TurnWait);
        page.AssertNoErrors();

        await using var lost = await OpenAsync($"/Room/{room.Id}?view=mini", 364, 491);
        await lost.EvalAsync($"(() => {{ history.replaceState(null, '', '/Room/{Quick("").Id}?view=mini&shot=no.png'); dispatchEvent(new PopStateEvent('popstate')); }})()");
        await lost.WaitForAsync("told.join().includes('찍은 그림을 붙이지 못했어요')", "알림");
        Assert.Equal("?view=mini", await lost.EvalAsync<string>("location.search"));
    }

    /// <summary>목록 · 명령 창 · 다른 방 배지에는 없고, 검색으로 찾아 열면 메뉴에서 방으로 만든다.</summary>
    [ReactFact]
    public async Task MainWindow_OnlySearchFindsIt()
    {
        var plain = app.Room("보통 방");
        var room = Quick("숨은 질문", ChatApp.User("코끼리 이야기", 0), ChatApp.Conductor("네", 1));
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        await using var page = await OpenAsync("/Room/" + plain.Id, 1440, 900);
        await page.WaitForAsync($"document.querySelector('.rooms [data-room=\"{plain.Id}\"]')", "목록");
        try
        {
            Hub.Send(room.Id, "approve please");
            await page.WaitForAsync($"fetch('/api/rooms').then(r => r.json()).then(all => all.some(r => r.id === '{room.Id}' && r.quick && r.activity === 'Approval'))", "서버에서는 기다리는 중", ChatPage.TurnWait);
            await page.EvalAsync("new Promise(r => setTimeout(r, 700))"); // 화면이 그 신호를 받아 다시 그릴 때까지
            Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('[data-room=\"{room.Id}\"], .wait-badge.other')"));
            await page.EvalAsync("document.body.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyK', key: 'k', ctrlKey: true, bubbles: true, cancelable: true }))");
            await page.WaitForAsync("document.querySelector('.palette-text')", "명령 창");
            Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('.palette [data-key=\"{room.Id}\"]')"));
            await page.PressEscapeAsync();
        }
        finally { Hub.Stop(room.Id); }

        await TypeAsync(page, ".search", "코끼리");
        await page.WaitForAsync("document.querySelector('.hit-row .badge')?.textContent === '빠른 질문'", "검색 배지");
        await ClickAsync(page, ".hit-row");
        await page.WaitForAsync(Title + " === '숨은 질문' && document.querySelector('.hdr .menu')", "검색으로 열림");
        await ClickAsync(page, ".hdr .menu > .btn");
        await page.WaitForAsync("document.querySelector('.hdr .menu-items')", "메뉴");
        var menu = await page.EvalAsync<string>("document.querySelector('.hdr .menu-items').textContent");
        Assert.Contains("빠른 질문 지우기", menu);
        Assert.DoesNotContain("휴지통으로", menu);
        await ClickAsync(page, ".hdr .menu-items button", "방으로 만들기");
        await TypeAsync(page, ".search", "");
        await page.WaitForAsync($"document.querySelector('.rooms [data-room=\"{room.Id}\"]')", "이제 목록에 있다");
        page.AssertNoErrors();
    }
}
