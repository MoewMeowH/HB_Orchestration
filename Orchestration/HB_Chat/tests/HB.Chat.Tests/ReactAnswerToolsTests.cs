using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>답 다루기를 실제 브라우저로: 표 붙여 넣기.</summary>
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
        Assert.False(await PasteAsync(page, $"<table><tr><td>{new string('가', 100_000)}</td><td>b</td></tr></table>"));
        await page.WaitForAsync("document.querySelector('.island .error-line')?.textContent === '표로 바꾸면 100,000자를 넘어 글자로 붙였어요.'", "글자 상한");
        Assert.True(await PasteAsync(page, html));
        await page.WaitForAsync("!document.querySelector('.island .error-line')", "알림 사라짐");
        page.AssertNoErrors();
    }
}
