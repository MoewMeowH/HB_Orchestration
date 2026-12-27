using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>답 다루기를 실제 브라우저로: 표 붙여 넣기 · 고른 글 인용 · 답 아래 단추.</summary>
public sealed class ReactAnswerToolsTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Input = "document.querySelector('#text')";
    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();

    private Task<ChatPage> OpenAsync(Room room, int width = 1440, string query = "") => browser.OpenAsync(app.NewUrl("/Room/" + room.Id + query), width, 900, "#text");
    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name + ".png"));
    }

    /// <summary>복사한 HTML을 입력칸에 붙인다. 화면이 받아 처리했으면 true, 브라우저에 맡겼으면 false.</summary>
    private static Task<bool> PasteAsync(ChatPage page, string html) => page.EvalAsync<bool>($$"""
        (() => { const t = {{Input}}, d = new DataTransfer(); t.focus(); d.setData('text/html', {{Js(html)}}); d.setData('text/plain', '글자');
          return !t.dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()
        """);

    private static async Task<string> PastedAsync(ChatPage page, string html)
    {
        await TypeAsync(page, "#text", "");
        Assert.True(await PasteAsync(page, html));
        return await page.EvalAsync<string>($"{Input}.value");
    }

    [ReactFact]
    public async Task Paste_TableBecomesMarkdown()
    {
        await using var page = await OpenAsync(app.Room("표"));
        // 엑셀 모양: 합친 칸 · 칸 안 줄바꿈(뒤에 들여쓰기) · 숨은 줄 · 스타일
        Assert.Equal("| 이름 | 값 | |\n| --- | --- | --- |\n| 가\\|나 | 1,234.50 | 첫 줄<br>둘째 |\n| | 둘 | |\n\n", await PastedAsync(page, """
            <html><head><style>td {color:red}</style></head><body><table><!--StartFragment--><col width=72>
            <tr><td>이름</td><td colspan=2>값</td></tr>
            <tr><td rowspan=2>가|나</td><td>1,234.50</td><td>첫 줄<br>
                둘째</td></tr>
            <tr><td>둘</td><td></td></tr>
            <tr style="display:none"><td width=72></td><td></td><td></td></tr>
            <!--EndFragment--></table></body></html>
            """));
        // 웹 모양: 앞뒤 글 · 여러 표 · 자리를 잡는 표 안의 표. 스크립트는 돌지도 글로 섞이지도 않고, 그림도 받지 않는다
        Assert.Equal("앞 **글**\n둘째 줄\n\n| a | b |\n| --- | --- |\n| 1 | 2 |\n\n사이\n\n| c |\n| --- |\n| 3 |\n\n뒤\n\n", await PastedAsync(page, """
            <script>window.bad = 1</script><p>앞 **글**<br>둘째 줄</p>
            <table><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>1<script>window.bad = 1</script></td><td>2<img src="/bad.png" onerror="window.bad = 1"></td></tr></tbody></table>
            <div>사이</div><table><tr><td><table><tr><th>c</th></tr><tr><td>3</td></tr></table></td></tr></table><p>뒤</p>
            """));
        // 합친 칸 아래의 빈 줄 · 숨은 줄까지 센 rowspan이 다음 줄의 칸을 밀지 않는다
        foreach (var between in new[] { "<tr></tr>", "<tr style='display:none'><td>숨음</td></tr>" })
            Assert.Equal("| 제목 | | |\n| --- | --- | --- |\n| a | b | c |\n\n", await PastedAsync(page, $"<table><tr><td colspan=3 rowspan=2>제목</td></tr>{between}<tr><td>a</td><td>b</td><td>c</td></tr></table>"));
        // 스타일 · &nbsp;로 들여 쓴 빈칸은 그대로, 빈칸뿐인 칸은 빈 칸
        Assert.Equal("| 1 |     if a  b: |\n| --- | --- |\n| 2 | \tx |\n|   안 | y z |\n| | 끝 |\n\n", await PastedAsync(page,
            "<table><tr><td>1</td><td style='white-space: pre-wrap'><span>    if</span> a  b:</td></tr><tr><td>2</td><td><pre>\tx</pre></td></tr><tr><td>&nbsp;&nbsp;안</td><td style='white-space: pre'><i style='white-space: normal'>y   z</i></td></tr><tr><td>&nbsp;</td><td>끝</td></tr></table>"));
        await Task.Delay(200);
        Assert.False(await page.EvalAsync<bool>("!!window.bad || performance.getEntriesByType('resource').some(r => r.name.includes('bad.png'))"));

        // 표가 없거나 한 칸짜리면 브라우저에 맡긴다
        foreach (var html in new[] { "<p>그냥 <b>글</b></p>", "<table><tr><td>한 칸</td></tr></table>" }) Assert.False(await PasteAsync(page, html));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Paste_Table_AtCaret_UndoAndLimits()
    {
        await using var page = await OpenAsync(app.Room("표 자리"));
        const string html = "<table><tr><td>a</td><td>b</td></tr></table>", table = "| a | b |\n| --- | --- |";
        await TypeAsync(page, "#text", "앞뒤");
        await page.EvalAsync($"{Input}.setSelectionRange(1, 1)");
        Assert.True(await PasteAsync(page, html));
        Assert.Equal($"앞\n\n{table}\n\n뒤", await page.EvalAsync<string>($"{Input}.value"));
        await page.EvalAsync("document.execCommand('undo')");
        Assert.Equal("앞뒤", await page.EvalAsync<string>($"{Input}.value"));

        // 너무 크면 바꾸지 않고 글자로 (브라우저가 붙인다) — 까닭을 알린다
        await TypeAsync(page, "#text", "");
        Assert.True(await PasteAsync(page, $"<table>{string.Concat(Enumerable.Repeat("<tr><td>a</td><td>b</td></tr>", 500))}</table>"));
        Assert.False(await PasteAsync(page, $"<table>{string.Concat(Enumerable.Repeat("<tr><td>a</td><td>b</td></tr>", 501))}</table>"));
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '표가 500줄을 넘어 글자로 붙였어요.'", "줄 상한");
        await TypeAsync(page, "#text", "");
        Assert.False(await PasteAsync(page, $"<table><tr>{string.Concat(Enumerable.Repeat("<td rowspan=400 colspan=1000>a</td>", 200))}</tr>{string.Concat(Enumerable.Repeat("<tr><td>b</td></tr>", 400))}</table>"));
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '표에 칸이 너무 많아 글자로 붙였어요.'", "칸 상한");
        await TypeAsync(page, "#text", "");
        Assert.False(await PasteAsync(page, $"<table><tr><td>{new string('가', 100_000)}</td><td>b</td></tr></table>"));
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '표로 바꾸면 100,000자를 넘어 글자로 붙였어요.'", "글자 상한");
        Assert.True(await PasteAsync(page, html));
        await page.WaitForAsync("!document.querySelector('.island .error-line')", "알림 사라짐");
        page.AssertNoErrors();
    }

    // ---- 고른 글 인용 ----

    /// <summary>글을 고르고(시작 · 끝은 [요소를 고르는 JS, 자리]) 그 말풍선의 우클릭 메뉴에서 '고른 글 인용'을 누른다. 항목이 없으면 false.</summary>
    private static async Task<bool> QuoteAsync(ChatPage page, string from, int start, string to, int end, string on = ".history .msg.conductor .body")
    {
        Assert.True(await page.EvalAsync<bool>($"(() => {{ const s = getSelection(); s.setBaseAndExtent({from}, {start}, {to}, {end}); const was = s.toString(); document.querySelector({Js(on)}).dispatchEvent(new MouseEvent('contextmenu', {{ bubbles: true, cancelable: true, clientX: 500, clientY: 300 }})); return s.toString() === was; }})()")); // 메뉴를 열어도 고른 것은 그대로
        await page.WaitForAsync("document.querySelector('.ctx-menu')", "메뉴");
        var there = await page.EvalAsync<bool>("[...document.querySelectorAll('.ctx-menu button')].some(b => b.textContent === '고른 글 인용')");
        if (there) await ClickAsync(page, ".ctx-menu button", "고른 글 인용");
        else await page.PressEscapeAsync();
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "메뉴 닫힘");
        return there;
    }

    private static Task CountTagsAsync(ChatPage page, int n) => page.WaitForAsync($"document.querySelectorAll('.island .tag').length === {n}", $"인용 {n}개");

    /// <summary>보내기를 가로채 보낸 글을 window.sent에 모은다. window.fail이면 서버가 거절한 것으로.</summary>
    private static Task CatchSendAsync(ChatPage page) => page.EvalAsync("""
        (() => { const real = fetch; window.sent = []; window.fail = false;
          window.fetch = (u, o) => { if (!String(u).includes('handler=Send')) return real(u, o); sent.push(o.body.get('text')); return (window.hold ?? Promise.resolve()).then(() => fail ? new Response('막힘', { status: 400 }) : new Response('{}')); }; })()
        """);

    [ReactFact]
    public async Task Quote_PickedText()
    {
        var room = app.Room("인용", ChatApp.User("물어본 말", 1), ChatApp.Conductor("첫 문단의 글.\n\n둘째 $x^2 + 1$ 끝.\n\n```cmd\necho hi\n```\n\n마지막 줄", 2));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.history .katex') && document.querySelector('.history .run-cmd')", "수식 · 실행 단추");
        const string first = "document.querySelector('.history .msg.conductor .body > p').firstChild", asked = "document.querySelector('.history .msg.user .body > p').firstChild";
        await page.EvalAsync("window.ps = document.querySelectorAll('.history .msg.conductor .body > p'); 0");

        Assert.True(await QuoteAsync(page, first, 0, first, 3));
        await CountTagsAsync(page, 1);
        Assert.True(await QuoteAsync(page, first, 0, first, 3)); // 같은 것은 한 번만
        await CountTagsAsync(page, 1);
        // 두 말풍선에 걸쳐 골랐으면 우클릭한 쪽 글만 — 이름 줄 · 단추 글자는 섞이지 않는다
        Assert.True(await QuoteAsync(page, asked, 1, first, 5));
        Assert.True(await QuoteAsync(page, asked, 1, first, 5, ".history .msg.user .body"));
        // 수식은 가운데서 끊어 골라도 원래 글로, 코드 블록의 단추 글자는 빠진다
        Assert.True(await QuoteAsync(page, "ps[1].firstChild", 0, "ps[1].querySelector('.katex-html').querySelector('.mord')", 0));
        Assert.True(await QuoteAsync(page, "ps[1].lastChild", 0, "ps[2].firstChild", 3));
        await CountTagsAsync(page, 5);
        await ShotAsync(page, "quotes");
        // 이름 줄만 고르면 항목이 없다
        Assert.False(await QuoteAsync(page, "document.querySelector('.history .msg.conductor .who b').firstChild", 0, "document.querySelector('.history .msg.conductor .who .when').firstChild", 2));
        Assert.True(await QuoteAsync(page, "ps[2].firstChild", 0, "ps[2].firstChild", 2));
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '인용은 한 말에 5개까지예요.'", "상한");
        await CountTagsAsync(page, 5);

        await CatchSendAsync(page);
        await TypeAsync(page, "#text", "이건 뭐야?");
        await page.EvalAsync("window.fail = true; 0");
        await ClickAsync(page, ".island-acts .primary");
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '막힘'", "거절");
        await CountTagsAsync(page, 5); // 못 보냈으면 그대로 돌아온다
        // 보내는 사이 새로 단 인용은 못 보낸 것과 합쳐진다 — 같은 것은 한 번만, 5개를 넘으면 빼야 보낸다
        await page.EvalAsync("window.hold = new Promise(r => window.letGo = r); 0");
        await ClickAsync(page, ".island-acts .primary");
        await CountTagsAsync(page, 0);
        Assert.True(await QuoteAsync(page, first, 0, first, 3));
        Assert.True(await QuoteAsync(page, "ps[2].firstChild", 0, "ps[2].firstChild", 2));
        await CountTagsAsync(page, 2);
        await page.EvalAsync("window.letGo(); 0");
        await CountTagsAsync(page, 6);
        await ClickAsync(page, ".island-acts .primary");
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '인용은 한 말에 5개까지예요. 빼고 다시 보내세요.'", "넘으면 보내지 않음");
        await page.EvalAsync("window.fail = false; document.querySelectorAll('.island .tag .chip-x')[5].click()");
        await CountTagsAsync(page, 5);
        await page.EvalAsync("document.querySelector('.island .tag .chip-x').click()");
        await CountTagsAsync(page, 4);
        await ClickAsync(page, ".island-acts .primary");
        await CountTagsAsync(page, 0);
        var text = await page.EvalAsync<string>("sent[2].replace(/\\(\\d\\d-\\d\\d \\d\\d:\\d\\d\\)/g, '(때)')");
        Assert.Equal("> 지휘자 (때):\n> 첫 문단의\n\n> 나 (때):\n> 어본 말\n\n> 지휘자 (때):\n> 둘째 $x^2 + 1$\n\n> 지휘자 (때):\n> 끝.\n> \n> echo hi\n> \n> 마지막\n\n이건 뭐야?", text);
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Quote_LongAndOldDraft()
    {
        var room = app.Room("긴 인용", ChatApp.User("물음", 1), ChatApp.Conductor(new string('가', 1999) + "😀" + new string('가', 499), 2));
        await using var page = await OpenAsync(room);
        const string all = "document.querySelector('.history .msg.conductor .body > p').firstChild";
        await page.WaitForAsync("document.querySelector('.history .msg.conductor .body > p')", "답");
        Assert.True(await QuoteAsync(page, all, 0, all, 2500));
        await page.WaitForAsync($"JSON.parse(sessionStorage.getItem('hbchat.draft.{room.Id}'))?.quotes?.[0]?.text === '가'.repeat(1999) + '…'", "2,000자까지 — 이모지는 가르지 않는다");
        // 인용이 하나이던 판에서 쓰던 초안
        await page.EvalAsync($"sessionStorage.setItem('hbchat.draft.{room.Id}', JSON.stringify({{ text: '쓰던 글', quote: {{ who: '나', when: '', text: '옛 인용' }}, attached: [], request: null }})); location.reload()");
        await page.WaitForAsync("document.querySelector('.island .tag')?.textContent.includes('나: 옛 인용') && document.querySelector('#text').value === '쓰던 글'", "옛 초안");
        page.AssertNoErrors();
    }

    // ---- 답 아래 단추 ----

    [ReactFact]
    public async Task AskButtons_UnderLastAnswer_SendRightAway()
    {
        var room = app.Room("단추", ChatApp.User("물음", 1), ChatApp.Conductor("앞 답", 2), ChatApp.User("또 물음", 3), ChatApp.Conductor("마지막 답", 4));
        await using var page = await OpenAsync(room);
        const string buttons = "[...document.querySelectorAll('.answer-acts button')]";
        await page.WaitForAsync($"{buttons}.map(b => b.textContent).join('|') === '더 쉽게|더 짧게|그림으로'", "단추 셋");
        Assert.True(await page.EvalAsync<bool>("document.querySelector('.answer-acts').closest('.msg').textContent.includes('마지막 답')"));
        await ShotAsync(page, "asks");
        await TypeAsync(page, "#text", "쓰던 글");
        await CatchSendAsync(page);
        await page.EvalAsync($"window.fail = true; {buttons}[0].click()");
        await page.WaitForAsync($"document.querySelector('.island .error-line')?.textContent === '막힘' && {buttons}.every(b => !b.disabled)", "거절되면 다시 누를 수 있다");
        await page.EvalAsync($"window.fail = false; {buttons}[2].click()");
        await page.WaitForAsync($"{buttons}.every(b => b.disabled)", "누른 뒤 잠김");
        await page.EvalAsync($"{buttons}[1].click()");
        Assert.Equal("방금 답을 더 쉽게 설명해 줘.|방금 답을 그림(도표)으로 보여 줘.", await page.EvalAsync<string>("sent.join('|')"));
        Assert.Equal("쓰던 글", await page.EvalAsync<string>($"{Input}.value"));
        await page.WaitForAsync($"{buttons}.every(b => !b.disabled)", "도는 것을 보지 못했으면 다시 풀림");
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task AskButtons_HideWhileBusy_MoveToNewAnswer()
    {
        var room = app.Room("단추 자리", ChatApp.User("물음", 1), ChatApp.Conductor("앞 답", 2));
        await using var page = await OpenAsync(room, query: "?view=mini");
        await page.WaitForAsync("document.querySelectorAll('.answer-acts').length === 1", "미니 창에도");
        await page.EvalAsync("window.wrong = 0; new MutationObserver(() => { if (document.querySelector('.island-acts .danger') && document.querySelector('.answer-acts')) wrong++; }).observe(document.body, { childList: true, subtree: true })");
        Assert.Null(Hub.Send(room.Id, "say 2"));
        await page.WaitForAsync("document.querySelector('.answer-acts')?.closest('.msg').textContent.includes('say-2') && document.querySelectorAll('.answer-acts').length === 1", "새 답으로", ChatPage.TurnWait);
        Assert.Equal(0, await page.EvalAsync<int>("wrong"));

        // 마지막이 내 말이거나 휴지통이면 없다
        await using var mine = await OpenAsync(app.Room("내 말", ChatApp.User("물음", 1), ChatApp.Conductor("답", 2), ChatApp.User("답 없는 말", 3)));
        await mine.WaitForAsync("document.querySelector('.history')?.textContent.includes('답 없는 말') && document.querySelector('.island .switch-chip')", "내 말");
        Assert.False(await mine.EvalAsync<bool>("!!document.querySelector('.answer-acts')"));
        page.AssertNoErrors();
    }
}
