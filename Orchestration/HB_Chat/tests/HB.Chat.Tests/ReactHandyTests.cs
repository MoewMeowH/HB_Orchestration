using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>명령 창(Ctrl+K)과 곁칸 두 칸을 실제 브라우저로. 배치는 브라우저에 남으므로 다른 시험과 브라우저를 나눠 쓰지 않는다.</summary>
public sealed class ReactHandyTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Picked = "document.querySelector('.palette [aria-selected=true]')?.dataset.key";
    private const string Shown = "[...document.querySelectorAll('.dock-panel:not([hidden])')].sort((a, b) => a.getBoundingClientRect().top - b.getBoundingClientRect().top).map(p => p.id.slice(6)).join()";

    private Room CommandRoom(string title) => app.Store.Create("ws", PermissionLevel.Command, "opus", title);
    private Task<ChatPage> OpenAsync(string path, int width = 1440, int height = 900) => browser.OpenAsync(app.NewUrl(path), width, height, ".hdr-title");
    private static Task ClickAsync(ChatPage page, string selector) => ReactScreenTests.ClickAsync(page, selector);
    private static Task TypeAsync(ChatPage page, string text) => ReactScreenTests.TypeAsync(page, ".palette-text", text);

    private static Task KeyAsync(ChatPage page, string key, string more = "") =>
        page.EvalAsync($"document.activeElement.dispatchEvent(new KeyboardEvent('keydown', {{ key: '{key}', bubbles: true, cancelable: true{more} }}))");
    private static Task CtrlKAsync(ChatPage page) => KeyAsync(page, "k", ", code: 'KeyK', ctrlKey: true");

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "dark", "light" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
        await page.EvalAsync("document.documentElement.dataset.theme = 'dark'");
    }

    private static async Task<(double X, double Y)> MiddleAsync(ChatPage page, string selector)
    {
        var at = await page.EvalAsync($"(() => {{ const r = document.querySelector({ReactScreenTests.Js(selector)}).getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})()");
        return ((double)at![0]!, (double)at[1]!);
    }

    private static async Task DragAsync(ChatPage page, string from, string to)
    {
        var (x, y) = await MiddleAsync(page, from);
        var (tx, ty) = await MiddleAsync(page, to);
        await page.MouseAsync("mousePressed", x, y);
        for (var i = 1; i <= 5; i++) await page.MouseAsync("mouseMoved", x + (tx - x) * i / 5, y + (ty - y) * i / 5);
        await page.MouseAsync("mouseMoved", tx, ty + 1);
        await page.MouseAsync("mouseReleased", tx, ty + 1);
    }

    [ReactFact]
    public async Task Palette_GoesToRoom_AndRunsCommands()
    {
        var here = CommandRoom("지금 방");
        var plan = CommandRoom("Plan 정리");
        var other = CommandRoom("다른 plan");
        await using var page = await OpenAsync("/Room/" + here.Id);
        await page.WaitForAsync($"document.querySelector('[data-room=\"{plan.Id}\"]')", "목록");
        await page.EvalAsync("document.querySelector('#text').focus()");
        await CtrlKAsync(page);
        await page.WaitForAsync("document.activeElement.matches('.palette-text')", "열림");
        Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('.palette [data-key=\"{here.Id}\"]')")); // 지금 방은 갈 곳이 아니다
        await page.PressEscapeAsync();
        await page.WaitForAsync("!document.querySelector('.palette') && document.activeElement.matches('#text')", "Esc로 닫고 초점은 있던 자리로");
        await CtrlKAsync(page);
        await CtrlKAsync(page);
        await page.WaitForAsync("!document.querySelector('.palette') && document.activeElement.matches('#text')", "다시 누르면 닫힘");

        // 이름 앞이 맞는 방이 먼저. 보는 사이 다른 방이 맨 위로 올라와도 고른 방으로 간다
        await CtrlKAsync(page);
        await TypeAsync(page, "PLAN");
        await page.WaitForAsync($"{Picked} === '{plan.Id}' && document.querySelectorAll('.palette [data-key=\"{other.Id}\"]').length === 1", "앞이 맞는 방 먼저");
        app.Services.GetRequiredService<RoomHub>().Send(other.Id, "hi");
        await page.WaitForAsync($"document.querySelector('.rooms [data-room]').dataset.room === '{other.Id}'", "목록 맨 위로", ChatPage.TurnWait);
        await KeyAsync(page, "ArrowDown");
        await page.WaitForAsync($"{Picked} === '{other.Id}'", "↓");
        await KeyAsync(page, "ArrowUp");
        await KeyAsync(page, "Enter", ", isComposing: true"); // 한글 조합을 끝내는 Enter
        Assert.True(await page.EvalAsync<bool>("!!document.querySelector('.palette')"));
        await ShotAsync(page, "palette");
        await KeyAsync(page, "Enter");
        await page.WaitForAsync($"location.pathname === '/Room/{plan.Id}' && document.querySelector('.hdr-title').textContent.includes('Plan 정리') && document.activeElement.matches('#text')", "그 방의 입력칸으로");

        // 누르고 있던 Enter가 옮겨 간 방의 초안을 보내지 않는다
        await ReactScreenTests.TypeAsync(page, "#text", "쓰던 글");
        await CtrlKAsync(page);
        await TypeAsync(page, "지금 방");
        await page.WaitForAsync($"{Picked} === '{here.Id}'", "지금 방");
        await KeyAsync(page, "Enter");
        await page.WaitForAsync($"location.pathname === '/Room/{here.Id}' && document.activeElement.matches('#text')", "옮김");
        await ReactScreenTests.TypeAsync(page, "#text", "보내면 안 되는 글");
        await KeyAsync(page, "Enter", ", repeat: true");
        await page.EvalAsync("dispatchEvent(new KeyboardEvent('keyup', { key: 'Enter' }))");
        await Task.Delay(300);
        Assert.Equal("보내면 안 되는 글", await page.EvalAsync<string>("document.querySelector('#text').value"));
        await page.EvalAsync($"document.querySelector('.rooms [data-room=\"{plan.Id}\"]').click()");
        await page.WaitForAsync($"location.pathname === '/Room/{plan.Id}' && document.querySelector('#text')", "돌아옴");

        // 창을 연 사이 다른 창에서 고정하면, "이 방 고정"이 해제로 뒤집히지 않는다
        await CtrlKAsync(page);
        await TypeAsync(page, "이 방 고정");
        await page.WaitForAsync($"{Picked} === 'pin'", "고정 명령");
        app.Store.Update(plan.Id, r => r with { Pinned = true });
        app.Services.GetRequiredService<RoomHub>().Touch(plan.Id);
        await page.WaitForAsync("document.querySelector('.pins')", "다른 창에서 고정");
        await KeyAsync(page, "Enter");
        await Task.Delay(300);
        Assert.True(app.Store.Get(plan.Id)!.Pinned);
        app.Store.Update(plan.Id, r => r with { Pinned = false });
        app.Services.GetRequiredService<RoomHub>().Touch(plan.Id);
        await page.WaitForAsync("!document.querySelector('.pins')", "해제");

        // 명령: 고정, 곁칸 탭, 페이지
        async Task RunAsync(string text, string key)
        {
            await page.WaitForAsync("!document.querySelector('.palette')", "앞 명령 창이 닫힘"); // 닫히는 중에 누르면 옛 창에 친다
            await CtrlKAsync(page);
            await page.WaitForAsync("document.querySelector('.palette')", text);
            await TypeAsync(page, text);
            await page.WaitForAsync($"{Picked} === '{key}'", text);
            await KeyAsync(page, "Enter");
        }
        await RunAsync("이 방 고정", "pin");
        await page.WaitForAsync($"document.querySelector('.pins [data-room=\"{plan.Id}\"]')", "고정됨");
        await RunAsync("문서", "tab-docs");
        await page.WaitForAsync("document.activeElement.matches('[data-tab=docs][aria-selected=true]')", "탭이 열리고 초점은 그 아이콘에");
        await RunAsync("이 방에서 찾기", "find");
        await page.WaitForAsync("document.activeElement.closest('.find')", "찾기 줄");
        await RunAsync("없는 이름 zzz", "search");
        await page.WaitForAsync("document.activeElement.matches('.search') && document.activeElement.value === '없는 이름 zzz'", "방 목록의 검색으로");
        await RunAsync("휴지통", "trash");
        await page.WaitForAsync("location.search === '?trash=1' && document.activeElement.matches('.page')", "휴지통");

        // 좁은 창: 목록이 숨어 있어도 펴서 검색으로 간다
        await using var narrow = await OpenAsync("/Room/" + here.Id, 700);
        await CtrlKAsync(narrow);
        await narrow.WaitForAsync("document.querySelector('.palette [data-key=settings]')", "글을 치기 전에도 명령이 보임");
        await ShotAsync(narrow, "palette-narrow");
        await TypeAsync(narrow, "plan");
        await narrow.WaitForAsync("document.querySelector('.palette [data-key=search]')", "대화 찾기 줄");
        await KeyAsync(narrow, "ArrowUp"); // 맨 위에서 위는 맨 아래
        await narrow.WaitForAsync($"{Picked} === 'search'", "↑");
        await KeyAsync(narrow, "Enter");
        await narrow.WaitForAsync("document.activeElement.matches('.search') && document.querySelector('.search').getBoundingClientRect().left >= 0", "펴진 목록의 검색 칸");
        await ReactScreenTests.TypeAsync(narrow, ".search", "");
        await narrow.WaitForAsync("document.querySelector('.pins')", "고정 묶음");
        await ShotAsync(narrow, "pins-narrow");
        narrow.AssertNoErrors();
        page.AssertNoErrors();
    }

    /// <summary>터미널에 초점이 있으면 셸에 넘기고, 미니 창에서는 방만 보이고 미니 모양을 지킨다.</summary>
    [ReactFact]
    public async Task Palette_LeavesTerminal_AndMiniHasRoomsOnly()
    {
        var room = CommandRoom("터미널 방");
        var other = CommandRoom("옮길 방");
        await using var page = await OpenAsync("/Room/" + room.Id);
        await page.EvalAsync("(() => { const e = document.createElement('div'); e.className = 'term-host'; e.tabIndex = 0; document.body.append(e); e.focus(); })()");
        await CtrlKAsync(page);
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.palette')"));

        await using var mini = await OpenAsync($"/Room/{room.Id}?view=mini", 364, 491);
        await CtrlKAsync(mini);
        await mini.WaitForAsync($"document.querySelector('.palette [data-key=\"{other.Id}\"]')", "방");
        await TypeAsync(mini, "옮길");
        await ShotAsync(mini, "palette-mini");
        Assert.Equal("방", await mini.EvalAsync<string>("[...document.querySelectorAll('.palette-head')].map(e => e.textContent).join()"));
        Assert.True(await mini.EvalAsync<bool>("(r => r.left >= 0 && r.right <= innerWidth && r.bottom <= innerHeight)(document.querySelector('.palette').getBoundingClientRect())"));
        await KeyAsync(mini, "Enter");
        await mini.WaitForAsync($"location.pathname + location.search === '/Room/{other.Id}?view=mini'", "미니 창 그대로");
        page.AssertNoErrors();
        mini.AssertNoErrors();
    }

    /// <summary>두 칸으로 나누고, 끌어서 옮기고, 높이를 바꾼다. 옮겨도 터미널은 새로 붙지 않고, 다시 열면 그대로다.</summary>
    [ReactFact]
    public async Task Split_DragTab_ResizeAndRemember()
    {
        var room = CommandRoom("두 칸");
        await using var page = await OpenAsync("/Room/" + room.Id);
        try
        {
            await ReactScreenTests.TabAsync(page, "changes");
            await ClickAsync(page, ".split-btn");
            await page.WaitForAsync($"{Shown} === 'changes,steps'", "아래는 진행 단계로 시작");
            Assert.Equal("2|true", await page.EvalAsync<string>("document.querySelectorAll('.dock-rail [aria-selected=true]').length + '|' + document.querySelector('.split-btn').ariaPressed"));

            var terminals = app.Services.GetRequiredService<Terminals>();
            Assert.Null(terminals.OpenShell(room.Id, "cmd", Path.Combine(app.Dir, "ws"), out var shell));
            await ReactScreenTests.TabAsync(page, "term");
            await page.WaitForAsync($"{Shown} === 'changes,term' && document.querySelector('.xterm')", "터미널은 아래 칸에", ChatPage.TurnWait);
            await page.EvalAsync("document.querySelector('.xterm').mark = 1");
            await ShotAsync(page, "split");

            // 아이콘을 위 칸 본문에 놓는다
            await DragAsync(page, "[data-tab=term]", "#panel-changes");
            await page.WaitForAsync($"{Shown} === 'term,steps' && !document.querySelector('.dragging')", "터미널이 위로, 아래는 전에 보던 탭");
            Assert.True(await page.EvalAsync<bool>("document.querySelector('.xterm').mark === 1"));
            // 칸 제목을 아래 아이콘 묶음에 놓는다
            await DragAsync(page, ".dock-title", "[data-tab=info]");
            await page.WaitForAsync($"{Shown} === 'changes,term'", "제목을 끌어 다시 아래로");
            // 같은 칸에 놓으면 그대로
            await DragAsync(page, "[data-tab=info]", "[data-tab=steps]");
            await page.WaitForAsync("!document.querySelector('.dragging')", "끌기 끝");
            Assert.Equal("changes,term", await page.EvalAsync<string>(Shown));

            // 경계선: 끄는 동안은 선만, 놓으면 높이가 바뀐다
            const string height = "document.querySelector('#panel-changes').offsetHeight";
            var before = await page.EvalAsync<int>(height);
            var (x, y) = await MiddleAsync(page, ".dock-line");
            await page.MouseAsync("mousePressed", x, y);
            await page.MouseAsync("mouseMoved", x, y + 100);
            Assert.Equal(before, await page.EvalAsync<int>(height));
            var (_, line) = await MiddleAsync(page, ".dock-line");
            Assert.InRange(line, y + 95, y + 105);
            await page.MouseAsync("mouseReleased", x, y + 100);
            await page.WaitForAsync($"Math.abs({height} - {before} - 100) < 8", "놓은 자리로");
            await page.EvalAsync("document.querySelector('.dock-line').focus()");
            await KeyAsync(page, "End");
            await page.WaitForAsync("document.querySelector('.dock-line').ariaValueNow === '80'", "End");
            await KeyAsync(page, "ArrowDown");
            await KeyAsync(page, "ArrowUp");
            await page.WaitForAsync("document.querySelector('.dock-line').ariaValueNow === '75'", "↑");

            // 다시 열어도 · 창이 작아졌다 커져도 그대로
            await using var again = await OpenAsync("/Room/" + room.Id);
            await again.WaitForAsync($"{Shown} === 'changes,term' && document.querySelector('.dock-line').ariaValueNow === '75'", "기억한 배치");
            await again.ResizeAsync(1200, 900);
            await again.WaitForAsync($"{Shown} === 'term' && document.querySelector('.split-btn').disabled", "작으면 한 칸");
            await ShotAsync(again, "split-narrow");
            await again.ResizeAsync(1440, 900);
            await again.WaitForAsync($"{Shown} === 'changes,term'", "커지면 다시 두 칸");

            // 끌다가 곁칸 밖으로 나가면 놓을 칸 표시가 사라진다
            var (tx, ty) = await MiddleAsync(page, "[data-tab=term]");
            var (cx, cy) = await MiddleAsync(page, "#panel-changes");
            await page.MouseAsync("mousePressed", tx, ty);
            foreach (var x2 in new[] { tx - 10, cx, cx + 1 }) await page.MouseAsync("mouseMoved", x2, cy);
            await page.WaitForAsync("document.querySelector('.dock-panel.drop')", "놓을 칸");
            foreach (var x2 in new[] { 700.0, 690 }) await page.MouseAsync("mouseMoved", x2, cy);
            await page.WaitForAsync("!document.querySelector('.drop')", "밖으로 나감");
            await page.MouseAsync("mouseReleased", 690, cy);
            await page.WaitForAsync("!document.querySelector('.dragging')", "끌기 끝");
            Assert.Equal("changes,term", await page.EvalAsync<string>(Shown));

            // 아래 칸에 브라우저 탭만 남긴 배치로, 그 탭이 없는 읽기 방을 열어도 두 칸이다
            var kept = await page.EvalAsync<string>("localStorage.getItem('hbchat.movedTabs')");
            await page.EvalAsync("localStorage.setItem('hbchat.movedTabs', JSON.stringify(['steps', 'todos', 'term', 'mcp', 'info']))");
            await using (var read = await OpenAsync("/Room/" + app.Room("읽기 방").Id))
            {
                await read.WaitForAsync($"{Shown} === 'changes,term'", "처음 자리로 두 칸");
                Assert.False(await read.EvalAsync<bool>("!!document.querySelector('[data-tab=browser]')"));
                read.AssertNoErrors();
            }
            await page.EvalAsync($"localStorage.setItem('hbchat.movedTabs', {ReactScreenTests.Js(kept)})");

            // 보이는 탭을 다시 누르면 곁칸이 접힌다
            await ClickAsync(page, "[data-tab=changes]");
            await page.WaitForAsync("document.querySelector('.dock-host').hidden", "접힘");
            await ClickAsync(page, "[data-tab=changes]");
            await page.WaitForAsync($"{Shown} === 'changes,term'", "펴짐");
            await ClickAsync(page, ".split-btn");
            await page.WaitForAsync($"{Shown} === 'changes'", "한 칸");
            Assert.Null(terminals.Stop(room.Id, shell!.Id, "시험"));
            page.AssertNoErrors();
            again.AssertNoErrors();
        }
        finally { await page.EvalAsync("localStorage.clear()"); }
    }
}
