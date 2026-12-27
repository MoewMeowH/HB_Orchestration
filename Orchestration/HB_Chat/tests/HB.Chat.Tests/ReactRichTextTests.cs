using HB.Chat;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>말풍선의 코드 색칠 · 수식 · 강조 상자 (실제 브라우저).</summary>
public sealed class ReactRichTextTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private Task<ChatPage> OpenAsync(Room room) => browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, ".history .msg");
    private static string Block(string kind, string text) => $"```{kind}\n{text}\n```";
    private static async Task<string[]> ListAsync(ChatPage page, string selector, string map) =>
        [.. (await page.EvalAsync($"[...document.querySelectorAll('{selector}')].map({map})"))!.AsArray().Select(n => (string?)n ?? "null")];

    /// <summary>언어가 적힌 아는 코드만 칠한다. 글은 그대로라 복사 · 실행 단추가 읽는 것이 바뀌지 않는다. 너무 긴 것은 칠하지 않는다(화면이 멈춘다).</summary>
    [ReactFact]
    public async Task Code_ColoredOnlyWhenLanguageIsKnown_TextUnchanged()
    {
        const string Code = "// 설명 <b>\nint HpMax = \"a&b\".Length;";
        var room = app.Room("색칠", ChatApp.User(Block("cs", "var mine = 1;"), 0), ChatApp.Conductor(string.Join("\n\n",
            Block("&nbsp;", "빈칸"), Block("csharp", Code), Block("cmd", "echo hi"), Block("powershell", "$env:TEMP"), Block("없는언어", "var a = 1;"), Block("", "var b = 1;"), Block("widget", "<b>c</b>"),
            Block("js", string.Concat(Enumerable.Repeat("a = 1;\n", 3000))), Block("js", string.Concat(Enumerable.Repeat("b = 1; ", 300))), Block("js", new string('c', 301))), 1));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.msg.user .hljs-keyword') && document.querySelector('.msg.conductor .hljs-built_in')", "색칠");
        Assert.Equal(["csharp", "cmd", "powershell"], await ListAsync(page, ".msg.conductor .hljs", "c => c.className.match(/language-(\\S+)/)[1]"));
        Assert.Equal(Code + "\n", await page.EvalAsync<string>("document.querySelector('.msg.conductor .language-csharp').textContent"));
        Assert.Equal("// 설명 <b>", await page.EvalAsync<string>("document.querySelector('.msg.conductor .hljs-comment').textContent"));
        Assert.Equal(0, await page.EvalAsync<int>("document.querySelectorAll('.msg.conductor pre b').length"));

        await page.EvalAsync("navigator.clipboard.writeText = t => { window.copied = t; return Promise.resolve(); }");
        await page.WaitForAsync("document.querySelector('.msg.conductor pre .copy')", "복사 단추");
        await ClickAsync(page, ".msg.conductor pre:has(.language-csharp) .copy");
        Assert.Equal(Code + "\n", await page.EvalAsync<string>("window.copied"));
        Assert.Equal(1, await page.EvalAsync<int>("document.querySelectorAll('pre.cmd .run-cmd').length"));
        page.AssertNoErrors();
    }

    /// <summary>수식을 그린다. 틀린 식 · 매크로 · 너무 긴 식 · 안 닫힌 블록과 내 글은 쓴 그대로 둔다.</summary>
    [ReactFact]
    public async Task Math_Drawn_OrLeftAsWritten()
    {
        string[] raw = ["$\\frac{a$", "$\\def\\a{b}\\a$", "$" + new string('x', 2001) + "$", "$" + new string('{', 120) + "x" + new string('}', 120) + "$", "$\\includegraphics{https://a.b/c.png}$"];
        var deep = string.Concat(Enumerable.Repeat("\\sqrt{", 60)) + "x" + new string('}', 60);
        var room = app.Room("수식", ChatApp.User("내 $x$ 글", 0), ChatApp.Conductor(
            $"식 $E = mc^2$는\n\n$$a = \\frac{{b}}{{c}}$$\n\n$$\n\\sum_{{i=1}}^n i\n$$\n\n{string.Join(" 뒤 ", raw)} 뒤 ${deep}$\n\n$$\n안 닫힘", 1));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelectorAll('.math .katex').length === 3", "그린 식 셋");
        Assert.Equal(["$E = mc^2$", "$$a = \\frac{b}{c}$$", "$$\n\\sum_{i=1}^n i\n$$"], await ListAsync(page, ".math > .tex", "t => t.textContent"));
        Assert.Equal(["false", "true", "true"], await ListAsync(page, ".math:has(.tex)", "m => String(!!m.querySelector('.katex-display'))"));
        string[] left = [.. raw, $"${deep}$", "$$\n안 닫힘\n"];
        Assert.Equal(left, await ListAsync(page, ".math:not(:has(.tex))", "m => m.textContent"));
        Assert.Equal("내 $x$ 글", await page.EvalAsync<string>("document.querySelector('.msg.user .body').textContent.trim()"));
        Assert.Equal(0, await page.EvalAsync<int>("document.querySelectorAll('.msg.conductor .body img').length"));
        Assert.True(await page.EvalAsync<bool>("document.fonts.ready.then(() => document.fonts.check('16px KaTeX_Main') && [...document.fonts].some(f => f.family === 'KaTeX_Main' && f.status === 'loaded'))"));
        Assert.Equal("clip", await page.EvalAsync<string>("getComputedStyle(document.querySelector('.math')).overflowX")); // 키운 식이 승인 단추를 덮지 못한다
        page.AssertNoErrors();
    }

    /// <summary>말풍선보다 넓은 한 덩어리 식은 제 줄에서 굴린다. 줄을 나눌 수 있는 긴 식과 짧은 식은 글줄에 그대로.</summary>
    [ReactFact]
    public async Task Math_WiderThanBubble_Scrolls()
    {
        var room = app.Room("넓은 수식", ChatApp.User("q", 0), ChatApp.Conductor(
            $"값은 $\\frac{{\\text{{{new string('가', 120)}}}}}{{2}}$이고 ${string.Concat(Enumerable.Repeat("x+", 200))}x$ · $\\sqrt{{x_1^2}}$ · $\\frac{{a}}{{b}}$", 1));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelectorAll('.math .katex').length === 4", "그린 식");
        Assert.Equal(["true", "false", "false", "false"], await ListAsync(page, ".math", "m => { m.scrollLeft = 50; return String(m.scrollLeft === 50); }"));
        page.AssertNoErrors();
    }

    /// <summary>한 말에 식이 너무 많으면 앞의 것만 그린다 — 식 1만 자, 그린 HTML 100만 자까지.</summary>
    [ReactFact]
    public async Task Math_StopsAtLimitPerMessage()
    {
        string light = $"${new string('x', 1000)}$", heavy = $"${string.Concat(Enumerable.Repeat("x+", 499))}xy$"; // 둘 다 1,000자, 그린 HTML은 네 배쯤 차이
        static string Twelve(string tex) => string.Join("\n\n", Enumerable.Repeat(tex, 12));
        var room = app.Room("많은 수식", ChatApp.User("q", 0), ChatApp.Conductor(Twelve(light), 1), ChatApp.Conductor(Twelve(heavy), 2), ChatApp.Conductor(light, 3));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.msg:last-child .katex')", "다음 말의 식");
        Assert.Equal(["10", "6", "1"], await ListAsync(page, ".msg.conductor", "m => String(m.querySelectorAll('.math .katex').length)"));
    }

    /// <summary>답장 인용에는 그린 식 대신 원래 $…$ 글이 들어가고, 화면의 식은 그대로다.</summary>
    [ReactFact]
    public async Task Quote_TakesMathAsWritten()
    {
        var room = app.Room("수식 인용", ChatApp.User("q", 0), ChatApp.Conductor("식 $\\frac{a}{b}$는\n\n$$\nx\n$$\n\n끝", 1));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelectorAll('.math .katex').length === 2", "그린 식");
        await ClickAsync(page, ".history .msg.conductor .reply");
        await page.WaitForAsync("document.querySelector('.tag')", "인용 칩");
        await page.EvalAsync("(() => { const real = fetch; window.fetch = (u, o) => { if (String(u).includes('handler=Send')) { window.sent = o.body.get('text'); return new Promise(() => {}); } return real(u, o); }; })()");
        await TypeAsync(page, "#text", "이건?");
        await page.EvalAsync("document.querySelector('#text').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }))");
        await page.WaitForAsync("window.sent", "보낸 글");
        Assert.Matches(@"\A> 지휘자 \(.+\):\n> 식 \$\\frac\{a\}\{b\}\$는\n(?:> ?\n)*> \$\$\n> x\n> \$\$\n(?:> ?\n)*> 끝\n\n이건\?\z", await page.EvalAsync<string>("window.sent"));
        Assert.True(await page.EvalAsync<bool>("[...document.querySelectorAll('.math')].every(m => !m.querySelector('.tex').checkVisibility() && m.querySelector('.katex').checkVisibility())"));
    }

    /// <summary>방 안 찾기는 코드 색 · 굵은 글씨에 끊긴 말도 칠한다. 다른 문단과는 잇지 않는다.</summary>
    [ReactTheory]
    [InlineData("int hpmax = 10", "int HpMax = 10")]
    [InlineData("a.cs 파일", "a.cs 파일")]
    [InlineData("짝글자", "")]
    public async Task Find_PaintsAcrossColorAndBold(string word, string painted)
    {
        var room = app.Room("끊긴 말 " + word, ChatApp.User("q", 0), ChatApp.Conductor(Block("cs", "class A {\n    int HpMax = 10;\n}") + "\n\n**a.cs** 파일 a.cs 파일\n\n- 짝\n- 글자", 1));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.hljs-number')", "색칠");
        await page.EvalAsync("document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'f', code: 'KeyF', ctrlKey: true, bubbles: true, cancelable: true }))");
        await page.WaitForAsync("document.querySelector('.find .field')", "찾기 띠");
        await TypeAsync(page, ".find .field", word);
        await page.WaitForAsync("/없어요|개$/.test(document.querySelector('.find-count').textContent)", "결과");
        await page.EvalAsync("document.querySelector('.find .field').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }))");
        if (painted.Length > 0) await page.WaitForAsync("CSS.highlights.has('find')", "칠");
        Assert.Equal(painted, await page.EvalAsync<string>("[...(CSS.highlights.get('find') ?? [])].map(String).join()"));
        page.AssertNoErrors();
    }

    /// <summary>색칠 라이브러리를 처음 받는 사이에 찾은 말로 가도, 다 그린 뒤 칠이 남고 그 글이 보인다.</summary>
    [ReactFact]
    public async Task Find_StaysPainted_WhenColorComesLate()
    {
        var room = app.Room("늦은 색칠", [ChatApp.User("q", 0), ChatApp.Conductor(Block("cs", string.Concat(Enumerable.Repeat("// 줄\n", 100)) + "int HpMax = 10;"), 1),
            .. Enumerable.Range(0, 30).SelectMany(i => new[] { ChatApp.User($"묻기 {i}", 2 + i), ChatApp.Conductor($"답 {i}\n\n둘째 줄", 2 + i) })]);
        await using var page = await OpenAsync(room);
        Assert.Equal(0, await page.EvalAsync<int>("document.querySelectorAll('pre').length")); // 아직 받지 않은 앞 말
        await page.EvalAsync("document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'f', code: 'KeyF', ctrlKey: true, bubbles: true, cancelable: true }))");
        await page.WaitForAsync("document.querySelector('.find .field')", "찾기 띠");
        await TypeAsync(page, ".find .field", "int hpmax = 10");
        await page.WaitForAsync("/개$/.test(document.querySelector('.find-count').textContent)", "결과");
        await page.EvalAsync("document.querySelector('.find .field').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }))");
        await page.WaitForAsync("document.querySelector('.hljs-number')", "늦은 색칠");
        await page.WaitForAsync("[...(CSS.highlights.get('find') ?? [])].map(String).join() === 'int HpMax = 10'", "남은 칠");
        Assert.True(await page.EvalAsync<bool>("(() => { const at = [...CSS.highlights.get('find')][0].getBoundingClientRect(), box = document.querySelector('.feed').getBoundingClientRect(); return at.top >= box.top && at.bottom <= box.bottom; })()"));
        page.AssertNoErrors();
    }
}
