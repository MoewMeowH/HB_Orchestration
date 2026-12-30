using HB.Chat;
using HB.Orchestration.Shared;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>"기록" 화면 (실행 · 상세 · 판정) — 넓은 창과 좁은 창.</summary>
public sealed class ReactRecordsTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    /// <summary>기록 화면에서 가로로 넘친 것들 (안에서 따로 구르는 칸 속은 빼고).</summary>
    internal const string Wide = "(() => { const right = document.querySelector('.rec').getBoundingClientRect().right + 1; return [...document.querySelectorAll('.rec *')].filter(e => e.checkVisibility() && !e.closest('.out, .rec-file, .md pre') && e.getBoundingClientRect().right > right).map(e => e.outerHTML.slice(0, 80)).join('|'); })()";

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "light", "dark" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"records-{name}-{theme}.png"));
        }
    }

    [ReactTheory]
    [InlineData(1440, 1)]
    [InlineData(384, 2)]
    public async Task List_Filters_OpensCall_AndComesBackToTheSamePlace(int width, int n)
    {
        var log = Path.Combine(app.Dir, "calls.jsonl");
        Directory.CreateDirectory(Path.Combine(app.Dir, "ws", "src"));
        File.WriteAllText(Path.Combine(app.Dir, "ws", "src", "긴파일.cs"), string.Concat(Enumerable.Range(1, 80).Select(i => $"줄 {i} " + new string('x', 200) + "\n")));
        File.WriteAllText(Path.Combine(app.Dir, "ws", "src", "큰파일.cs"), string.Concat(Enumerable.Range(1, 900).Select(i => $"큰 줄 {i} " + new string('y', 60) + "\n")));
        app.McpContext("""{"MaxFileBytes":30000}""");
        var mode = "mode_" + width;
        for (var i = 0; i < 70; i++)
            await CallLog.AppendAsync(new CallRecord
            {
                Id = $"w{width}n{i}", Timestamp = DateTimeOffset.Now.AddMinutes(-3 * i), Tool = mode, Model = "gpt-6.1", Agent = i % 2 == 0 ? "codex_cli_sol" : "agy_cli_neon", Provider = i % 2 == 0 ? "codex" : "agy", Role = "Reviewer",
                Prompt = $"보낸 글 {i}", RunId = $"ee{n}{i:0000000}", Step = 1, Success = i != 4, ErrorKind = i == 4 ? "Refused" : null, Error = i == 4 ? "거절됨 " + new string('가', 300) : null, Response = $"# 답\n\n본문 {i}\n\n[밖](https://example.com/)",
                Reason = $"까닭 {i} " + new string('긴', i % 7 * 20), ElapsedMs = 61_000, InputTokens = 1_091_497, OutputTokens = 3960, CachedInputTokens = 979_000, ProjectDir = Path.Combine(app.Dir, "ws"), Context = ["src/긴파일.cs:60-62", "src/큰파일.cs:850-860", "src/없는파일.cs"],
            }, log);

        await using var page = await browser.OpenAsync(app.NewUrl("/"), width, 800, ".side-foot");
        if (width < 760) await page.EvalAsync("document.querySelector('.sidebar').checkVisibility() || [...document.querySelectorAll('button')].find(b => b.textContent.includes('방 목록')).click()");
        await ClickAsync(page, ".side-foot a[href='/Runs']");
        await page.WaitForAsync("location.pathname === '/Runs' && document.querySelectorAll('.run').length > 0", "목록");
        await page.EvalAsync($"(() => {{ const s = document.querySelector('.rec-tools select'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, '{mode}'); s.dispatchEvent(new Event('change', {{ bubbles: true }})); }})()");
        await page.WaitForAsync($"location.search === '?mode={mode}' && document.querySelector('.rec-count')?.textContent.startsWith('실행 70개') && document.querySelectorAll('.run').length === 60", "고른 모드만 60개");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"list-{width}");

        await ClickAsync(page, ".rec-more");
        await page.WaitForAsync("document.querySelectorAll('.run').length === 70 && !document.querySelector('.rec-more')", "더 보기");
        await page.EvalAsync("document.querySelectorAll('.run')[65].scrollIntoView({ block: 'center' })");
        var top = await page.EvalAsync<double>("document.querySelector('.page').scrollTop");
        Assert.True(top > 1000);
        await page.EvalAsync("document.querySelectorAll('.run-main')[65].click()");
        await page.WaitForAsync($"location.pathname === '/Runs/w{width}n65' && document.querySelector('.call .md')?.textContent.includes('본문 65')", "상세");
        Assert.Equal(0, await page.EvalAsync<double>("document.querySelector('.page').scrollTop"));
        await page.EvalAsync("[...document.querySelectorAll('.rec-fold > summary')].find(s => s.textContent.startsWith('보낸 요청')).click()");
        await page.WaitForAsync("document.querySelector('.rec-fold[open] .out')?.textContent === '보낸 글 65'", "보낸 요청");
        await page.EvalAsync("[...document.querySelectorAll('.rec-fold > summary')].find(s => s.textContent.startsWith('붙인 코드')).click()");
        await page.WaitForAsync("document.querySelector('.rec-fold .rec-fold > summary')", "파일 이름");
        Assert.Contains("없는파일.cs 파일이 없습니다", await page.EvalAsync<string>("document.querySelector('.call').textContent"));
        await ClickAsync(page, ".rec-fold .rec-fold > summary");
        await page.WaitForAsync("(b => b && b.scrollTop > 0 && b.textContent.includes('줄 61'))(document.querySelector('.rec-file'))", "보낸 줄로 내려가 있다");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"call-{width}");
        await ClickAsync(page, ".rec-fold .rec-fold .link", "Rider로 열기");
        for (var i = 0; i < 50 && app.Opened.IsEmpty; i++) await Task.Delay(100);
        Assert.True(app.Opened.TryDequeue(out var opened));
        Assert.Contains("--line 60 ", opened.Args);
        await page.EvalAsync("[...document.querySelectorAll('.rec-fold .rec-fold > summary')].find(s => s.textContent.includes('큰파일')).click()");
        await page.WaitForAsync("document.querySelector('.call').textContent.includes('보낸 850줄은 그 뒤에 있어요')", "잘린 뒤쪽을 보냈다");
        Assert.DoesNotContain("줄이 없어요", await page.EvalAsync<string>("document.querySelector('.call').textContent"));

        await page.EvalAsync("history.back()");
        await page.WaitForAsync($"location.search === '?mode={mode}' && document.querySelectorAll('.run').length === 70 && Math.abs(document.querySelector('.page').scrollTop - {top}) < 2", "보던 자리");
        await ClickAsync(page, ".rec-tools .btn", "실패만");
        await page.WaitForAsync("document.querySelectorAll('.run').length === 1 && document.querySelector('.run-bad').textContent.includes('Refused')", "실패만");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ClickAsync(page, ".rec-count .link");
        await page.WaitForAsync("location.search === ''", "조건 지우기");
        await TypeAsync(page, ".rec-tools input", "까닭 33");
        await page.WaitForAsync("decodeURIComponent(location.search.replaceAll('+', ' ')) === '?q=까닭 33' && document.querySelectorAll('.run').length > 0 && [...document.querySelectorAll('.run-about')].every(e => e.textContent.startsWith('까닭 33'))", "찾기");

        // 글을 치자마자 실행을 누르면 상세가 그대로 있고, 돌아오면 그 글로 찾는다
        await TypeAsync(page, ".rec-tools input", "까닭 34");
        await ClickAsync(page, ".run-main");
        await page.WaitForAsync("document.querySelector('.call .md')", "상세");
        await Task.Delay(600);
        Assert.Equal("/Runs/" + $"w{width}n33", await page.EvalAsync<string>("location.pathname"));
        await page.EvalAsync("history.back()");
        await page.WaitForAsync("decodeURIComponent(location.search.replaceAll('+', ' ')) === '?q=까닭 34' && document.querySelectorAll('.run').length > 0 && [...document.querySelectorAll('.run-about')].every(e => e.textContent.startsWith('까닭 34'))", "돌아와서 찾기");
        await page.EvalAsync("history.back()");
        await page.WaitForAsync("location.pathname === '/'", "거르기는 뒤로 가기에 쌓이지 않는다");
        page.AssertNoErrors();
    }

    /// <summary>방의 실행 줄에서 열면 그 방으로 돌아가고, 판정에서 열면 그 호출이 열린다.</summary>
    [ReactFact]
    public async Task Call_FromRoom_GoesBackToRoom_AndVerdictsOpenCalls()
    {
        var room = await RunRecords.RoomAsync(app, "실행한 방", "ff00000001", two: true);
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, ".run-start a");
        await ClickAsync(page, ".run-start a", "호출 상세");
        await page.WaitForAsync($"location.pathname === '/Runs/cff000000011' && location.search === '?room={room.Id}' && document.querySelectorAll('.verdict').length === 4", "상세와 판정");
        await ShotAsync(page, "call-room");
        await ClickAsync(page, ".call-steps a:nth-child(2)");
        await page.WaitForAsync("location.pathname === '/Runs/cff000000012' && document.querySelector('.call .md')?.textContent.includes('의견 1')", "다른 단계");
        await ClickAsync(page, ".call > p > a", "← 실행한 방");
        await page.WaitForAsync($"location.pathname === '/Room/{room.Id}' && document.querySelector('.run-start')", "방");

        await ClickAsync(page, ".side-foot a[href='/Runs']");
        await page.WaitForAsync("document.querySelector('.rec-tabs')", "기록");
        await ClickAsync(page, ".rec-tabs a", "판정");
        await page.WaitForAsync("location.pathname === '/Verdicts' && document.querySelector('.rec-tools button')", "판정");
        await ClickAsync(page, ".rec-tools button", "전체");
        await page.WaitForAsync("document.querySelectorAll('.verdict').length > 0 && document.querySelectorAll('.rates li').length > 0", "모든 기간");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, "verdicts");
        await ClickAsync(page, ".verdict a");
        await page.WaitForAsync("location.pathname.startsWith('/Runs/cff0000000') && document.querySelector('.call .call-part')", "판정한 호출");
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task MissingCall_SaysSo()
    {
        await using var page = await browser.OpenAsync(app.NewUrl("/Runs/none"), 1000, 700, ".rec");
        await page.WaitForAsync("document.querySelector('.call .error-line')?.textContent.includes('기록에 없는 호출')", "없는 호출");
        await ClickAsync(page, ".call > p > a", "← 실행 목록");
        await page.WaitForAsync("location.pathname === '/Runs' && document.querySelector('.rec-count, .rec .muted')", "목록");
    }
}
