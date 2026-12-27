using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>우클릭 메뉴를 실제 브라우저의 진짜 마우스로: 네 자리(방 · 폴더 제목 · 파일 이름 · 말풍선)의 항목과 브라우저 메뉴가 남는 곳. "열기"는 가짜라 창이 뜨지 않는다.</summary>
public sealed class ReactMenuTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Menu = "document.querySelector('.ctx-menu:popover-open')";
    private const string RoomItems = "작업 폴더 열기|터미널 열기|폴더 경로 복사|-|고정|이름 바꾸기|방 복제 (갈래)|Markdown 내보내기|-|휴지통으로";
    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();
    private string Ws => Path.Combine(app.Dir, "ws");

    private static string Row(Room r) => $".rooms [data-room=\"{r.Id}\"]";

    /// <summary>화면을 열고 브라우저가 할 일(내 메뉴를 막지 않은 우클릭 · 복사 · 확인 · 알림)을 적어 둔다.</summary>
    private async Task<ChatPage> OpenAsync(string path, int width = 1440, int height = 900)
    {
        var page = await browser.OpenAsync(app.NewUrl(path), width, height, ".hdr-title");
        await page.EvalAsync("""
            (() => {
              window.native = 0; addEventListener('contextmenu', e => { if (!e.defaultPrevented) native++; });
              window.copied = []; navigator.clipboard.writeText = async t => { copied.push(t); };
              addEventListener('copy', () => copied.push(getSelection().toString()));
              window.asked = []; window.confirm = t => { asked.push(t); return true; };
              window.told = []; window.alert = t => { told.push(t); };
            })()
            """);
        return page;
    }

    private static async Task<(double X, double Y)> MiddleAsync(ChatPage page, string selector)
    {
        var at = await page.EvalAsync($"(() => {{ const r = document.querySelector({Js(selector)}).getBoundingClientRect(); return [r.left + Math.min(r.width / 2, 40), r.top + r.height / 2]; }})()");
        return ((double)at![0]!, (double)at[1]!);
    }

    private static async Task RightAsync(ChatPage page, double x, double y, bool shift = false)
    {
        await page.MouseAsync("mousePressed", x, y, right: true, shift);
        await page.MouseAsync("mouseReleased", x, y, right: true, shift);
    }

    /// <summary>진짜 우클릭. 뜬 메뉴의 항목을 돌려준다. 앞의 메뉴가 누를 자리를 덮고 있을 수 있어 먼저 닫는다.</summary>
    private static async Task<string> MenuAsync(ChatPage page, string selector)
    {
        if (await page.EvalAsync<bool>("!!document.querySelector('.ctx-menu')")) await CloseAsync(page);
        var (x, y) = await MiddleAsync(page, selector);
        await RightAsync(page, x, y);
        await page.WaitForAsync(Menu, "메뉴: " + selector);
        return await ItemsAsync(page);
    }

    private static async Task CloseAsync(ChatPage page)
    {
        await page.PressEscapeAsync();
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "Esc로 닫힘");
    }

    private static async Task<string> ItemsAsync(ChatPage page) => await page.EvalAsync<string>($"[...{Menu}.children].map(e => e.matches('hr') ? '-' : e.textContent).join('|')");

    /// <summary>메뉴의 항목을 진짜로 누른다.</summary>
    private static async Task PickAsync(ChatPage page, string name)
    {
        var at = await page.EvalAsync($"(() => {{ const r = [...{Menu}.querySelectorAll('button')].find(b => b.textContent === {Js(name)}).getBoundingClientRect(); return [r.left + 10, r.top + r.height / 2]; }})()");
        await page.MouseAsync("mousePressed", (double)at![0]!, (double)at[1]!);
        await page.MouseAsync("mouseReleased", (double)at[0]!, (double)at[1]!);
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "누르면 닫힘: " + name);
    }

    /// <summary>우클릭해도 우리 메뉴가 뜨지 않고 브라우저 것이 남는다.</summary>
    private static async Task NativeAsync(ChatPage page, string selector, bool shift = false)
    {
        var before = await page.EvalAsync<int>("window.native");
        var (x, y) = await MiddleAsync(page, selector);
        await RightAsync(page, x, y, shift);
        await page.WaitForAsync($"window.native === {before + 1} && !document.querySelector('.ctx-menu')", "브라우저 메뉴: " + selector);
    }

    private async Task<Launcher.Call> OpenedAsync(string what)
    {
        for (var i = 0; i < 100; i++)
        {
            if (app.Opened.TryDequeue(out var call)) return call;
            await Task.Delay(50);
        }
        throw new TimeoutException(what + ": 열지 않음");
    }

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

    [ReactFact]
    public async Task Room_ItemsAndActions()
    {
        var here = app.Room("지금 방", ChatApp.User("안녕", 1));
        var room = app.Room("고칠 방", ChatApp.User("안녕", 1));
        var codex = app.Room("코덱스 방");
        app.Store.Update(codex.Id, r => r with { Engine = RoomEngines.Codex });
        var sub = app.Room("하위 방");
        app.Store.Update(sub.Id, r => r with { IsSub = true, Lead = here.Id });
        await using var page = await OpenAsync("/Room/" + here.Id);
        await page.WaitForAsync($"document.querySelector('{Row(sub)}')", "목록");

        Assert.Equal(RoomItems, await MenuAsync(page, Row(room)));
        await ShotAsync(page, "menu-room");
        Assert.Equal($"/Room/{here.Id}", await page.EvalAsync<string>("location.pathname")); // 우클릭으로 옮겨 가지 않는다
        await PickAsync(page, "작업 폴더 열기");
        Assert.Equal(Launcher.OpenFolder(Ws), await OpenedAsync("폴더"));
        await MenuAsync(page, Row(room));
        await PickAsync(page, "터미널 열기");
        Assert.Equal(Launcher.OpenTerminal(app.Terminal!, Ws), await OpenedAsync("터미널"));
        await MenuAsync(page, Row(room));
        await PickAsync(page, "폴더 경로 복사");
        await page.WaitForAsync($"copied.at(-1) === {Js(Ws)}", "경로 복사");
        await page.EvalAsync("HTMLAnchorElement.prototype.click = function () { window.saved = this.getAttribute('href') + this.hasAttribute('download'); }");
        await MenuAsync(page, Row(room));
        await PickAsync(page, "Markdown 내보내기");
        await page.WaitForAsync($"window.saved === '/Room/{room.Id}?handler=Exporttrue'", "내보내기");

        Assert.Equal(RoomItems.Replace("고정|", ""), await MenuAsync(page, Row(sub)));
        Assert.Equal(RoomItems.Replace("방 복제 (갈래)|", ""), await MenuAsync(page, Row(codex)));

        // 고정하면 "고정" 묶음이 생기고, 그 제목에는 메뉴가 없다
        await MenuAsync(page, Row(room));
        await PickAsync(page, "고정");
        await page.WaitForAsync($"document.querySelector('.pins [data-room=\"{room.Id}\"]')", "고정됨");
        await NativeAsync(page, ".pins .ws-head");
        Assert.Equal(RoomItems.Replace("고정", "고정 해제"), await MenuAsync(page, Row(room)));
        await PickAsync(page, "고정 해제");
        await page.WaitForAsync("!document.querySelector('.pins')", "해제");

        // 복제와 휴지통은 어느 방인지 보이고 먼저 묻는다
        await MenuAsync(page, Row(room));
        await PickAsync(page, "방 복제 (갈래)");
        await page.WaitForAsync($"!['/Room/{here.Id}', '/Room/{room.Id}'].includes(location.pathname)", "새 방으로");
        Assert.StartsWith("\"고칠 방\" 방의 대화를 이어받는 갈래 방을 만들까요?", await page.EvalAsync<string>("asked.at(-1)"));
        var fork = (await page.EvalAsync<string>("location.pathname"))[6..];
        await page.WaitForAsync($"document.querySelector('.rooms [data-room=\"{fork}\"]')", "목록에 새 방");
        await MenuAsync(page, Row(room));
        await PickAsync(page, "휴지통으로");
        await page.WaitForAsync($"!document.querySelector('{Row(room)}')", "목록에서 빠짐");
        Assert.StartsWith("\"고칠 방\" 방을 휴지통에 넣을까요?", await page.EvalAsync<string>("asked.at(-1)"));
        Assert.Equal($"/Room/{fork}", await page.EvalAsync<string>("location.pathname"));
        await MenuAsync(page, $".rooms [data-room=\"{fork}\"]");
        await PickAsync(page, "휴지통으로");
        await page.WaitForAsync("location.pathname === '/'", "보던 방이면 첫 화면으로");
        Assert.Equal("[]", await page.EvalAsync<string>("JSON.stringify(told)"));

        // 이 PC에 없는 것은 항목이 없고, 여러 방을 고르는 동안에는 메뉴가 없다
        await ClickAsync(page, ".list-tools .link");
        await NativeAsync(page, Row(codex));
        (app.Terminal, app.Rider) = (null, null);
        try
        {
            await using var bare = await OpenAsync("/Room/" + here.Id);
            await bare.WaitForAsync($"document.querySelector('{Row(sub)}')", "목록");
            Assert.Equal(RoomItems.Replace("터미널 열기|", ""), await MenuAsync(bare, Row(here)));
        }
        finally { (app.Terminal, app.Rider) = (@"C:\apps\wt.exe", @"C:\apps\rider64.exe"); }
        page.AssertNoErrors();
    }

    /// <summary>이름을 바꾸는 동안 다른 방이 위로 올라와도 쓰던 칸이 그대로고, 끝나면 새 차례로 보인다.</summary>
    [ReactFact]
    public async Task Room_RenamesInPlace_WhileListMoves()
    {
        var other = app.Room("다른 방");
        var room = app.Room("옛 이름");
        await using var page = await OpenAsync("/Room/" + other.Id);
        await page.WaitForAsync($"document.querySelector('{Row(room)}')", "목록");
        await MenuAsync(page, Row(room));
        await PickAsync(page, "이름 바꾸기");
        var input = $"{Row(room)} input";
        await page.WaitForAsync($"document.activeElement === document.querySelector('{input}') && document.activeElement.value === '옛 이름'", "그 줄이 입력칸으로");
        await TypeAsync(page, input, "새 이");
        await ShotAsync(page, "menu-rename");
        Hub.Send(other.Id, "say 1");
        await page.WaitForAsync("document.querySelector('.history')?.textContent.includes('say-1')", "다른 방이 답함", ChatPage.TurnWait);
        await Task.Delay(700); // 목록은 0.3초에 한 번 다시 받는다
        Assert.True(await page.EvalAsync<bool>($"document.activeElement === document.querySelector('{input}') && document.activeElement.value === '새 이'"));
        Assert.Equal("옛 이름", app.Store.Get(room.Id)!.Title);
        await TypeAsync(page, input, "새 이름");
        await page.EvalAsync($$"""
            window.names = [];
            new MutationObserver(() => { const n = document.querySelector('{{Row(room)}} .r-name'); if (n) names.push(n.textContent); }).observe(document.querySelector('.rooms'), { subtree: true, childList: true, characterData: true });
            """);
        await page.PressEnterAsync();
        await page.WaitForAsync($"document.querySelector('{Row(room)} .r-name')?.textContent === '새 이름'", "바뀐 이름");
        Assert.Equal("새 이름", app.Store.Get(room.Id)!.Title);
        Assert.False(await page.EvalAsync<bool>("names.includes('옛 이름')"), "저장한 뒤 옛 이름이 잠깐 보임");
        await page.WaitForAsync($"[...document.querySelectorAll('.rooms [data-room]')].findIndex(e => e.dataset.room === '{other.Id}') < [...document.querySelectorAll('.rooms [data-room]')].findIndex(e => e.dataset.room === '{room.Id}')", "새 차례");

        // Esc는 그만
        await MenuAsync(page, Row(room));
        await PickAsync(page, "이름 바꾸기");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{input}')", "입력칸");
        await TypeAsync(page, input, "버릴 이름");
        await page.PressEscapeAsync();
        await page.WaitForAsync($"document.querySelector('{Row(room)} .r-name')?.textContent === '새 이름'", "그대로");
        Assert.Equal("새 이름", app.Store.Get(room.Id)!.Title);

        // 메뉴를 띄워 둔 사이 차례가 바뀌었으면 바뀐 차례에서 고친다
        const string order = "[...document.querySelectorAll('.rooms [data-room]')].map(e => e.dataset.room).join()";
        await MenuAsync(page, Row(room));
        var was = await page.EvalAsync<string>(order);
        var newer = app.Room("그 사이 생긴 방");
        Hub.Send(newer.Id, "say 1");
        await page.WaitForAsync($"{order} !== {Js(was)} && {order}.startsWith('{newer.Id}')", "새 차례", ChatPage.TurnWait);
        await PickAsync(page, "이름 바꾸기");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{input}')", "입력칸");
        Assert.StartsWith(newer.Id, await page.EvalAsync<string>(order));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task FolderTitle_NewRoomThere_AndOpensRegisteredFolder()
    {
        var first = app.Room("첫 폴더 방");
        app.Store.Create("ToolWithCS", PermissionLevel.Read, "opus", "둘째 폴더 방");
        await using var page = await OpenAsync("/Room/" + first.Id);
        await page.WaitForAsync("document.querySelector('[data-ws=\"toolwithcs\"] .ws-head')", "폴더 묶음");
        var head = "[data-ws=\"toolwithcs\"] .ws-head";
        Assert.Equal("이 폴더로 새 방|-|폴더 열기|폴더 경로 복사", await MenuAsync(page, head));
        await PickAsync(page, "폴더 열기");
        Assert.Equal(Launcher.OpenFolder(Ws), await OpenedAsync("폴더"));
        await MenuAsync(page, head);
        await PickAsync(page, "이 폴더로 새 방");
        const string picked = "document.querySelector('[name=workspace]')?.value";
        await page.WaitForAsync($"location.pathname === '/' && {picked} === 'ToolWithCS'", "그 폴더가 골라진 새 방");

        // 새 방 화면이 이미 떠 있어도 다른 폴더로 바뀌고, 쓰던 이름은 남는다
        await TypeAsync(page, "[name=title]", "쓰던 이름");
        await MenuAsync(page, "[data-ws=\"ws\"] .ws-head");
        await PickAsync(page, "이 폴더로 새 방");
        await page.WaitForAsync($"{picked} === 'ws'", "다른 폴더로");
        Assert.Equal("쓰던 이름", await page.EvalAsync<string>("document.querySelector('[name=title]').value"));

        // 등록이 지워진 폴더면 다른 폴더를 고른 척하지 않고, 고를 때까지 만들지 않는다
        var gone = app.Room("등록이 지워진 폴더의 방");
        app.Store.Update(gone.Id, r => r with { Workspace = "gone" });
        await using var lost = await OpenAsync("/Room/" + first.Id);
        await lost.WaitForAsync("document.querySelector('[data-ws=\"gone\"] .ws-head')", "폴더 묶음");
        await MenuAsync(lost, "[data-ws=\"gone\"] .ws-head");
        await PickAsync(lost, "이 폴더로 새 방");
        await lost.WaitForAsync($"{picked} === ''", "골라진 폴더 없음");
        Assert.Contains("설정에 등록돼 있지 않아요", await lost.EvalAsync<string>("document.querySelector('.card-form').textContent"));
        await ShotAsync(lost, "menu-gone-folder");
        await ClickAsync(lost, ".card-form [type=submit]");
        Assert.False(await lost.EvalAsync<bool>("document.querySelector('.card-form').checkValidity()"));
        await lost.EvalAsync("(() => { const s = document.querySelector('[name=workspace]'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'ws'); s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        await lost.WaitForAsync($"{picked} === 'ws' && !document.querySelector('.card-form').textContent.includes('등록돼 있지 않아요')", "고르면 그대로");
        lost.AssertNoErrors();
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Bubble_ItemsBySpot()
    {
        Directory.CreateDirectory(Path.Combine(Ws, "src"));
        File.WriteAllText(Path.Combine(Ws, "src", "menu.cs"), string.Concat(Enumerable.Range(1, 40).Select(i => $"// {i}\n")));
        var room = app.Room("말풍선", ChatApp.User("물어본 말", 1), ChatApp.Conductor("고를 글이 있는 답.\n\n`src/menu.cs:12` 파일과 [웹 링크](https://example.com/a).\n\n끝 줄", 2));
        await using var page = await OpenAsync("/Room/" + room.Id);
        await page.WaitForAsync("document.querySelector('.file-ref')", "파일 표시");
        const string answer = ".history .msg.conductor .body > p";

        Assert.Equal("원문 복사|답장|옆에서 묻기|-|되돌리기", await MenuAsync(page, answer));
        await PickAsync(page, "원문 복사");
        await page.WaitForAsync("copied.at(-1)?.includes('`src/menu.cs:12`')", "원문");
        await MenuAsync(page, answer);
        await PickAsync(page, "답장");
        await page.WaitForAsync("document.querySelector('.island').textContent.includes('고를 글이 있는 답')", "답장");
        await NativeAsync(page, answer, shift: true);
        await NativeAsync(page, ".history .msg.conductor .body a[href^=http]");
        await NativeAsync(page, "#text");
        await NativeAsync(page, ".hdr-title");

        // 고른 글 — 그 말풍선 위에서만 항목이 생기고, 누르면 고른 것이 그대로 복사된다
        await page.EvalAsync($"(() => {{ const t = document.querySelector('{answer}').firstChild; getSelection().setBaseAndExtent(t, 0, t, 4); }})()");
        Assert.Equal("고른 글 복사|고른 글 인용|원문 복사|답장|옆에서 묻기|-|되돌리기", await MenuAsync(page, answer));
        await ShotAsync(page, "menu-picked");
        await PickAsync(page, "고른 글 복사");
        await page.WaitForAsync("copied.at(-1) === '고를 글'", "고른 글");
        // 옆에서 묻기 — 고른 글만, 없으면 그 말 전체를 인용해 옆 질문 칸을 연다
        const string quoted = "document.querySelector('.side-ask .tag')?.textContent", field = "document.activeElement === document.querySelector('.side-ask textarea')";
        await MenuAsync(page, answer);
        await PickAsync(page, "옆에서 묻기");
        await page.WaitForAsync($"{quoted} === '지휘자: 고를 글' && {field}", "고른 글로 묻기");
        await page.EvalAsync("getSelection().removeAllRanges()");
        await MenuAsync(page, answer);
        await PickAsync(page, "옆에서 묻기");
        await page.WaitForAsync($"{quoted}?.endsWith('끝 줄') && {field}", "말 전체로 묻기");

        // 파일 이름
        await page.EvalAsync("getSelection().removeAllRanges()");
        const string file = ".history .file-ref";
        Assert.Equal("곁칸에서 보기|Rider에서 열기 (12줄)|파일 위치 열기|-|경로 복사|입력칸에 넣기", await MenuAsync(page, file));
        await ShotAsync(page, "menu-file");
        await PickAsync(page, "Rider에서 열기 (12줄)");
        var path = Path.Combine(Ws, "src", "menu.cs");
        Assert.Equal(Launcher.OpenRider(app.Rider!, Ws, path, 12), await OpenedAsync("Rider"));
        await MenuAsync(page, file);
        await PickAsync(page, "파일 위치 열기");
        Assert.Equal(Launcher.ShowFile(path), await OpenedAsync("파일 위치"));
        await MenuAsync(page, file);
        await PickAsync(page, "경로 복사");
        await page.WaitForAsync("copied.at(-1) === 'src/menu.cs'", "경로");
        await MenuAsync(page, file);
        await PickAsync(page, "입력칸에 넣기");
        await page.WaitForAsync("document.querySelector('#text').value.includes('`src/menu.cs:12`')", "입력칸");
        await MenuAsync(page, file);
        await PickAsync(page, "곁칸에서 보기");
        await page.WaitForAsync("document.querySelector('#panel-docs .path')?.textContent.includes('src/menu.cs')", "곁칸");
        Assert.Equal("Rider에서 열기 (12줄)|파일 위치 열기|-|경로 복사|입력칸에 넣기", await MenuAsync(page, "#panel-docs .path"));

        // 그 사이 지운 파일은 까닭을 알린다
        await CloseAsync(page);
        Assert.True(await page.EvalAsync<bool>("!!document.querySelector('#panel-docs .path')")); // Esc는 메뉴만 닫는다
        page.AssertNoErrors(); // 아래의 거절(400)은 브라우저가 오류로 적는다
        File.Delete(path);
        await MenuAsync(page, file);
        await PickAsync(page, "파일 위치 열기");
        await page.WaitForAsync("told.at(-1)?.includes('작업 폴더에 없는 파일이에요')", "알림");
    }

    [ReactFact]
    public async Task Bubble_Undo_PressesItsButton()
    {
        var room = app.Store.Create("ws", PermissionLevel.Read, "opus", "되돌리기");
        Assert.Null(Hub.Send(room.Id, "edit menu-undo.txt=one"));
        for (var i = 0; Hub.IsBusy(room.Id) && i < 1200; i++) await Task.Delay(50);
        await using var page = await OpenAsync("/Room/" + room.Id);
        await page.WaitForAsync("document.querySelector('.msg .undo')", "단추");
        Assert.Equal("원문 복사|답장|옆에서 묻기|-|되돌리기", await MenuAsync(page, ".history .msg.conductor .body > p"));
        await PickAsync(page, "되돌리기");
        await page.WaitForAsync("document.querySelector('dialog.undo-box[open]')", "먼저 묻는 창");
        await page.PressEscapeAsync();

        // 메뉴를 띄워 둔 사이 새 답이 시작돼 단추가 사라졌으면 조용히 넘어가지 않는다
        await MenuAsync(page, ".history .msg.conductor .body > p");
        Hub.Send(room.Id, "say 1");
        await page.WaitForAsync("document.querySelector('.history').textContent.includes('say-1')", "새 답", ChatPage.TurnWait);
        await PickAsync(page, "되돌리기");
        await page.WaitForAsync("told.at(-1)?.includes('그 사이 대화가 바뀌어')", "알림");
        page.AssertNoErrors();
    }

    /// <summary>화면 끝에서는 안쪽으로 뜨고, 흐르는 답이 대화를 밀어도 열려 있고, 사람이 굴리거나 밖을 누르면 닫힌다.</summary>
    [ReactFact]
    public async Task Menu_StaysInWindow_SurvivesNewWords_ClosesOutside()
    {
        var room = app.Room("자리", [.. Enumerable.Range(1, 30).Select(i => ChatApp.Conductor($"답 {i}", i))]);
        for (var i = 0; i < 16; i++) app.Room($"채우는 방 {i}");
        await using var page = await OpenAsync("/Room/" + room.Id, 1000, 420);
        await page.WaitForAsync("document.querySelectorAll('.rooms [data-room]').length > 16 && document.querySelector('.history')?.textContent.includes('답 30')", "목록과 대화");
        const string inside = $"(r => r.left >= 0 && r.top >= 0 && r.right <= innerWidth && r.bottom <= innerHeight)({Menu}.getBoundingClientRect())";
        var low = await page.EvalAsync<string>("[...document.querySelectorAll('.rooms [data-room]')].findLast(e => { const r = e.getBoundingClientRect(), b = e.closest('.rooms').getBoundingClientRect(); return r.bottom <= b.bottom; }).dataset.room");
        await MenuAsync(page, $".rooms [data-room=\"{low}\"]");
        Assert.True(await page.EvalAsync<bool>(inside), "아래 끝");
        await ShotAsync(page, "menu-low");

        // 다른 곳을 우클릭하면 그 메뉴로 바뀐다 (둘이 되지 않는다)
        var last = await page.EvalAsync("(() => { const r = [...document.querySelectorAll('.history .msg.conductor .body > p')].at(-1).getBoundingClientRect(); return [r.right - 4, r.top + r.height / 2]; })()");
        await RightAsync(page, (double)last![0]!, (double)last[1]!);
        await page.WaitForAsync($"document.querySelectorAll('.ctx-menu').length === 1 && {Menu}?.textContent === '원문 복사답장옆에서 묻기'", "하나만");
        await page.EvalAsync("document.querySelector('.feed').scrollTop = 1e9");
        await page.WaitForAsync(Menu, "저절로 구른 것으로는 닫히지 않음");
        Hub.Send(room.Id, "say 5");
        await page.WaitForAsync("document.querySelector('.history').textContent.includes('say-5')", "새 말", ChatPage.TurnWait);
        Assert.True(await page.EvalAsync<bool>($"!!{Menu}"), "새 말이 와도 남음");
        const string wheel = $"{Menu}.lastElementChild.dispatchEvent(new WheelEvent('wheel', {{ deltaY: 40, bubbles: true }}))";
        await page.EvalAsync($"{Menu}.style.maxHeight = '40px'");
        await page.EvalAsync(wheel);
        await Task.Delay(200);
        Assert.True(await page.EvalAsync<bool>($"!!{Menu}"), "넘친 메뉴는 안에서 굴려 본다");
        await page.EvalAsync($"{Menu}.style.maxHeight = ''");
        await page.EvalAsync(wheel);
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "굴리면 닫힘");

        await page.WaitForAsync($"document.querySelector('.rooms [data-room]').dataset.room === '{room.Id}'", "맨 위로 올라온 줄");
        await MenuAsync(page, Row(room));
        var (x, y) = await MiddleAsync(page, ".hdr-title");
        await page.MouseAsync("mousePressed", x, y);
        await page.MouseAsync("mouseReleased", x, y);
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "밖을 누르면 닫힘");
        await MenuAsync(page, Row(room));
        await page.ResizeAsync(900, 420);
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "창 크기를 바꾸면 닫힘");
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Menu_ByKeyboard()
    {
        var room = app.Room("키보드", ChatApp.User("안녕", 1));
        await using var page = await OpenAsync("/Room/" + room.Id);
        await page.WaitForAsync($"document.querySelector('{Row(room)}')", "목록");
        await TabAsync(page, "docs");
        await page.EvalAsync($"document.querySelector('{Row(room)}').focus()");
        await page.PressMenuKeyAsync();
        const string at = "document.activeElement.textContent";
        await page.WaitForAsync($"{Menu} && {at} === '작업 폴더 열기'", "첫 항목에 초점");
        async Task KeyAsync(string key, string want)
        {
            await page.EvalAsync($"document.activeElement.dispatchEvent(new KeyboardEvent('keydown', {{ key: '{key}', bubbles: true, cancelable: true }}))");
            Assert.Equal(want, await page.EvalAsync<string>(at));
        }
        await KeyAsync("ArrowDown", "터미널 열기");
        await KeyAsync("ArrowUp", "작업 폴더 열기");
        await KeyAsync("ArrowUp", "휴지통으로");
        await KeyAsync("ArrowDown", "작업 폴더 열기");
        await KeyAsync("End", "휴지통으로");
        await KeyAsync("Home", "작업 폴더 열기");
        await page.PressEscapeAsync();
        await page.WaitForAsync($"!document.querySelector('.ctx-menu') && document.activeElement === document.querySelector('{Row(room)}')", "Esc로 닫고 초점은 있던 줄로");
        Assert.True(await page.EvalAsync<bool>("!!document.querySelector('#panel-docs:not([hidden])')")); // 곁칸은 그대로
        await page.PressMenuKeyAsync();
        await page.WaitForAsync($"{Menu} && {at} === '작업 폴더 열기'", "다시 열림");
        await page.PressEnterAsync();
        Assert.Equal(Launcher.OpenFolder(Ws), await OpenedAsync("Enter"));
        await page.PressMenuKeyAsync();
        await page.WaitForAsync(Menu, "다시 열림");
        await page.PressTabAsync();
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "Tab으로 닫힘");

        // 마우스로 열면 아무 항목도 골라져 있지 않다
        await MenuAsync(page, Row(room));
        Assert.True(await page.EvalAsync<bool>($"document.activeElement === {Menu}"));
        await KeyAsync("ArrowUp", "휴지통으로");
        page.AssertNoErrors();
    }

    /// <summary>항목에서 Enter를 길게 눌러도, 되풀이된 Enter가 옮겨 간 입력칸으로 들어가 쓰던 글을 보내지 않는다.</summary>
    [ReactFact]
    public async Task Menu_HeldEnter_DoesNotReachNextPlace()
    {
        File.WriteAllText(Path.Combine(Ws, "held.cs"), "x");
        var room = app.Room("길게", ChatApp.Conductor("`held.cs` 고침", 1));
        await using var page = await OpenAsync("/Room/" + room.Id);
        await page.WaitForAsync("document.querySelector('.file-ref')", "파일 표시");
        await TypeAsync(page, "#text", "보내면 안 되는 글");
        await page.EvalAsync("document.querySelector('.file-ref').focus()");
        await page.PressMenuKeyAsync();
        await page.WaitForAsync(Menu, "메뉴");
        await page.EvalAsync($"{Menu}.lastElementChild.focus()");
        await page.HoldEnterAsync();
        await page.WaitForAsync("document.activeElement.matches('#text')", "입력칸으로");
        await Task.Delay(300);
        Assert.Equal("보내면 안 되는 글\n\n`held.cs`", (await page.EvalAsync<string>("document.querySelector('#text').value")).Trim());
        await page.PressEnterAsync(); // 뗀 뒤 다시 누른 것은 보낸다
        await page.WaitForAsync("document.querySelector('#text').value === ''", "보냄");
        page.AssertNoErrors();
    }

    /// <summary>변경 · 문서 탭. 변경 목록의 경로는 저장소 루트 기준이라 작업 폴더 기준으로 바꿔 열고, 폴더 밖이거나 지운 파일은 열기가 없다.</summary>
    [ReactFact]
    public async Task SideTabs_FileMenus()
    {
        var repo = TestGit.Init(Path.Combine(app.Dir, "menu-repo"));
        var game = Path.Combine(repo, "Game");
        Directory.CreateDirectory(Path.Combine(game, "docs", "plans"));
        File.WriteAllText(Path.Combine(game, "gone.cs"), "x");
        File.WriteAllText(Path.Combine(game, "docs", "plans", "2026-01-02_메뉴.md"), "# 메뉴 계획\n\n글");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "first");
        var first = (await new WorktreeGit().InspectAsync(repo, default)).Repo!.Head;
        File.Delete(Path.Combine(game, "gone.cs"));
        File.WriteAllText(Path.Combine(game, "new.cs"), "x");
        File.WriteAllText(Path.Combine(repo, "outside.cs"), "x");
        File.WriteAllText(Path.Combine(game, "added.cs"), "x"); // 더한 뒤 지움 — 목록에는 "추가"로 보인다
        TestGit.Run(repo, "add", "Game/added.cs");
        File.Delete(Path.Combine(game, "added.cs"));
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", "곁칸 메뉴", shape: r => r with { Worktree = new WorktreeRef("g", game, null, "hbchat/g", first, repo, Path.Combine(repo, ".git")) });
        await using var page = await OpenAsync("/Room/" + room.Id);
        await TabAsync(page, "changes");
        await page.WaitForAsync("document.querySelector('[data-change=\"Game/new.cs\"]')", "변경 목록");
        const string open = "곁칸에서 보기|Rider에서 열기|파일 위치 열기|-|경로 복사|입력칸에 넣기";
        Assert.Equal("경로 복사|입력칸에 넣기", await MenuAsync(page, "[data-change=\"outside.cs\"]"));
        Assert.Equal("경로 복사|입력칸에 넣기", await MenuAsync(page, "[data-change=\"Game/gone.cs\"]"));
        Assert.Equal("경로 복사|입력칸에 넣기", await MenuAsync(page, "[data-change=\"Game/added.cs\"]"));
        Assert.Equal(open, await MenuAsync(page, "[data-change=\"Game/new.cs\"]"));
        await ShotAsync(page, "menu-change");
        await PickAsync(page, "파일 위치 열기");
        Assert.Equal(Launcher.ShowFile(Path.Combine(game, "new.cs")), await OpenedAsync("변경 파일"));
        await MenuAsync(page, "[data-change=\"Game/new.cs\"]");
        await PickAsync(page, "곁칸에서 보기");
        await page.WaitForAsync("document.querySelector('#panel-docs:not([hidden]) .path')?.textContent.includes('new.cs')", "문서 탭에서 보임");

        // diff를 보는 동안의 제목 경로에도 같은 메뉴
        await TabAsync(page, "changes");
        await ClickAsync(page, "[data-change=\"Game/new.cs\"]");
        await page.WaitForAsync("document.querySelector('.diff-view .path')", "diff");
        Assert.Equal(open, await MenuAsync(page, ".diff-view .path"));
        await PickAsync(page, "Rider에서 열기");
        Assert.Equal(Launcher.OpenRider(app.Rider!, game, Path.Combine(game, "new.cs"), null), await OpenedAsync("diff의 파일"));
        await TabAsync(page, "docs");

        await ClickAsync(page, "#panel-docs .btn", "← 목록");
        await page.WaitForAsync("document.querySelector('#panel-docs [data-doc]')", "문서 목록");
        const string doc = "#panel-docs [data-doc$=\"2026-01-02_메뉴.md\"]";
        Assert.Equal(open, await MenuAsync(page, doc));
        await PickAsync(page, "Rider에서 열기");
        Assert.Equal(Launcher.OpenRider(app.Rider!, game, Path.Combine(game, "docs", "plans", "2026-01-02_메뉴.md"), null), await OpenedAsync("문서"));
        await MenuAsync(page, doc);
        await PickAsync(page, "곁칸에서 보기");
        await page.WaitForAsync("document.querySelector('#panel-docs').textContent.includes('메뉴 계획') && document.querySelector('#panel-docs .path')", "문서");
        Assert.Equal(open.Replace("곁칸에서 보기|", ""), await MenuAsync(page, "#panel-docs .path"));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task MiniWindow_BubbleAndFile()
    {
        Directory.CreateDirectory(Path.Combine(Ws, "src"));
        File.WriteAllText(Path.Combine(Ws, "src", "mini.cs"), "x");
        var room = app.Room("미니", ChatApp.Conductor("`src/mini.cs` 고침", 1));
        await using var page = await OpenAsync($"/Room/{room.Id}?view=mini", 284, 251);
        await page.WaitForAsync("document.querySelector('.file-ref')", "파일 표시");
        Assert.Equal("Rider에서 열기|파일 위치 열기|-|경로 복사|입력칸에 넣기", await MenuAsync(page, ".file-ref")); // 미니 창에는 곁칸이 없다
        Assert.True(await page.EvalAsync<bool>($"(r => r.left >= 0 && r.top >= 0 && r.right <= innerWidth && r.bottom <= innerHeight)({Menu}.getBoundingClientRect())"));
        await ShotAsync(page, "menu-mini");
        await PickAsync(page, "입력칸에 넣기");
        await page.WaitForAsync("document.querySelector('#text').value.includes('`src/mini.cs`')", "입력칸");
        page.AssertNoErrors();
    }
}
