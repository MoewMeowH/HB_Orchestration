using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>데스크톱 미니 창이 여는 화면 (?view=mini). 크기는 창 안쪽 — 기본 380×560과 최소 300×320에서 틀을 뺀 값.</summary>
public sealed class ReactMiniTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();

    private Room CommandRoom(string title, params string[] lines)
    {
        var room = app.Room(title, lines);
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        return room;
    }

    private Task<ChatPage> OpenAsync(Room room, int width = 364, int height = 491) =>
        browser.OpenAsync(app.NewUrl($"/Room/{room.Id}?view=mini"), width, height, ".hdr-title");

    /// <summary>요소가 대화 칸 · 창 안에 온전히 보인다.</summary>
    private static string Inside(string selector) => $"(() => {{ const r = document.querySelector('{selector}')?.getBoundingClientRect(), f = document.querySelector('.feed').getBoundingClientRect(); " +
        "return !!r && r.height > 0 && r.top >= f.top - 1 && r.bottom <= f.bottom + 1 && r.left >= 0 && r.right <= innerWidth; })()";

    [ReactTheory]
    [InlineData(364, 491)]
    [InlineData(284, 251)]
    public async Task Card_AndInputFit(int width, int height)
    {
        var room = CommandRoom("미니 창에서 보는 이름이 꽤 긴 방");
        await using var page = await OpenAsync(room, width, height);
        Hub.Send(room.Id, "approve please");
        await page.WaitForAsync("document.querySelector('.approve-card')", "카드", ChatPage.TurnWait);
        await page.WaitForAsync(Inside(".approve-card .btn.primary") + " && " + Inside(".approve-card .btn.danger"), "허용 · 거절이 스크롤 없이 보임");
        await page.WaitForAsync(Inside(".approve-cmd") + " && " + Inside(".approve-head"), "제목 · 명령도 함께 보임");
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.reason')"), "이유 칸은 접혀 있다");
        await TypeAsync(page, "#text", string.Join("\n", Enumerable.Range(1, 12).Select(i => $"{i}번째 줄")));
        await page.WaitForAsync("document.querySelectorAll('.island-acts .btn').length === 4", "중지 · 멈추고 보내기 · 끼어들기 · 보내기");
        var outside = await page.EvalAsync<string>("[...document.querySelectorAll('.hdr *, .island *, .approve-card *')].filter(e => { const r = e.getBoundingClientRect(); " +
            "return r.width && (r.left < 0 || r.right > innerWidth + 1 || (e.closest('.island') && r.bottom > innerHeight)); }).map(e => e.outerHTML.slice(0, 60)).join('|')");
        Assert.Equal("", outside);
        Assert.True(await page.EvalAsync<double>("document.querySelector('.feed').clientHeight") >= height * 0.4, "긴 글을 써도 대화 자리가 남는다");
        Assert.Equal("중지|멈추고 보내기|끼어들기|보내기", await page.EvalAsync<string>("[...document.querySelectorAll('.island-acts .btn')].map(b => b.ariaLabel).join('|')"));
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots)
        {
            await page.ScreenshotAsync(Path.Combine(shots, $"mini-{width}-long.png"));
            await TypeAsync(page, "#text", "");
            await page.ScreenshotAsync(Path.Combine(shots, $"mini-{width}.png"));
        }
        await ClickAsync(page, ".approve-card .btn.primary");
        await page.WaitForAsync("!document.querySelector('.approve-card')", "허용하면 카드가 닫힘", ChatPage.TurnWait);
        Hub.Stop(room.Id);
        page.AssertNoErrors();
    }

    /// <summary>입력칸 위에 뜨는 것(기다리는 말 · 명령 목록 · 외부 요청 고르기)이 입력칸을 창 밖으로 밀지 않고, + 메뉴가 잘리지 않는다.</summary>
    [ReactTheory]
    [InlineData(364, 491)]
    [InlineData(284, 251)]
    public async Task PopUps_StayInWindow(int width, int height)
    {
        const string inWindow = "(s => { const r = document.querySelector(s).getBoundingClientRect(); return r.height > 0 && r.top >= 0 && r.left >= 0 && r.right <= innerWidth && r.bottom <= innerHeight ? '' : `${s} ${JSON.stringify(r)}`; })";
        var room = CommandRoom("뜨는 것");
        for (var i = 0; i < 8; i++) app.Services.GetRequiredService<Snippets>().Save(null, $"상용구 {i}", "시험 글"); // '/' 명령과 같은 목록
        await using var page = await OpenAsync(room, width, height);
        try
        {
            Hub.Send(room.Id, "approve please");
            await page.WaitForAsync("document.querySelector('.approve-card')", "카드", ChatPage.TurnWait);
            for (var i = 1; i <= 8; i++) Hub.Send(room.Id, $"{i}번째로 기다리는 꽤 긴 말이에요. 한 줄을 다 차지해요");
            await page.WaitForAsync("document.querySelectorAll('.queued').length === 8", "기다리는 말");
            Assert.Equal("", await page.EvalAsync<string>(inWindow + "('#text')"));

            await TypeAsync(page, "#text", ";");
            await page.WaitForAsync("document.querySelectorAll('.cmd-item').length === 8", "목록");
            foreach (var part in new[] { "#text", ".cmd-list", ".queue", ".island-acts" })
                Assert.Equal("", await page.EvalAsync<string>($"{inWindow}('{part}')"));
            // 화살표로 고른 항목은 늘 목록 안에 보인다 (끝까지 내려갔다가 한 번 더 누르면 맨 위로)
            for (var i = 1; i <= 8; i++)
            {
                await page.EvalAsync("document.querySelector('#text').dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true, cancelable: true }))");
                await page.WaitForAsync($"document.querySelector('.cmd-item[aria-selected=true]').id === 'cmd-{i % 8}'", "↓");
                await page.WaitForAsync("(() => { const r = document.querySelector('.cmd-item[aria-selected=true]').getBoundingClientRect(), l = document.querySelector('.cmd-list').getBoundingClientRect(); return r.top >= l.top && r.bottom <= l.bottom; })()", $"{i}번째 ↓ 뒤 고른 항목이 보임");
            }
            await TypeAsync(page, "#text", "");

            await ClickAsync(page, ".island .menu > button");
            await page.WaitForAsync("document.querySelector('.menu-items.up')", "+ 메뉴");
            Assert.Equal("", await page.EvalAsync<string>(inWindow + "('.menu-items.up')"));
            await ClickAsync(page, ".menu-items.up button", "외부 에이전트 요청");
            await page.WaitForAsync("document.querySelector('.mode-pick')", "외부 요청 고르기");
            foreach (var part in new[] { "#text", ".mode-pick" })
                Assert.Equal("", await page.EvalAsync<string>($"{inWindow}('{part}')"));
            page.AssertNoErrors();
        }
        finally { Hub.Stop(room.Id); } // 남으면 다른 시험의 '다른 방' 배지에 센다
    }

    /// <summary>방을 옮겨도 view=mini가 남는다 — 빠지면 데스크톱이 화면을 다시 연다. 목록 · 곁칸은 만들지 않는다.</summary>
    [ReactFact]
    public async Task MovesBetweenRooms_KeepsMini_AndBuildsNoPanels()
    {
        var room = CommandRoom("첫 방", ChatApp.Conductor("`f.txt`를 보세요", 0));
        var other = CommandRoom("다른 방");
        var opened = app.Room("열린 방");
        Hub.NoteRoomOpened(room.Id, opened.Id, "열린 방");
        await using var page = await OpenAsync(room);
        await page.EvalAsync("window.same = true");
        Assert.Equal("", await page.EvalAsync<string>("[...document.querySelectorAll('.sidebar, .dock-wrap, .dock-rail, .dock-btn, .list-btn, .hdr-facts, .switch-chip, .hint')].map(e => e.className).join('|')"));

        await page.WaitForAsync("document.querySelector('[data-open]')", "열기 줄");
        await ClickAsync(page, "[data-open]");
        await page.WaitForAsync($"document.querySelector('.hdr-title').textContent === '열린 방' && location.href.endsWith('/{opened.Id}?view=mini')", "열기로 옮김");
        Hub.Send(other.Id, "approve please");
        await page.WaitForAsync("document.querySelector('.wait-badge.other')", "다른 방 배지", ChatPage.TurnWait);
        await ClickAsync(page, ".wait-badge.other");
        await page.WaitForAsync($"document.querySelector('.approve-card') && location.href.endsWith('/{other.Id}?view=mini')", "배지로 옮김");
        await page.EvalAsync("history.back()");
        await page.WaitForAsync("document.querySelector('.hdr-title').textContent === '열린 방'", "뒤로");
        Assert.True(await page.EvalAsync<bool>("window.same === true && location.search === '?view=mini'"));
        Hub.Stop(other.Id);
        page.AssertNoErrors();
    }

    /// <summary>쓰던 이유는 접거나 다른 방에 다녀와도 남고, 접은 채 거절해도 함께 간다.</summary>
    [ReactFact]
    public async Task DenyReason_FoldsButStays()
    {
        var room = CommandRoom("이유를 쓰는 방");
        var other = app.Room("다녀올 방");
        await using var page = await OpenAsync(room, 284, 251);
        Hub.Send(room.Id, "approve please");
        await page.WaitForAsync("document.querySelector('.deny-more')", "카드", ChatPage.TurnWait);
        Assert.Equal("false|사유 입력", await page.EvalAsync<string>("(b => `${b.ariaExpanded}|${b.textContent}`)(document.querySelector('.deny-more'))"));
        await ClickAsync(page, ".deny-more");
        await page.WaitForAsync("document.activeElement.matches('.reason')", "펴면 바로 쓴다");
        await TypeAsync(page, ".reason", "지금은 안 돼요");
        await page.WaitForAsync(Inside(".approve-card .btn.primary") + " && " + Inside(".approve-card .btn.danger") + " && " + Inside(".reason"), "펴도 단추가 창 안");
        await ShotAsync(page, "mini-deny-284");
        await GoAsync(page, other);
        await GoAsync(page, room);
        await page.WaitForAsync("document.querySelector('.reason')?.value === '지금은 안 돼요'", "다녀와도 펴진 채 남음");
        await ClickAsync(page, ".deny-more");
        await page.WaitForAsync("!document.querySelector('.reason') && document.querySelector('.deny-more').textContent === '사유 있음'", "접음");
        await page.EvalAsync("(() => { const real = window.fetch; window.fetch = (url, o) => { if (String(url).includes('Approve')) window.sent = new URLSearchParams(o.body).get('reason') ?? o.body.get?.('reason'); return real(url, o); }; })()");
        await ClickAsync(page, ".approve-card .btn.danger");
        await page.WaitForAsync("window.sent === '지금은 안 돼요' && !document.querySelector('.approve-card')", "이유와 함께 거절", ChatPage.TurnWait);
        Hub.Stop(room.Id);
        page.AssertNoErrors();
    }

    /// <summary>Enter를 누르고 있어도 이유 칸만 펴지고, 옮겨 간 칸에서 거절이 나가지 않는다.</summary>
    [ReactFact]
    public async Task DenyReason_HeldEnter_OnlyOpens()
    {
        var room = CommandRoom("길게 누르는 방");
        await using var page = await OpenAsync(room, 284, 251);
        Hub.Send(room.Id, "approve please");
        await page.WaitForAsync("document.querySelector('.deny-more')", "카드", ChatPage.TurnWait);
        await page.EvalAsync("(() => { window.posts = 0; const real = window.fetch; window.fetch = (u, o) => { if (o?.method === 'POST') posts++; return real(u, o); }; document.querySelector('.deny-more').focus(); })()");
        await page.HoldEnterAsync();
        Assert.Equal("0|true", await page.EvalAsync<string>("`${posts}|${document.activeElement.matches('.reason')}`"));
        Hub.Stop(room.Id);
        page.AssertNoErrors();
    }

    /// <summary>방 목록이 오기 전에 펴도, 온 때의 차례를 붙잡는다.</summary>
    [ReactFact]
    public async Task RoomPick_LateList_KeepsOrder()
    {
        var other = CommandRoom("기다릴 방");
        var room = CommandRoom("보는 방");
        await using var page = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}?view=mini"), 364, 491, ".hdr-title",
            "{ const real = window.fetch; const gate = new Promise((go) => { window.giveRooms = go; }); window.fetch = async (u, o) => { if (!String(u).includes('/api/rooms')) return real(u, o); await gate; const r = await real(u, o); return window.flip ? Response.json((await r.json()).reverse()) : r; }; }");
        await ClickAsync(page, ".mini-room button");
        await page.WaitForAsync("document.querySelector('.mini-rooms p')", "받는 중");
        await page.EvalAsync("giveRooms()");
        await page.WaitForAsync($"document.activeElement.dataset.room === '{room.Id}'", "목록이 옴");
        var order = await page.EvalAsync<string>($"{Items}.map(b => b.dataset.room).join()");
        await page.EvalAsync("window.flip = true"); // 다음 목록은 차례가 뒤집혀 온다
        try
        {
            Hub.Send(other.Id, "approve please");
            await page.WaitForAsync($"document.querySelector('.mini-rooms [data-room=\"{other.Id}\"]').textContent.includes('승인 기다림')", "기다림이 목록에", ChatPage.TurnWait);
            Assert.Equal(order, await page.EvalAsync<string>($"{Items}.map(b => b.dataset.room).join()"));
        }
        finally { Hub.Stop(other.Id); }
        page.AssertNoErrors();
    }

    private static async Task GoAsync(ChatPage page, Room room)
    {
        await page.EvalAsync($"(() => {{ history.pushState(null, '', '/Room/{room.Id}?view=mini'); dispatchEvent(new PopStateEvent('popstate')); }})()");
        await page.WaitForAsync($"document.querySelector('.hdr-title').textContent === {System.Text.Json.JsonSerializer.Serialize(room.Title)}", "방 옮김");
    }

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name + ".png"));
    }

    /// <summary>데스크톱 창 흉내: 보낸 말을 window.sent에 모으고, window.tell로 창이 하는 말을 보낸다.</summary>
    private const string Host = "window.sent = []; window.chrome = { webview: { postMessage: (m) => sent.push(JSON.stringify(m)), addEventListener: (_, f) => { window.tell = (data) => f({ data }); } } };";
    private const string Items = "[...document.querySelectorAll('.mini-rooms > button')]";

    private Task<ChatPage> OpenHostedAsync(Room room, int width = 364, int height = 491) =>
        browser.OpenAsync(app.NewUrl($"/Room/{room.Id}?view=mini"), width, height, ".hdr-title", Host);

    [ReactFact]
    public async Task Desktop_PinsPicksAndOpensMain()
    {
        var room = app.Room("지금 방");
        var other = app.Room("고정할 방");
        await using var page = await OpenHostedAsync(room);
        await page.EvalAsync("window.same = true");
        Assert.DoesNotContain("자동", await page.EvalAsync<string>("document.querySelector('.hdr-sub').textContent")); // 듣기 전에는 말하지 않는다
        await page.EvalAsync("['x', null, { type: 'pinned' }, { type: 'pinned', roomId: 3 }].forEach(tell)"); // 모양이 틀린 말
        Assert.DoesNotContain("자동", await page.EvalAsync<string>("document.querySelector('.hdr-sub').textContent"));
        await page.EvalAsync("tell({ type: 'pinned', roomId: null })");
        await page.WaitForAsync("document.querySelector('.hdr-sub').textContent.endsWith('자동')", "자동");

        await ClickAsync(page, ".mini-open");
        Assert.Equal("""{"type":"open-main"}""", await page.EvalAsync<string>("sent.join()"));
        await ClickAsync(page, ".mini-room button");
        await page.WaitForAsync($"document.activeElement === {Items}[0] && {Items}[0].ariaChecked === 'true' && {Items}[0].textContent.includes('자동') && document.querySelector('.mini-rooms [data-room=\"{other.Id}\"]')", "자동에 초점");
        await page.EvalAsync($"document.querySelector('.mini-rooms [data-room=\"{other.Id}\"]').click()");
        await page.WaitForAsync($"!document.querySelector('.mini-rooms') && document.querySelector('.hdr-title').textContent === '고정할 방' && document.activeElement.matches('#text')", "옮기고 입력칸으로");
        Assert.Equal($$"""{"type":"pin-room","roomId":"{{other.Id}}"}""", await page.EvalAsync<string>("sent.at(-1)"));
        await page.EvalAsync($"tell({{ type: 'pinned', roomId: '{other.Id}' }})");
        await page.WaitForAsync("document.querySelector('.hdr-sub').textContent.endsWith('고정')", "고정");
        Assert.True(await page.EvalAsync<bool>("window.same === true && location.search === '?view=mini'")); // 다시 읽지 않았다

        await ClickAsync(page, ".mini-room button");
        await page.WaitForAsync($"document.activeElement.dataset.room === '{other.Id}' && document.activeElement.ariaChecked === 'true'", "고정한 방에 초점");
        await page.EvalAsync($"{Items}[0].click()");
        Assert.Equal("""{"type":"pin-room","roomId":null}""", await page.EvalAsync<string>("sent.at(-1)"));
        await page.WaitForAsync("document.activeElement.matches('.mini-room button')", "자동은 창이 옮긴다");
        page.AssertNoErrors();
    }

    /// <summary>브라우저에서 바로 연 미니 주소: 고정이 없고, 큰 창 단추는 화면을 옮긴다.</summary>
    [ReactFact]
    public async Task Browser_MovesOnly()
    {
        var room = app.Room("브라우저 방");
        var other = app.Room("옮길 방");
        await using var page = await OpenAsync(room);
        await ClickAsync(page, ".mini-room button");
        await page.WaitForAsync($"document.activeElement.dataset.room === '{room.Id}'", "지금 방에 초점");
        Assert.False(await page.EvalAsync<bool>("document.querySelector('.mini-rooms').textContent.includes('자동')"));
        await page.EvalAsync($"document.querySelector('.mini-rooms [data-room=\"{other.Id}\"]').click()");
        await page.WaitForAsync($"location.href.endsWith('/{other.Id}?view=mini')", "옮김");
        await page.EvalAsync("setTimeout(() => document.querySelector('.mini-open').click())");
        await page.WaitForAsync($"location.pathname + location.search === '/Room/{other.Id}' && document.querySelector('.sidebar')", "큰 화면");
        page.AssertNoErrors();
    }

    /// <summary>방이 많고 이름이 길어도 목록이 창 안에 있고, 키보드로 고르고 닫는다. 연 사이 답이 와도 차례와 초점이 그대로다.</summary>
    [ReactTheory]
    [InlineData(364, 491)]
    [InlineData(284, 251)]
    public async Task RoomPick_FitsAndTakesKeys(int width, int height)
    {
        var rooms = Enumerable.Range(1, 30).Select(i => CommandRoom($"{i}번째 방인데 이름이 창보다 훨씬 길어서 한 줄에 다 들어가지 않아요")).ToList();
        var room = CommandRoom("보는 방");
        await using var page = await OpenHostedAsync(room, width, height);
        await page.EvalAsync("tell({ type: 'pinned', roomId: null })");
        await page.EvalAsync("document.querySelector('.mini-room button').focus()");
        await page.PressEnterAsync();
        await page.WaitForAsync($"{Items}.length > 30 && document.activeElement === {Items}[0]", "폄");
        Assert.Equal("", await page.EvalAsync<string>("(() => { const r = document.querySelector('.mini-rooms').getBoundingClientRect(); return r.left >= 0 && r.top >= 0 && r.right <= innerWidth && r.bottom <= innerHeight ? '' : JSON.stringify(r); })()"));
        Assert.True(await page.EvalAsync<bool>("(l => l.scrollWidth <= l.clientWidth)(document.querySelector('.mini-rooms'))"), "옆으로 넘치지 않는다");
        const string key = "((k) => document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true })))";
        await page.EvalAsync(key + "('ArrowDown')");
        var second = await page.EvalAsync<string>("document.activeElement.dataset.room");
        var order = await page.EvalAsync<string>($"{Items}.map(b => b.dataset.room).join()");
        try
        {
            Hub.Send(rooms[0].Id, "approve please");
            await page.WaitForAsync($"document.querySelector('.mini-rooms [data-room=\"{rooms[0].Id}\"]').textContent.includes('승인 기다림')", "기다림이 목록에", ChatPage.TurnWait);
            Assert.Equal(order, await page.EvalAsync<string>($"{Items}.map(b => b.dataset.room).join()"));
            Assert.Equal(second, await page.EvalAsync<string>("document.activeElement.dataset.room"));
            await ShotAsync(page, $"mini-pick-{width}");
            await page.EvalAsync("document.documentElement.classList.add('company')");
            Assert.Equal("0px", await page.EvalAsync<string>("getComputedStyle(document.querySelector('.mini-rooms .av')).fontSize"));
            await page.EvalAsync("document.documentElement.classList.remove('company')");
            await page.EvalAsync(key + "('End')");
            await page.WaitForAsync($"document.activeElement === {Items}.at(-1) && (r => r.bottom <= innerHeight)(document.activeElement.getBoundingClientRect())", "맨 끝이 보임");
            await page.EvalAsync(key + "('ArrowDown')");
            Assert.True(await page.EvalAsync<bool>($"document.activeElement === {Items}[0]"));
            await page.PressEscapeAsync();
            await page.WaitForAsync("!document.querySelector('.mini-rooms') && document.activeElement.matches('.mini-room button')", "Esc");
            await ClickAsync(page, ".mini-room button");
            await page.WaitForAsync("document.querySelector('.mini-rooms')", "다시 폄");
            await page.MouseAsync("mousePressed", width / 2, height - 20);
            await page.WaitForAsync("!document.querySelector('.mini-rooms')", "바깥을 누름");
            await page.MouseAsync("mouseReleased", width / 2, height - 20);
            Assert.Equal("[]", await page.EvalAsync<string>("JSON.stringify(sent)"));
        }
        finally { Hub.Stop(rooms[0].Id); }
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task FileInChat_SaysToUseMainWindow()
    {
        File.WriteAllText(Path.Combine(app.Dir, "ws", "f.txt"), "x");
        await using var page = await OpenAsync(app.Room("파일", ChatApp.Conductor("`f.txt`를 보세요", 0)));
        await page.WaitForAsync("document.querySelector('.file-ref')", "파일 표시");
        await ClickAsync(page, ".file-ref");
        await page.WaitForAsync("document.querySelector('.mini-file')?.textContent.includes('f.txt')", "안내");
        page.AssertNoErrors();
    }
}
