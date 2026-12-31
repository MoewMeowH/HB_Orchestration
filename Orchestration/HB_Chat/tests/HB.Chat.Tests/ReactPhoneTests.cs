using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>폰 입구로 연 화면 — 폰에서 되는 일은 끝까지 되고, 막힌 기능은 보이지 않는다.</summary>
public sealed class ReactPhoneTests(RemoteScreen screen) : IClassFixture<RemoteScreen>
{
    private const string List = ".sidebar";
    private ChatApp App => screen.Remote.App;

    /// <summary>이미 지문으로 들어온 폰.</summary>
    private async Task<ChatPage> PhoneAsync(string path, string ready, int width = 384)
    {
        var phone = await screen.Browser.OpenAsync(new($"https://{RemoteApp.Host}/remote/state"), width, 800, "body");
        await phone.EvalAsync($"document.cookie = {ReactScreenTests.Js(screen.Remote.Cookie + "; path=/; secure")}; location.href = {ReactScreenTests.Js(path)}; 0");
        await phone.WaitForAsync($"document.readyState === 'complete' && document.querySelector({ReactScreenTests.Js(ready)})", ready);
        return phone;
    }

    private static Task Click(ChatPage page, string selector, string? text = null) => ReactScreenTests.ClickAsync(page, selector, text);
    private static Task<bool> Seen(ChatPage page, string selector) => page.EvalAsync<bool>($"!!document.querySelector({ReactScreenTests.Js(selector)})?.checkVisibility()");
    private static Task<string> Texts(ChatPage page, string selector) =>
        page.EvalAsync<string>($"[...document.querySelectorAll({ReactScreenTests.Js(selector)})].filter(e => e.checkVisibility()).map(e => e.textContent.trim()).join('|')");

    /// <summary>그 처리기의 답(d)을 고쳐서 준다.</summary>
    private static Task AnswerAsync(ChatPage page, string handler, string change) => page.EvalAsync($$"""
        (() => {
          const real = window.fetch;
          window.fetch = async (url, init) => {
            const res = await real(url, init);
            if (!String(url).includes("handler={{handler}}")) return res;
            const d = await res.json();
            {{change}};
            return new Response(JSON.stringify(d), { status: 200, headers: { "Content-Type": "application/json" } });
          };
        })()
        """);

    /// <summary>편 메뉴가 창 밖으로 잘리지 않는다.</summary>
    internal static async Task AssertMenuFits(ChatPage page, string menu) =>
        Assert.True(await page.EvalAsync<bool>($"(r => r.width > 0 && r.left >= 0 && r.right <= innerWidth && r.top >= 0 && r.bottom <= innerHeight)(document.querySelector({ReactScreenTests.Js(menu)}).getBoundingClientRect())"), menu);

    /// <summary>폰에서는 있는 프로젝트를 열기만 한다 — 새로 만들기는 PC에서.</summary>
    [ReactFact]
    public async Task Project_OpensFromListAndNewRoom_ButIsNotMadeHere()
    {
        await using (var none = await PhoneAsync("/#new", ".card-form [name=title]"))
            Assert.False(await Seen(none, ".project-box"));
        var project = App.Store.Create("ws", PermissionLevel.App, "opus", "폰에서 볼 프로젝트", shape: r => r with { Project = true });
        App.Store.Create("ToolWithCS", PermissionLevel.Command, "opus", "다른 폴더의 방");
        try
        {
            await using var phone = await PhoneAsync("/?workspace=ws#new", ".project-box");
            Assert.Equal("프로젝트 열기", await Texts(phone, ".project-box .btn"));
            await Click(phone, ".project-box .btn");
            await phone.WaitForAsync($"location.pathname === '/Room/{project.Id}'", "프로젝트");
            await using var list = await PhoneAsync("/", "[data-ws=ws] .ws-head a");
            Assert.True(await list.EvalAsync<bool>("(h => h.scrollWidth <= h.clientWidth)(document.querySelector('[data-ws=ws] .ws-head'))"));
            await Click(list, "[data-ws=ws] .ws-head a");
            await list.WaitForAsync($"location.pathname === '/Room/{project.Id}' && !document.querySelector('{List}')?.checkVisibility()", "목록에서 엶");
        }
        finally { App.Store.Update(project.Id, r => r with { Project = false }); }
    }

    /// <summary>폰에서도 방의 실행에서 상세로, 거기서 그 방으로 · 목록 · 판정까지 본다. IDE로 여는 링크만 없다.</summary>
    [ReactFact]
    public async Task Records_FromRoomAndList_FitWithoutPcLinks()
    {
        var room = await RunRecords.RoomAsync(App, "폰에서 볼 실행", "aa00000009", two: true);
        await using var phone = await PhoneAsync("/Room/" + room.Id, ".run-start a");
        await Click(phone, ".run-start a", "호출 상세");
        await phone.WaitForAsync("location.pathname === '/Runs/caa000000091' && document.querySelectorAll('.verdict').length === 4", "상세");
        Assert.Equal("← 폰에서 볼 실행", await Texts(phone, ".call > p:first-child > a"));
        await FitsAsync(phone);
        await Click(phone, ".call-steps a:nth-child(3)");
        await phone.WaitForAsync("document.querySelector('.call .out.err')?.textContent.includes('시간 안에 답이 없음')", "실패한 단계");
        await Click(phone, ".call > p > a");
        await phone.WaitForAsync($"location.pathname === '/Room/{room.Id}' && document.querySelector('.run-start')", "방으로 돌아옴");
        await phone.EvalAsync("location.href = '/Runs?days=0'; 0");
        await phone.WaitForAsync("document.querySelectorAll('.run').length > 0", "목록");
        await FitsAsync(phone);
        await Click(phone, ".rec-tabs a", "판정");
        await phone.WaitForAsync("location.pathname === '/Verdicts' && document.querySelector('.rec-tools button')", "판정");
        await Click(phone, ".rec-tools button", "전체");
        await phone.WaitForAsync("document.querySelectorAll('.rates li').length > 0", "판정 숫자");
        await FitsAsync(phone);
        phone.AssertNoErrors();
    }

    /// <summary>폰에서도 밖에서 연 세션을 읽고, 앱의 방은 방으로 간다. 빠른 질문은 없다.</summary>
    [ReactFact]
    public async Task Sessions_ReadHere_RoomsOpen_WithoutQuickAsks()
    {
        SessionRecords.Write(App, SessionRecords.Id(77), @"F:\outside", DateTime.UtcNow, ChatApp.User("폰에서 읽을 세션", 0), ChatApp.Conductor("답 " + new string('w', 300), 1));
        var room = App.Room("폰에서 열 방", ChatApp.User("말", 1));
        var quick = App.Room("숨긴 빠른 질문", ChatApp.User("고래고래", 1));
        App.Store.Update(quick.Id, r => r with { Quick = true });
        await using var phone = await PhoneAsync("/Sessions", ".run");
        await phone.WaitForAsync("!document.querySelector('.rec').textContent.includes('읽는 중')", "다 찬 목록");
        Assert.DoesNotContain("숨긴 빠른 질문", await Texts(phone, ".run"));
        await FitsAsync(phone);
        await Click(phone, $".run-main[href='/Sessions/{SessionRecords.Id(77)}']");
        await phone.WaitForAsync("document.querySelectorAll('.ses-talk .msg').length === 2", "대화");
        await FitsAsync(phone);
        await Click(phone, ".ses > p > a");
        await phone.WaitForAsync("document.querySelector('.run')?.checkVisibility()", "목록");
        await Click(phone, $".run-main[href='/Room/{room.Id}']");
        await phone.WaitForAsync($"location.pathname === '/Room/{room.Id}' && document.querySelector('.msg')", "방");
        phone.AssertNoErrors();
    }

    /// <summary>가로로 넘치는 것이 없다.</summary>
    private static async Task FitsAsync(ChatPage page) => Assert.Equal("", await page.EvalAsync<string>(ReactRecordsTests.Wide));

    [ReactFact]
    public async Task FirstScreen_IsRoomList_ThenMakesRoomAndChangesIt()
    {
        App.Room("전에 쓰던 방", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        await using var phone = await PhoneAsync("/", ".room");
        Assert.Equal(384, await phone.EvalAsync<int>($"document.querySelector('{List}').getBoundingClientRect().width"));
        Assert.Equal(("방 목록 · HB Chat · pc", false), (await phone.EvalAsync<string>("document.title"), await Seen(phone, ".shade")));
        await phone.WaitForAsync("document.querySelector('.side-foot > .btn')", "알림 단추");
        Assert.Equal("알림 켜기|예약|부탁한 일|기록|다시 빌드|회사", await Texts(phone, ".side-foot > *")); // 휴지통 · 설정은 폰에서 막혔다
        Assert.DoesNotContain("고르기", await Texts(phone, ".list-tools"));

        await Click(phone, ".new-room");
        await phone.WaitForAsync("document.querySelector('.card-form [name=title]')", "새 방 화면");
        Assert.False(await Seen(phone, List));
        Assert.False(await Seen(phone, "[name=lead]")); // 하위 방 더하기는 폰에서 막혔다
        await ReactScreenTests.TypeAsync(phone, ".card-form [name=title]", "폰에서 연 방");
        await Click(phone, ".card-form .btn.primary");
        await phone.WaitForAsync("document.querySelector('.hdr-title')?.textContent === '폰에서 연 방' && document.querySelector('.switch-chip')", "만든 방");
        var id = Assert.Single(App.Store.All(), r => r.Title == "폰에서 연 방").Id;
        await phone.WaitForAsync($"document.querySelector('[data-room=\"{id}\"]')", "방 목록에도 온다");

        Assert.False(await Seen(phone, "[aria-label=놀이방]"));
        Assert.Equal("계획 먼저", await Texts(phone, ".switch-chip"));
        await Click(phone, ".switch-chip");
        await phone.WaitForAsync("document.querySelector('.switch-chip[aria-checked=true]:not(:disabled)')", "계획 먼저 켬");
        await Click(phone, ".hdr [title='방 메뉴']");
        Assert.Matches(@"^[^|]*찾기[^|]*\|이름 바꾸기\|이 방 고정\|세션 정보\|세션 [^|]*$", await Texts(phone, ".hdr .menu-items > *"));
        await AssertMenuFits(phone, ".hdr .menu-items");
        await Click(phone, ".hdr .menu-items button", "이 방 고정");
        await phone.WaitForAsync($"document.querySelector('.pinned [data-room=\"{id}\"]')", "고정됨");

        await Click(phone, ".island-bar [title=첨부]");
        Assert.Equal("파일 첨부", await Texts(phone, ".island-bar .menu-items > *")); // 외부 에이전트 요청은 폰에서 막혔다
        await AssertMenuFits(phone, ".island-bar .menu-items");
        await Click(phone, ".island-bar [title=첨부]");

        await Click(phone, ".dock-btn");
        await phone.WaitForAsync("document.querySelector('[data-tab=info]')", "곁칸");
        Assert.False(await Seen(phone, "[data-tab=term]"));
        await Click(phone, "[data-tab=info]");
        await phone.WaitForAsync("document.querySelector('.side-form [name=model]')", "방 정보");
        await phone.EvalAsync("(() => { const e = document.querySelector('.side-form [name=model]'); e.value = 'sonnet'; e.dispatchEvent(new Event('change', { bubbles: true })); })()");
        await phone.EvalAsync("window.confirm = () => true");
        await Click(phone, ".side-form .btn", "설정 바꾸기");
        await phone.WaitForAsync("[...document.querySelectorAll('.side-form .btn')].find(b => b.textContent === '설정 바꾸기').disabled && document.querySelector('.side-form [name=model]:enabled')?.value === 'sonnet'", "설정 바꿈");
        var room = App.Store.Get(id)!;
        Assert.Equal((true, true, "sonnet"), (room.Pinned, room.PlanNext, room.Model));
        phone.AssertNoErrors();
    }

    /// <summary>다시 빌드하고 켜기: 한 번 더 눌러야 부탁하고, 결과는 확인을 누를 때까지 보인다.</summary>
    [ReactFact]
    public async Task Rebuild_AsksTwice_ThenShowsTheResultUntilSeen()
    {
        const string Foot = ".side-foot", Box = Foot + " > .rebuild";
        using var desktop = new FakeDesktop(App, screen.Remote.RebuildSignal);
        await using var phone = await PhoneAsync("/", Foot);
        await phone.WaitForAsync($"document.querySelector('{Foot} > [title=\"다시 빌드하고 켜기\"]')", "단추");
        await Click(phone, Foot + " > .btn", "다시 빌드");
        await phone.WaitForAsync($"document.querySelector('{Box} .btn.primary')", "묻는 글");
        await ReactOutsideAskTests.AssertFitsAsync(phone, Box);
        await ReactOutsideAskTests.ShotAsync(phone, "rebuild-ask.png");
        await Click(phone, Box + " .btn", "그만두기");
        await phone.WaitForAsync($"!document.querySelector('{Box}')", "그만둠");
        Assert.Equal(0, desktop.Asked);

        await Click(phone, Foot + " > .btn", "다시 빌드");
        await phone.WaitForAsync($"document.querySelector('{Box} .btn.primary')", "다시 물음");
        await Click(phone, Box + " .btn.primary");
        await phone.WaitForAsync($"document.querySelector('{Box}')?.textContent.startsWith('다시 빌드하는 중이에요')", "도는 중");
        Assert.Equal(1, desktop.Asked);
        Assert.False(await Seen(phone, Foot + " > [title=\"다시 빌드하고 켜기\"]"));

        // 다시 켜진 서버에 붙으면 결과를 받지 못했어도 "하는 중"에 머물지 않는다
        await phone.EvalAsync("""
            (() => {
              const real = window.fetch;
              window.fetch = async (url, init) => {
                const res = await real(url, init);
                if (!window.other || !String(url).includes("handler=SideJson")) return res;
                const side = await res.json();
                return new Response(JSON.stringify({ ...side, rebuild: { started: "2027-01-01T00:00:00+09:00" } }), { headers: { "Content-Type": "application/json" } });
              };
              window.other = true;
            })()
            """);
        var hub = App.Services.GetRequiredService<RoomHub>();
        hub.TouchAll();
        await phone.WaitForAsync($"document.querySelector('{Foot} > [title=\"다시 빌드하고 켜기\"]')", "다른 서버면 단추로");
        await phone.EvalAsync("window.other = false");

        Assert.Equal(System.Net.HttpStatusCode.NoContent, await desktop.TellAsync("result", new { ok = false, title = "빌드하지 못해 전에 빌드한 앱으로 켰어요", text = "RoomHub.cs(12,3): error CS0029: 암시적으로 'string' 형식을 'int' 형식으로 변환할 수 없습니다.\nB.cs(2,1): error CS1002: ; 필요" }));
        await phone.WaitForAsync($"document.querySelector('{Box} .warn-text')?.textContent === '빌드하지 못해 전에 빌드한 앱으로 켰어요'", "결과");
        await ReactOutsideAskTests.AssertFitsAsync(phone, Box);
        await ReactOutsideAskTests.ShotAsync(phone, "rebuild-failed.png");
        await phone.EvalAsync("window.before = 1");
        await Click(phone, Box + " .btn", "확인");
        await phone.WaitForAsync($"!window.before && document.querySelector('{Foot} > [title=\"다시 빌드하고 켜기\"]') && !document.querySelector('{Box}')", "새로 연 화면");
        phone.AssertNoErrors();
    }

    /// <summary>켠 작업 폴더의 방이면 폰에서도 밖에 묻는다 — + 메뉴와 답 아래 단추로.</summary>
    [ReactFact]
    public async Task OutsideAsk_FromPhone()
    {
        const string Box = ".outside-ask";
        var room = App.Room("폰에서 묻는 방", ChatApp.User("질문", 0), ChatApp.Conductor("답은 $x^2$ 이에요", 1));
        OutsideApp.Allow(App, "ws");
        try
        {
            await using var phone = await PhoneAsync($"/Room/{room.Id}", ".ask-out");
            await phone.TouchAsync();
            await Click(phone, ".island-bar .menu > button");
            Assert.Equal("파일 첨부|밖에 물어보기", await Texts(phone, ".island-bar .menu-items > *"));
            await AssertMenuFits(phone, ".island-bar .menu-items");
            await Click(phone, ".island-bar .menu-items button", "밖에 물어보기");
            await phone.WaitForAsync($"document.querySelector('{Box} .note')", "칸"); // 이 앱에는 agy가 없어 그 까닭
            await Click(phone, ".ask-out");
            await phone.WaitForAsync($"document.querySelector('{Box} .outside-quote .katex')", "답이 옮겨짐");
            await ReactScreenTests.TypeAsync(phone, Box + " textarea", "왜 그래?");
            await phone.EvalAsync($"document.querySelector('{Box} textarea').dispatchEvent(new KeyboardEvent('keydown', {{ key: 'Enter', bubbles: true, cancelable: true }}))"); // 폰에서 Enter는 줄바꿈
            await ReactOutsideAskTests.AssertFitsAsync(phone, Box);
            await ReactOutsideAskTests.ShotAsync(phone, "outside-ask-phone.png");
            Assert.True(await Seen(phone, Box));
            await Click(phone, Box + " .btn.primary");
            await phone.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
            var ask = Assert.Single(App.Services.GetRequiredService<RoomHub>().OutsideAsks.All(room.Id));
            Assert.Equal(("왜 그래?", "답은 $x^2$ 이에요", "codex"), (ask.Question, ask.Quotes[0].Text, Assert.Single(ask.Answers).Ai));
            await phone.WaitForAsync("document.querySelector('.outside-card [data-state=done]')", "답 카드");
            await ReactOutsideAskTests.AssertFitsAsync(phone, ".outside-card");
            await Click(phone, ".outside-card .btn", "지휘자와 같이 보기");
            await phone.WaitForAsync("document.querySelector('.outside-card-acts').textContent.includes('붙였어요')", "붙임");
            await ReactOutsideAskTests.ShotAsync(phone, "outside-card-phone.png");
            await Click(phone, ".outside-card button", "이어 묻기");
            await phone.WaitForAsync($"document.querySelector('{Box}')", "이어 묻는 칸");
            phone.AssertNoErrors();
            // 켜고 끄는 것은 PC에서만
            Assert.Equal(403, await phone.EvalAsync<int>("fetch('/Settings?handler=OutsideWorkspaces', { method: 'POST', headers: { RequestVerificationToken: 'x' }, body: new FormData() }).then(r => r.status)"));
            Assert.True(App.Services.GetRequiredService<RoomHub>().CanAskOutside(room));
        }
        finally { OutsideApp.Allow(App); }
    }

    [ReactFact]
    public async Task RoomList_OpensWithoutKeyboard_AndGoesHome()
    {
        var room = App.Room("목록 여는 방", ChatApp.User("질문", 0), ChatApp.Conductor("```cmd\ndir\n```", 1));
        await using var phone = await PhoneAsync($"/Room/{room.Id}", ".msg pre");
        Assert.False(await Seen(phone, List));
        Assert.False(await Seen(phone, ".run-cmd")); // '!' 명령은 폰에서 막혔다
        await phone.EvalAsync("document.querySelector('.list-btn').focus()");
        await Click(phone, ".list-btn");
        await phone.WaitForAsync($"document.querySelector('{List}').checkVisibility() && document.querySelector('.shade.list')", "목록이 겹쳐 열림");
        await phone.EvalAsync("new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        Assert.False(await phone.EvalAsync<bool>("document.activeElement.matches('input')")); // 화면 키보드가 목록을 가리지 않게
        await AnswerAsync(phone, "HomeJson", "d.brokenRooms = 'rooms.json.bad'; d.listLost = true");
        await Click(phone, ".brand");
        await phone.WaitForAsync($"document.querySelector('{List}').getBoundingClientRect().width === 384 && !document.querySelector('.shade, .hdr')", "첫 화면은 방 목록");
        await phone.WaitForAsync("document.querySelector('.banner.warn')?.textContent.includes('빈 목록으로 시작했어요')", "방 목록을 잃었다는 알림");
        Assert.True(await phone.EvalAsync<bool>($"(b => b.top >= 0 && b.right <= innerWidth && b.bottom <= document.querySelector('{List}').getBoundingClientRect().top)(document.querySelector('.banner').getBoundingClientRect()) && document.querySelector('.side-foot').getBoundingClientRect().bottom <= innerHeight"));
        await phone.EvalAsync("document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', code: 'KeyK', ctrlKey: true, bubbles: true, cancelable: true }))");
        await phone.WaitForAsync("document.querySelector('.palette-row')", "명령 창");
        Assert.DoesNotContain("방 목록", await Texts(phone, ".palette-row")); // 목록이 이미 창을 채웠다
        phone.AssertNoErrors();

        // 폰 주소로 연 큰 화면 (회사 PC)에서는 PC처럼 목록 옆에 새 방
        await using var wide = await PhoneAsync("/", ".card-form", 1100);
        Assert.True(await Seen(wide, List));
        await wide.WaitForAsync("document.querySelector('.side-foot > .btn')", "알림 단추");
        Assert.Equal("알림 켜기|예약|부탁한 일|기록|다시 빌드|회사", await Texts(wide, ".side-foot > *"));
        wide.AssertNoErrors();
    }

    /// <summary>폰 화면을 가리면(잠금 · 다른 앱) 그 방을 안 보는 것으로 되고, 다시 보면 그 사이의 답까지 이어 받는다.</summary>
    [ReactFact]
    public async Task Hidden_LetsGoOfTheRoom_AndCatchesUpWhenShown()
    {
        var push = App.Services.GetRequiredService<RemotePush>();
        var room = App.Room("가렸다 보기", ChatApp.User("q", 0));
        await using var phone = await PhoneAsync($"/Room/{room.Id}", ".msg .body");
        await Watched(true);
        await Hide(true);
        await Watched(false);
        Assert.Null(App.Services.GetRequiredService<RoomHub>().Send(room.Id, "say 1"));
        await Task.Delay(1000);
        Assert.False(push.IsWatched(room));
        Assert.False(await Seen(phone, ".hdr-sub.err")); // 스스로 놓은 것은 끊김이 아니다
        Assert.Equal("q", await Texts(phone, ".msg .body"));
        await Hide(false);
        await Watched(true);
        await phone.WaitForAsync("[...document.querySelectorAll('.msg .body')].map(e => e.textContent.trim()).join('|') === 'q|say 1|say-1'", "가린 사이의 답", ChatPage.TurnWait);
        phone.AssertNoErrors();

        Task Hide(bool hidden) => phone.EvalAsync($"Object.defineProperty(document, 'hidden', {{ configurable: true, get: () => {(hidden ? "true" : "false")} }}); document.dispatchEvent(new Event('visibilitychange'))");
        async Task Watched(bool yes)
        {
            for (var until = DateTime.UtcNow + ChatPage.TurnWait; push.IsWatched(room) != yes; await Task.Delay(50)) Assert.True(DateTime.UtcNow < until, yes ? "보는 것으로 되지 않음" : "안 보는 것으로 되지 않음");
        }
    }

    /// <summary>가려진 채 방이 열려도(누르자마자 잠금) 붙지 않고, 보이면 그때 붙는다.</summary>
    [ReactFact]
    public async Task HiddenWhileOpening_AttachesWhenShown()
    {
        var push = App.Services.GetRequiredService<RemotePush>();
        var room = App.Room("가린 채 연 방", ChatApp.User("q", 0));
        await using var phone = await PhoneAsync("/", $".sidebar a[href='/Room/{room.Id}']");
        await Hide(true);
        await Click(phone, $".sidebar a[href='/Room/{room.Id}']");
        await phone.WaitForAsync("document.querySelector('.msg .body')", "방의 말");
        await Task.Delay(1000);
        Assert.False(push.IsWatched(room));
        await Hide(false);
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; !push.IsWatched(room); await Task.Delay(50)) Assert.True(DateTime.UtcNow < until, "보여도 붙지 않음");
        phone.AssertNoErrors();

        Task Hide(bool hidden) => phone.EvalAsync($"Object.defineProperty(document, 'hidden', {{ configurable: true, get: () => {(hidden ? "true" : "false")} }}); document.dispatchEvent(new Event('visibilitychange'))");
    }

    /// <summary>지휘자 브라우저 화면은 보이고, 요소 고르기는 폰에서 막혔다.</summary>
    [ReactFact]
    public async Task BrowserTab_ShowsPage_WithoutPicking()
    {
        using var site = new PickSite();
        var room = App.Store.Create("ws", PermissionLevel.Command, "opus", "브라우저 보는 방");
        var conductor = App.Services.GetRequiredService<AgentBrowser>();
        try
        {
            await conductor.OpenAsync(room.Id, site.Url.AbsoluteUri, default);
            await using var phone = await PhoneAsync($"/Room/{room.Id}", ".hdr-title");
            await Click(phone, ".dock-btn");
            await phone.WaitForAsync("document.querySelector('[data-tab=browser]')", "곁칸");
            await Click(phone, "[data-tab=browser]");
            await phone.WaitForAsync("document.querySelector('.browser-frame')?.naturalWidth > 100", "화면", ChatPage.TurnWait);
            Assert.DoesNotContain("고르기", await Texts(phone, "#panel-browser"));
            phone.AssertNoErrors();
        }
        finally { conductor.Close(room.Id, "시험 끝"); }
    }

    /// <summary>폰에서 못 하는 일을 시키지 않고, 가로로 든 폰에서 화면 키보드가 올라와도 보낼 수 있다.</summary>
    [ReactFact]
    public async Task Room_OffersOnlyWhatWorks_AndSendFitsAboveKeyboard()
    {
        var room = App.Room("입력칸 보는 방", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        await using var phone = await PhoneAsync("/", $"[data-room='{room.Id}']");
        await AnswerAsync(phone, "Commands", "d.commands = ['clear', 'compact', 'effort', 'model', 'new', 'reset'].map(name => ({ name, kind: 'builtin' }))");
        await Click(phone, $"[data-room='{room.Id}']");
        await phone.WaitForAsync("document.querySelector('#text')", "방");
        await ReactScreenTests.TypeAsync(phone, "#text", "/");
        await phone.WaitForAsync("document.querySelector('.cmd-item')", "명령 목록");
        Assert.Equal("/compact", await Texts(phone, ".cmd-item .mono")); // 나머지는 앱이 처리하는 명령이라 폰에서 막혔다
        await ReactScreenTests.TypeAsync(phone, "#text", "쓰는 말");

        await Click(phone, ".dock-btn");
        await Click(phone, "[data-tab=subs]");
        await phone.WaitForAsync("document.querySelector('.dock-host').textContent.includes('하위 방이 없어요. 하위 방은 PC에서 더해요')", "하위 방 안내");
        await Click(phone, ".dock-btn");

        foreach (var (width, height) in new[] { (820, 130), (384, 420) })
        {
            await phone.ResizeAsync(width, height);
            await phone.WaitForAsync($"innerHeight === {height}", "높이");
            Assert.True(await phone.EvalAsync<bool>("(b => b.top >= 0 && b.bottom <= innerHeight)([...document.querySelectorAll('.island .btn')].find(b => b.textContent === '보내기').getBoundingClientRect())"), $"{width}×{height}: 보내기가 창 밖");
        }
        Assert.True(await Seen(phone, ".hdr"));
        phone.AssertNoErrors();
    }

    /// <summary>부탁한 일은 폰에서 보고 체크하고 알리고, 모두 보기에서도 명령을 돌릴 수 있다.</summary>
    [ReactFact]
    public async Task Todos_CheckSkipAndRun()
    {
        var room = App.Room("폰에서 보는 부탁", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        var todos = App.Services.GetRequiredService<UserTodos>();
        Assert.Null(todos.Apply(room.Id, [new("하나", "echo hi & exit 3"), new("둘"), new("셋")], [], DateTimeOffset.Now).Error);
        await using var phone = await PhoneAsync("/", $"[data-room='{room.Id}']");
        await Click(phone, ".side-foot a[href='/?todos=1']");
        var card = $"[data-todo-room=\"{room.Id}\"]";
        await phone.WaitForAsync($"document.querySelectorAll('{card} [data-todo]').length === 3", "모두 보기");
        Assert.Equal("echo hi & exit 3", await Texts(phone, $"{card} .todo-cmd"));
        await Click(phone, $"{card} [data-todo='{todos.Of(room.Id)[2].Id}'] .todo-box");
        await phone.WaitForAsync($"document.querySelector('{card} .todo-tell')", "알리기 띠");
        await Click(phone, $"{card} .todo-run .btn", "▶ 실행");
        await Click(phone, $"{card} .todo-run .btn", "돌리기");
        await phone.WaitForAsync($"document.querySelector('{card} .todo-ran')?.textContent.includes('종료 코드 3')", "안 된 까닭", ChatPage.TurnWait);

        await Click(phone, $"{card} .todo-head a");
        await phone.WaitForAsync("document.querySelector('.dock-btn')", "방");
        await Click(phone, ".dock-btn");
        await Click(phone, "[data-tab=todos]");
        await phone.WaitForAsync("document.querySelectorAll('#panel-todos .todos:not(.done) li').length === 2", "곁칸");
        await Click(phone, "#panel-todos .todo-foot .link");
        await phone.WaitForAsync("document.querySelectorAll('#panel-todos .done li').length === 2", "안 하기로 함");
        Assert.Equal([TodoState.Skipped, TodoState.Left, TodoState.Done], todos.Of(room.Id).Select(t => t.State));
        phone.AssertNoErrors();
    }

    /// <summary>명령은 한 번 더 눌러야 돌고, 두 번 두드려도 돌지 않는다. 도는 동안 멈출 수 있고, PC에서 친 명령이 도는 동안에도 잠겼다가 풀린다.</summary>
    [ReactFact]
    public async Task Todo_RunsOnSecondTap_AndStops()
    {
        var room = App.Room("폰에서 돌리는 부탁", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        var (todos, hub) = (App.Services.GetRequiredService<UserTodos>(), App.Services.GetRequiredService<RoomHub>());
        var longest = "echo " + new string('가', Terminals.MaxCommandChars - 5);
        Assert.Null(todos.Apply(room.Id, [new("바로 되는 것", "echo hi"), new("오래 도는 것", "ping -n 60 127.0.0.1"), new("아주 긴 것", longest)], [], DateTimeOffset.Now).Error);
        var items = todos.Of(room.Id).Select(t => $"#panel-todos .todos:not(.done) [data-todo='{t.Id}']").ToList();
        await using var phone = await PhoneAsync($"/Room/{room.Id}", ".dock-btn");
        await phone.TouchAsync();
        await Click(phone, ".dock-btn");
        await Click(phone, "[data-tab=todos]");
        await phone.WaitForAsync("document.querySelectorAll('#panel-todos .todo-run .btn').length === 3", "실행 단추 셋");
        Task Shows(int n, string text, TimeSpan? limit = null) => phone.WaitForAsync($"document.querySelector({ReactScreenTests.Js(items[n] + " .todo-run")})?.innerText.replace(/\\s+/g, ' ').trim() === {ReactScreenTests.Js(text)}", text, limit);
        Task Enabled(int n) => phone.WaitForAsync($"document.querySelector({ReactScreenTests.Js(items[n] + " .todo-run .btn")})?.disabled === false", "단추가 풀림", TimeSpan.FromSeconds(15));
        const string Ask = "PC에서 바로 돌려요. 결과는 지휘자에게 가고, 지휘자가 이어서 일해요. 취소 돌리기";

        Assert.True(await phone.EvalAsync<bool>($"(c => c.scrollWidth <= c.clientWidth && c.scrollHeight <= c.clientHeight && c.getBoundingClientRect().bottom <= c.closest('li').querySelector('.todo-run').getBoundingClientRect().top)(document.querySelector({ReactScreenTests.Js(items[2] + " .todo-cmd code")}))"), "긴 명령도 다 보이고 단추는 그 아래");
        await ShotAsync(phone, "phone-todos");

        // 같은 자리를 두 번 두드려도 묻기만 한다
        var at = await phone.EvalAsync($"(e => {{ e.scrollIntoView({{ block: 'center' }}); const r = e.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})(document.querySelector({ReactScreenTests.Js(items[0] + " .todo-run .btn")}))");
        for (var tap = 0; tap < 2; tap++)
        {
            await phone.MouseAsync("mousePressed", (double)at![0]!, (double)at[1]!);
            await phone.MouseAsync("mouseReleased", (double)at![0]!, (double)at[1]!);
            await Shows(0, Ask);
        }
        await ShotAsync(phone, "phone-todos-ask");
        await Click(phone, items[0] + " .todo-run .btn", "취소");
        await Shows(0, "▶ 실행");
        Assert.Equal((TodoState.Left, false), (todos.Of(room.Id)[0].State, hub.ShellBusy(room.Id)));
        await Click(phone, items[0] + " .todo-run .btn");
        await Click(phone, items[0] + " .todo-run .btn", "돌리기");
        await phone.WaitForAsync("document.querySelectorAll('#panel-todos .done li').length === 1", "저절로 체크", ChatPage.TurnWait);

        await Enabled(1);
        await Click(phone, items[1] + " .todo-run .btn");
        await Click(phone, items[1] + " .todo-run .btn", "돌리기");
        await Shows(1, "도는 중 중지", ChatPage.TurnWait);
        await ShotAsync(phone, "phone-todos-running");
        Assert.True(await phone.EvalAsync<bool>($"document.querySelector({ReactScreenTests.Js(items[2] + " .todo-run .btn")}).disabled"), "방마다 하나씩만 돈다");
        await Click(phone, items[1] + " .todo-run .btn", "중지");
        await phone.WaitForAsync($"document.querySelector({ReactScreenTests.Js(items[1] + " .todo-ran")})?.textContent.startsWith('중지했어요')", "중지", ChatPage.TurnWait);
        await Shows(1, "▶ 다시");

        for (var until = DateTime.UtcNow + ChatPage.TurnWait; hub.IsBusy(room.Id); await Task.Delay(50)) Assert.True(DateTime.UtcNow < until, "앞 답이 끝나지 않음");
        Assert.Null(hub.Send(room.Id, "sleep")); // 답이 끝나면 화면이 어차피 목록을 다시 받는다 — 답하는 동안에 풀리는지 본다
        Assert.Null(hub.RunShell(room.Id, "ping -n 3 127.0.0.1", App.Dir));
        await phone.WaitForAsync($"document.querySelector({ReactScreenTests.Js(items[1] + " .todo-run .btn")}).disabled", "PC에서 친 명령이 도는 동안 잠긴다");
        await Enabled(1);
        Assert.True(hub.IsBusy(room.Id));
        hub.Stop(room.Id);
        phone.AssertNoErrors();
    }

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "light", "dark" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
    }

    /// <summary>긴 명령의 뒤쪽을 못 보고 허용하지 않게 — 폰에서는 끝까지 내려야 단추가 열린다.</summary>
    [ReactFact]
    public async Task LongCommand_OpensAllowAtTheEnd()
    {
        const string Allow = "[...document.querySelectorAll('.acts .btn.primary')].find(b => b.textContent === '허용')";
        string Box(string has) => $"[...document.querySelectorAll('.approve-cmd')].find(e => e.textContent.includes('{has}'))";
        var lines = string.Join("\n", Enumerable.Range(1, 70).Select(n => $"echo line-{n}"));
        var asks = Path.Combine(App.Dir, "asks-long.txt");
        File.WriteAllLines(asks,
        [
            "Bash\t" + new JsonObject { ["command"] = lines }.ToJsonString(),
            "Write\t" + new JsonObject { ["file_path"] = Path.Combine(App.Dir + "-elsewhere", "long.txt"), ["content"] = lines }.ToJsonString(),
            "Bash\t" + new JsonObject { ["command"] = "echo short" }.ToJsonString(),
        ]);
        var room = App.Store.Create("ws", PermissionLevel.Command, "opus", "긴 명령");
        await using var pc = await screen.Browser.OpenAsync(App.NewUrl($"/Room/{room.Id}"), 1100, 800, ".composer textarea");
        await using var phone = await PhoneAsync($"/Room/{room.Id}", ".composer textarea"); // 나중에 연 탭이 앞이다 — 뒤 탭은 그리기가 멈춰 굴린 것을 모른다
        App.Services.GetRequiredService<RoomHub>().Send(room.Id, "asks " + asks);

        await phone.WaitForAsync(Box("line-70"), "긴 명령 카드", ChatPage.TurnWait);
        await pc.WaitForAsync($"{Allow} && !{Allow}.disabled", "PC는 바로 허용할 수 있다");
        Assert.True(await phone.EvalAsync<bool>($"{Allow}.disabled && document.querySelector('.approve-card').textContent.includes('끝까지 내려 보면')"));
        Assert.False(await phone.EvalAsync<bool>("document.querySelector('.deny-box .btn').disabled")); // 거절은 늘 된다
        await phone.EvalAsync($"{Box("line-70")}.scrollTop = 200");
        await phone.EvalAsync("new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");
        Assert.True(await phone.EvalAsync<bool>($"{Allow}.disabled"));
        await phone.EvalAsync($"{Box("line-70")}.scrollTop = 1e6");
        await phone.WaitForAsync($"!{Allow}.disabled && !document.querySelector('.approve-card').textContent.includes('끝까지 내려 보면')", "끝까지 보면 열림");
        await phone.EvalAsync($"{Box("line-70")}.scrollTop = 0");
        Assert.False(await phone.EvalAsync<bool>($"{Allow}.disabled")); // 한 번 본 것은 그대로
        await phone.EvalAsync($"{Allow}.click()");

        await phone.WaitForAsync(Box("쓸 내용"), "폴더 밖 쓰기 카드", ChatPage.TurnWait);
        Assert.True(await phone.EvalAsync<bool>($"{Allow}.disabled")); // 경로는 짧아도 쓸 내용이 길다
        await phone.EvalAsync($"{Box("쓸 내용")}.scrollTop = 1e6");
        await phone.WaitForAsync($"!{Allow}.disabled", "쓸 내용까지 보면 열림");
        await phone.EvalAsync($"{Allow}.click()");

        await phone.WaitForAsync(Box("echo short"), "짧은 명령 카드", ChatPage.TurnWait);
        await phone.WaitForAsync($"!{Allow}.disabled", "짧은 명령은 바로 열림");
        await phone.EvalAsync($"{Allow}.click()");
        await phone.WaitForAsync("!document.querySelector('.approve-card')", "카드가 모두 끝남", ChatPage.TurnWait);
        Assert.All(File.ReadAllLines(asks + ".out"), a => Assert.Equal("allow", (string?)JsonNode.Parse(a)!["behavior"]));
        phone.AssertNoErrors();
        pc.AssertNoErrors();
    }
}
