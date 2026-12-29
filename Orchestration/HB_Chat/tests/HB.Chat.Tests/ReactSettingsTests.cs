using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static HB.Chat.Tests.ReactPagesTests;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>설정 화면의 왼쪽 분류 · 전체 검색 · 고르는 카드를 실제 브라우저로.</summary>
public sealed class ReactSettingsTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    /// <summary>보이는 카드의 제목.</summary>
    private const string Titles = "[...document.querySelectorAll('.s-card h3')].filter(h => h.checkVisibility()).map(h => h.firstChild.textContent.trim()).join('|')";
    private const string Find = ".set-find input";
    private const string Line = "document.querySelector('.found-line [role=status]').textContent";

    private async Task<ChatPage> OpenAsync(string tab, int width = 1440)
    {
        var page = await browser.OpenAsync(app.NewUrl("/Settings#" + tab), width, 900, ".cat-nav [aria-selected=true]");
        await page.EvalAsync("(() => { window.asked = []; window.confirm = (t) => { asked.push(t); return true; }; })()");
        return page;
    }

    /// <summary>열지 않은 탭의 카드도 찾는다. 쓰다 만 글 · 검색 중에 저장한 카드가 사라지지 않고, 닫으면 보던 탭으로 돌아온다.</summary>
    [ReactFact]
    public async Task Search_FindsEveryTab_KeepsDraftsAndTheCardInHand()
    {
        app.Services.GetRequiredService<ProfileStore>().SetTheme(ProfileStore.ThemeDiscord); // 앞 시험이 바꿔 두었을 수 있다
        await using var page = await OpenAsync("tab-general");
        await page.WaitForAsync("document.querySelector('form.add-form [name=text]')", "일반 탭");
        await TypeAsync(page, "form.add-form [name=text]", "쓰다 만 글");
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('#tab-connect')")); // 열기 전에는 받지 않는다

        await TypeAsync(page, Find, "unity");
        await page.WaitForAsync($"({Titles}).includes('Unity 프로젝트') && !document.querySelector('.set-panel > .load')", "작업 탭의 카드");
        Assert.DoesNotContain("화면 테마", await page.EvalAsync<string>(Titles));
        Assert.Equal(await page.EvalAsync<int>($"({Titles}).split('|').length"), int.Parse((await page.EvalAsync<string>(Line)).Split("맞는 카드 ")[1].Split('개')[0]));
        Assert.Equal(0, await page.EvalAsync<int>("document.querySelectorAll('.cat-nav [aria-selected=true]').length"));

        // 여러 낱말은 모두 든 카드만. 아직 다 치지 않은 자모는 보지 않는다
        await TypeAsync(page, Find, "화면 테마ㅅ");
        await page.WaitForAsync($"{Titles} === '화면 테마'", "카드 하나");
        await ClickAsync(page, "[name=theme][value=light]");
        await page.WaitForAsync("document.documentElement.dataset.theme === 'light' && document.querySelector('#tab-general .ok.note')", "검색 중에 저장");
        Assert.Equal("화면 테마", await page.EvalAsync<string>(Titles));

        // 쓰다 만 글로도 찾고, 그 글을 고쳐도 카드가 남는다
        await TypeAsync(page, Find, "쓰다 만");
        await page.WaitForAsync($"{Titles} === '지시 상용구'", "칸에 든 글");
        await TypeAsync(page, "form.add-form [name=text]", "다른 글");
        await page.EvalAsync("new Promise((r) => setTimeout(r, 100))");
        Assert.Equal("지시 상용구", await page.EvalAsync<string>(Titles));

        await TypeAsync(page, Find, "없는설정이름");
        await page.WaitForAsync($"{Line} === '맞는 설정이 없어요' && {Titles} === ''", "결과 없음");
        await ClickAsync(page, ".found-line .btn");
        await page.WaitForAsync("document.querySelector('.found-line').hidden && document.querySelector('#tab-btn-general').ariaSelected === 'true'", "닫음");
        Assert.Equal("", await page.EvalAsync<string>($"document.querySelector('{Find}').value"));
        Assert.True(await page.EvalAsync<bool>($"document.activeElement === document.querySelector('{Find}')"));
        Assert.Equal("다른 글", await page.EvalAsync<string>("document.querySelector('form.add-form [name=text]').value"));
        Assert.StartsWith("화면 테마|데스크톱 알림|긴 대화|프로필", await page.EvalAsync<string>(Titles));

        // 검색하는 중에 주소로 옮기거나 분류를 누르면 검색이 끝난다
        await TypeAsync(page, Find, "테마");
        await page.EvalAsync("(() => { history.pushState(null, '', '/Settings#mcp'); dispatchEvent(new PopStateEvent('popstate')); })()");
        await page.WaitForAsync($"document.querySelector('{Find}').value === '' && document.querySelector('#tab-btn-connect').ariaSelected === 'true' && document.querySelector('#mcp')", "주소로");
        await TypeAsync(page, Find, "테마");
        await page.WaitForAsync("!document.querySelector('.found-line').hidden", "다시 찾음");
        await ClickAsync(page, "#tab-btn-work");
        await page.WaitForAsync("document.querySelector('.found-line').hidden && document.querySelector('#tab-btn-work').ariaSelected === 'true'", "분류로");
        page.AssertNoErrors();
    }

    /// <summary>다른 말로 바꿔 쳐도 모든 탭을 다시 받지 않는다 (데이터 탭은 백업할 파일을 모두 훑는다). 자모만 친 동안은 앞의 결과가 남는다.</summary>
    [ReactFact]
    public async Task Search_ChangingTheWord_AsksOnce()
    {
        await using var page = await OpenAsync("tab-general");
        await TypeAsync(page, Find, "백업");
        await page.WaitForAsync($"({Titles}).includes('백업') && !document.querySelector('.set-panel > .load')", "데이터 탭의 카드");
        var before = await page.EvalAsync<string>(Titles);
        const string Asked = "performance.getEntriesByType('resource').filter(e => /DataJson|ConnectJson/.test(e.name)).length";
        var asked = await page.EvalAsync<int>(Asked);
        await TypeAsync(page, Find, "ㅇ");
        await page.EvalAsync("new Promise((r) => setTimeout(r, 100))");
        Assert.Equal(before, await page.EvalAsync<string>(Titles));
        await TypeAsync(page, Find, "알림");
        await page.WaitForAsync($"({Titles}).includes('데스크톱 알림')", "새 결과");
        await page.EvalAsync("new Promise((r) => setTimeout(r, 200))");
        Assert.Equal(asked, await page.EvalAsync<int>(Asked));
    }

    /// <summary>저장하는 동안 또 고르면(화살표 키를 잇달아 누름) 마지막에 고른 것이 남는다.</summary>
    [ReactFact]
    public async Task Theme_PickedWhileSaving_KeepsTheLast()
    {
        app.Services.GetRequiredService<ProfileStore>().SetTheme(ProfileStore.ThemeDiscord);
        await using var page = await OpenAsync("tab-general");
        await page.WaitForAsync("document.querySelector('[name=theme][value=light]')", "일반 탭");
        await StubAsync(page, "handler=Theme", 400);
        await ClickAsync(page, "[name=theme][value=light]");
        await page.WaitForAsync("document.querySelector('#tab-general .s-body > [role=status]')?.textContent === '처리하는 중…'", "저장하는 중");
        await ClickAsync(page, "[name=theme][value=system]");
        await page.WaitForAsync("document.querySelector('[name=theme][value=system]').checked && document.querySelector('#tab-general .ok.note')", "마지막 것");
        Assert.Equal("system", app.Services.GetRequiredService<ProfileStore>().Theme());
    }

    [ReactFact]
    public async Task IdleCompact_IsOn_AndTurnsOff()
    {
        var compact = app.Services.GetRequiredService<IOptions<ChatOptions>>().Value.IdleCompact!;
        Assert.True(compact.On);
        const string toggle = "[...document.querySelectorAll('label.toggle')].find(l => l.textContent.includes('미리 요약하기'))?.querySelector('input')";
        await using var page = await OpenAsync("tab-general");
        await page.WaitForAsync($"{toggle}?.checked === true", "켜져 있음", ChatPage.TurnWait);
        await page.EvalAsync<bool>($"{toggle}.scrollIntoView({{ block: 'center' }}), true");
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, "idle-compact-setting.png"));
        await page.EvalAsync<bool>($"{toggle}.click(), true");
        var until = DateTime.UtcNow + ChatPage.TurnWait;
        while (compact.On && DateTime.UtcNow < until) await Task.Delay(50);
        Assert.False(compact.On);
        Assert.Null(compact.Set(true));
    }

    /// <summary>한 탭을 받지 못했으면 '없다'고만 하지 않는다. 요약을 못 받으면 짐작한 상태 대신 무엇이 있는지만 보인다.</summary>
    [ReactFact]
    public async Task FailedReads_SayTheyFailed()
    {
        await using var page = await OpenAsync("tab-keys");
        await page.WaitForAsync("document.querySelector('#tab-btn-work .cat-sub').textContent.startsWith('폴더 ')", "요약");
        await StubAsync(page, "handler=WorkJson", null);
        await TypeAsync(page, Find, "없는설정이름");
        await page.WaitForAsync($"{Line} === '맞는 설정이 없어요 · 받지 못한 설정이 있어요'", "못 받은 탭");
        Assert.True(await page.EvalAsync<bool>("document.querySelector('#tab-work .load .link').checkVisibility()"));

        await using var other = await browser.OpenAsync(app.NewUrl("/"), 1440, 900, ".hdr-title");
        await StubAsync(other, "handler=SummaryJson", null);
        await other.EvalAsync("(() => { history.pushState(null, '', '/Settings#tab-work'); dispatchEvent(new PopStateEvent('popstate')); })()");
        await other.WaitForAsync("document.querySelector('[data-workspace]')", "탭은 열림");
        Assert.Equal("폴더 · 쓰기 규칙 · Unity", await other.EvalAsync<string>("document.querySelector('#tab-btn-work .cat-sub').textContent"));
    }

    /// <summary>왼쪽 분류의 한 줄은 저장하면 바로 바뀐다.</summary>
    [ReactFact]
    public async Task Summary_FollowsSaves()
    {
        await using var page = await OpenAsync("tab-work");
        await page.WaitForAsync("document.querySelector('[name=mode]') && document.querySelector('#tab-btn-work .cat-sub').textContent.endsWith('· 묻기')", "묻기");
        await ClickAsync(page, "[name=mode][value=allow]");
        await page.WaitForAsync("document.querySelector('#tab-btn-work .cat-sub').textContent.endsWith('· 그냥 허용')", "허용");
        Assert.Equal(1, await page.EvalAsync<int>("asked.length"));
        await ClickAsync(page, "[name=mode][value=ask]");
        await page.WaitForAsync("document.querySelector('#tab-btn-work .cat-sub').textContent.endsWith('· 묻기')", "다시 묻기");
        Assert.Equal(1, await page.EvalAsync<int>("asked.length")); // 좁히는 쪽은 묻지 않는다
    }

    /// <summary>색 고르기 칸과 글 칸은 서로 따라간다. 틀린 글은 저장되지 않고, 비우면 기본 색으로 돌아간다.</summary>
    [ReactFact]
    public async Task ProfileColor_PickerAndTextFollowEachOther()
    {
        await using var page = await OpenAsync("tab-general");
        const string row = "[data-profile=conductor]", text = row + " [name=color]", swatch = row + " .swatch";
        string Value(string of) => $"document.querySelector('{of}').value";
        await page.WaitForAsync($"document.querySelector('{row}')", "프로필");
        Assert.Equal("", await page.EvalAsync<string>(Value(text)));

        await TypeAsync(page, swatch, "#336699");
        await page.WaitForAsync($"{Value(text)} === '#336699'", "고른 색이 글로");
        Assert.Equal("rgb(51, 102, 153)", await page.EvalAsync<string>($"getComputedStyle(document.querySelector('{row} .avatar')).backgroundColor"));
        await ClickAsync(page, row + " .primary");
        await page.WaitForAsync($"!document.querySelector('{row} .primary')", "저장");
        Assert.Equal("#336699", app.Services.GetRequiredService<ProfileStore>().Get(ProfileStore.Conductor).Color);

        await TypeAsync(page, text, "#12");
        await page.WaitForAsync($"document.querySelector('{text}').ariaInvalid === 'true'", "틀린 글");
        Assert.Equal("#336699", await page.EvalAsync<string>(Value(swatch))); // 쓰다 만 동안은 저장한 색
        await ClickAsync(page, row + " .primary");
        Assert.False(await page.EvalAsync<bool>($"document.querySelector('{row} form').checkValidity()"));
        Assert.Equal("#336699", app.Services.GetRequiredService<ProfileStore>().Get(ProfileStore.Conductor).Color);

        await TypeAsync(page, text, "#ABCDEF");
        await page.WaitForAsync($"{Value(swatch)} === '#abcdef' && document.querySelector('{text}').ariaInvalid !== 'true'", "글이 색으로");
        await TypeAsync(page, text, "");
        await ClickAsync(page, row + " .primary");
        await page.WaitForAsync($"!document.querySelector('{row} .primary') && {Value(swatch)} === '#b5532f'", "비우면 기본");
        Assert.Null(app.Services.GetRequiredService<ProfileStore>().Get(ProfileStore.Conductor).Color);
        page.AssertNoErrors();
    }

    /// <summary>표정은 바꾼 것이 있을 때만 한 번에 되돌릴 수 있다. 회사 모드에서는 팩 · 표정 그림을 숨긴다.</summary>
    [ReactFact]
    public async Task Decor_FacesGoBackTogether_CompanyHidesPictures()
    {
        await using var page = await OpenAsync("tab-decor");
        await page.WaitForAsync("document.querySelectorAll('[data-face]').length > 0", "표정");
        const string back = "[...document.querySelectorAll('#tab-decor .s-head .btn')].find(b => b.textContent === '모두 기본으로')";
        Assert.False(await page.EvalAsync<bool>($"!!({back})"));
        if (await page.EvalAsync<bool>("document.querySelector('[data-face] select').options.length > 1"))
        {
            await page.EvalAsync("(() => { const e = document.querySelector('[data-face] select'); e.selectedIndex = 1; e.dispatchEvent(new Event('change', { bubbles: true })); })()");
            await page.WaitForAsync($"({back}) && document.querySelector('#tab-decor .ok.note')", "바꾼 뒤");
            await page.EvalAsync($"({back}).click()");
            await page.WaitForAsync($"!({back}) && [...document.querySelectorAll('[data-face] select')].every(s => s.value === '')", "모두 기본");
        }
        await page.EvalAsync("(() => { const i = document.createElement('img'); document.querySelector('.face-img').append(i); document.documentElement.classList.add('company'); })()");
        Assert.Equal("hidden", await page.EvalAsync<string>("getComputedStyle(document.querySelector('.face-img img')).visibility"));
    }

    /// <summary>연결 · 데이터의 맨 위 칸을 누르면 그 카드가 보이고 초점도 간다. 좁은 창에서는 분류가 위에 가로로 놓인다.</summary>
    [ReactFact]
    public async Task Tiles_GoToTheirCard_NarrowPutsTabsOnTop()
    {
        await using var page = await OpenAsync("tab-connect");
        await page.WaitForAsync("document.querySelectorAll('#tab-connect .tile').length === 4 && document.querySelector('#phone')", "네 칸");
        await page.EvalAsync("[...document.querySelectorAll('.tile')].find(t => t.textContent.includes('MCP')).click()");
        await page.WaitForAsync("document.activeElement.closest('.s-card')?.id === 'mcp' && document.querySelector('#mcp').getBoundingClientRect().top < innerHeight", "MCP 카드로");
        const string beside = "document.querySelector('.cat-nav').getBoundingClientRect().right <= document.querySelector('.set-body').getBoundingClientRect().left";
        Assert.True(await page.EvalAsync<bool>(beside));
        await page.ResizeAsync(390, 800);
        await page.WaitForAsync($"innerWidth === 390 && !({beside})", "위로");
        Assert.False(await page.EvalAsync<bool>("document.querySelector('.cat-sub').checkVisibility()"));
        // 아래로 내려도 분류가 화면 위에 붙어 있다
        await page.EvalAsync("document.querySelector('.page').scrollTop = 900");
        Assert.True(await page.EvalAsync<bool>("Math.abs(document.querySelector('.cat-nav').getBoundingClientRect().top - document.querySelector('.page').getBoundingClientRect().top) < 2"));
        page.AssertNoErrors();
    }
}
