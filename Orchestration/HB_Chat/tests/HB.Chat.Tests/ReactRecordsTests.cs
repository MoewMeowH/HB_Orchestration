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

    /// <summary>세션 목록 → 대화(실행이 있던 자리) → 보던 자리. 이 앱의 방은 방으로 간다.</summary>
    [ReactTheory]
    [InlineData(1440, 1)]
    [InlineData(384, 2)]
    public async Task Sessions_ListFillsIn_OpensTalkAtTheRun_AndRoomsOpenAsRooms(int width, int n)
    {
        var log = Path.Combine(app.Dir, "calls.jsonl");
        var (run, dir, talk) = ($"ab0000000{n}", $@"F:\outside{width}", n * 100_000 + 60);
        var day = new DateTime(2027, 1, n, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i < 60; i++) SessionRecords.Write(app, SessionRecords.Id(n * 100_000 + i), dir, day.AddMinutes(i), ChatApp.User($"밖에서 연 세션 {i} " + new string('긴', i % 5 * 30), 0), ChatApp.Conductor("답", 1));
        await CallLog.AppendAsync(new CallRecord { Id = "c" + run, Timestamp = ChatApp.Base.AddSeconds(11), Tool = "run_mode", Mode = "review_main", Model = "m", Agent = "codex_cli_sol", Prompt = "p", RunId = run, Step = 1, Success = true, Response = "외부 에이전트의 답", ProjectDir = dir }, log);
        List<string> lines = [.. Enumerable.Range(0, 260).Select(i => i % 2 == 0 ? ChatApp.User($"물음 {i}", i) : ChatApp.Conductor($"답 {i}\n\n```\n{new string('x', 400)}\n```", i))];
        lines.InsertRange(100, [SessionRecords.Guides(99, (@"F:\outside\아주 긴 폴더 이름\" + new string('a', 90) + @"\CLAUDE.md", "지침")), ChatApp.Tool("mcp__hb-orchestration__run_mode", new() { ["mode"] = "review_main" }, 99), ChatLines.Result("t99", $"runId: {run}\n답", 100)]);
        lines.Add("{깨진 줄");
        SessionRecords.Write(app, SessionRecords.Id(talk), dir, day.AddMinutes(60), [.. lines]);
        var room = app.Room("앱의 방 " + width, ChatApp.User("방에서 한 말", 1));
        File.SetLastWriteTimeUtc(app.TranscriptPath(room.SessionId), day.AddMinutes(61));

        await using var page = await browser.OpenAsync(app.NewUrl("/Runs"), width, 800, ".rec-tabs");
        await ClickAsync(page, ".rec-tabs a", "세션");
        await page.WaitForAsync("location.pathname === '/Sessions' && document.querySelectorAll('.run').length === 50 && !document.querySelector('.rec').textContent.includes('읽는 중')", "다 찬 목록");
        await page.EvalAsync($"(() => {{ const s = document.querySelector('.ses-tools select'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, {Js(dir)}); s.dispatchEvent(new Event('change', {{ bubbles: true }})); }})()");
        await page.WaitForAsync("location.search.startsWith('?folder=') && document.querySelector('.rec-count').textContent === '세션 60개'", "고른 폴더만");
        Assert.Contains("말 260 · 실행 1", await page.EvalAsync<string>("document.querySelector('.run').textContent"));
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"sessions-{width}");
        await page.EvalAsync("document.querySelectorAll('.run')[45].scrollIntoView({ block: 'center' })");
        var top = await page.EvalAsync<double>("document.querySelector('.page').scrollTop");
        await page.EvalAsync("document.querySelectorAll('.run-main')[45].click()");
        await page.WaitForAsync("document.querySelectorAll('.ses-talk .msg').length === 2", "짧은 대화");
        await page.EvalAsync("history.back()");
        await page.WaitForAsync($"document.querySelectorAll('.run').length === 50 && Math.abs(document.querySelector('.page').scrollTop - {top}) < 2", "보던 자리");
        await ClickAsync(page, ".ses-pages a", "다음 →");
        await page.WaitForAsync("document.querySelectorAll('.run').length === 10 && document.querySelector('.page').scrollTop === 0", "다음 쪽");

        // 실행에서 그 세션의 그 자리로
        await page.EvalAsync($"location.href = '/Runs/c{run}'; 0");
        await page.WaitForAsync("document.querySelector('.call .md')", "실행 상세");
        await ClickAsync(page, ".call a", "이 실행을 부른 세션");
        await page.WaitForAsync($"location.pathname === '/Sessions/{SessionRecords.Id(talk)}' && document.querySelector('#run-{run}')", "부른 세션");
        await page.WaitForAsync($"(t => t >= 0 && t < 300)(document.querySelector('#run-{run}').getBoundingClientRect().top)", "실행이 있던 자리");
        Assert.Contains("외부 에이전트의 답", await page.EvalAsync<string>("document.querySelector('.ses-talk').textContent"));
        Assert.Contains("알 수 없는 줄 1개", await page.EvalAsync<string>("document.querySelector('.ses').textContent"));
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"session-talk-{width}");
        await ClickAsync(page, ".ses-pages .link");
        await page.WaitForAsync("document.querySelector('.ses-talk').textContent.includes('물음 0')", "앞의 말 모두");
        await ClickAsync(page, ".ses-pages .link");
        await page.WaitForAsync("document.querySelector('.ses-talk').textContent.includes('답 259') && !document.querySelector('.ses-pages')", "뒤의 말 모두");
        Assert.Equal(262, await page.EvalAsync<int>("document.querySelectorAll('.ses-talk .msg, .ses-talk .system').length"));
        await page.EvalAsync("[...document.querySelectorAll('.rec-fold > summary')].forEach(s => s.parentElement.open || s.click())");
        await page.WaitForAsync("document.querySelector('.ses').textContent.includes('파일 없음')", "지침");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await page.EvalAsync("document.querySelector('.page').scrollTop = 0");
        await ShotAsync(page, $"session-{width}");
        await page.EvalAsync("history.back()");
        await page.WaitForAsync($"location.pathname === '/Runs/c{run}'", "찾는 화면은 남지 않는다");

        await page.EvalAsync("location.href = '/Sessions'; 0");
        await page.WaitForAsync("document.querySelector('.run .badge.on')", "방");
        await page.EvalAsync($"document.querySelector(\"a.run-main[href='/Room/{room.Id}']\").click()");
        await page.WaitForAsync($"location.pathname === '/Room/{room.Id}' && document.querySelector('.msg')", "방으로");
        await page.EvalAsync($"location.href = '/Sessions/{room.SessionId}'; 0");
        await page.WaitForAsync("document.querySelector('.ses .btn')?.textContent === '방 열기' && !document.querySelector('.ses-talk')", "방의 세션 정보");
        page.AssertNoErrors();
    }

    [ReactTheory]
    [InlineData(1440)]
    [InlineData(384)]
    public async Task AgentResults_AndContexts(int width)
    {
        foreach (var w in new[] { 1440, 384 }) // 보관은 30초에 한 번이라 두 폭의 것을 함께 만든다
            SessionRecords.Handback(app, SessionRecords.Id(900_000), "a" + w, "self-reviewer", "검토한 것 " + w, "## 결과\n<b>그대로</b> " + new string('w', 300), DateTimeOffset.Now.AddHours(-3));
        var used = System.Text.Json.Nodes.JsonNode.Parse(ChatApp.Conductor("답", 3))!;
        used["message"]!["model"] = "claude-opus-5-6";
        used["message"]!["usage"] = new System.Text.Json.Nodes.JsonObject { ["input_tokens"] = 350_000, ["output_tokens"] = 100 };
        var room = app.Room("많이 찬 방 " + width, ChatApp.User("읽어 줘", 1), ChatApp.Tool("Read", new() { ["file_path"] = @"F:\outside\" + new string('b', 120) + ".cs" }, 2), ChatLines.Result("t2", new string('가', 4000), 2), used.ToJsonString());
        app.Store.Update(room.Id, r => r with { LastRunAt = DateTimeOffset.Now, ContextWindow = 1_000_000 });

        await using var page = await browser.OpenAsync(app.NewUrl("/Sessions"), width, 800, ".call-steps");
        await page.WaitForAsync("document.querySelector('.call-steps .badge')", "기록 없음 알림");
        await ClickAsync(page, ".call-steps a[href*=agents]");
        await page.WaitForAsync($"document.querySelector('.rec').textContent.includes('검토한 것 {width}')", "결과 목록");
        await ClickAsync(page, ".rec-tools .btn", "기록 없음만");
        await page.WaitForAsync("location.search.includes('missing=true') && document.querySelector('.run')", "거르기");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"agents-{width}");
        await page.EvalAsync($"[...document.querySelectorAll('.run-main')].find(a => a.textContent.includes('검토한 것 {width}')).click()");
        await page.WaitForAsync("document.querySelector('.call .out')?.textContent.includes('<b>그대로</b>')", "넘긴 글");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await page.EvalAsync("history.back()");
        await page.WaitForAsync("location.search.includes('missing=true') && document.querySelector('.run')?.checkVisibility()", "거른 목록");

        await ClickAsync(page, ".call-steps a", "방 컨텍스트");
        await page.WaitForAsync($"document.querySelector('.rec').textContent.includes('많이 찬 방 {width}')", "방");
        await ShotAsync(page, $"contexts-{width}");
        await page.EvalAsync($"[...document.querySelectorAll('.run-main')].find(a => a.textContent.includes('많이 찬 방 {width}')).click()");
        await page.WaitForAsync("document.querySelector('.ctx-legend') && document.querySelector('.ctx-tips')", "무엇이 채웠나");
        await ClickAsync(page, ".call-part .link", "모두 펼치기");
        await page.WaitForAsync("document.querySelector('.rec-fold[open] .ctx-items li')", "항목");
        Assert.Equal("", await page.EvalAsync<string>(Wide));
        await ShotAsync(page, $"context-{width}");
        page.AssertNoErrors();
    }

    /// <summary>기록을 읽는 중에 연 대화에도, 다 읽어 추정으로 이은 실행이 끼어든다. 보던 말은 빠지지 않는다.</summary>
    [ReactFact]
    public async Task Talk_ShowsRunsLinkedAfterItOpened()
    {
        var (id, dir) = (SessionRecords.Id(800_001), @"F:\estimated");
        await CallLog.AppendAsync(new CallRecord { Id = "cad00000001", Timestamp = ChatApp.Base.AddSeconds(51), Tool = "run_mode", Mode = "design_main", Model = "m", Agent = "codex_cli_sol", Prompt = "p", RunId = "ad00000001", Step = 1, Success = true, Response = "늦게 이은 답", ProjectDir = dir }, Path.Combine(app.Dir, "calls.jsonl"));
        List<string> lines = [.. Enumerable.Range(0, 130).Select(i => i % 2 == 0 ? ChatApp.User($"물음 {i}", i) : ChatApp.Conductor($"답 {i}", i))];
        lines.Insert(50, ChatApp.Tool("mcp__hb-orchestration__run_mode", new() { ["mode"] = "design_main" }, 50));
        SessionRecords.Write(app, id, dir, new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc), [.. lines]);
        await SessionRecords.ReadAllAsync(app);

        await using var page = await browser.OpenAsync(app.NewUrl("/Sessions"), 1000, 800, $".run-main[href='/Sessions/{id}']");
        await page.EvalAsync("""
            (() => {
              const [real, seen] = [window.fetch, {}];
              window.fetch = async (url, init) => {
                const res = await real(url, init), handler = /handler=(DetailJson|ChatJson)/.exec(String(url))?.[1];
                if (!handler || seen[handler]) return res;
                seen[handler] = true;
                const d = await res.json();
                if (handler === "DetailJson") d.unread = 1;
                else { d.messages = d.messages.filter((m) => !m.link); d.total -= 2; d.from = d.total - d.messages.length; d.to = d.total; d.messages.forEach((m, i) => { m.index = d.from + i; m.run = null; }); }
                return new Response(JSON.stringify(d), { status: 200, headers: { "Content-Type": "application/json" } });
              };
            })()
            """);
        await ClickAsync(page, $".run-main[href='/Sessions/{id}']");
        await page.WaitForAsync("document.querySelector('.ses-talk')", "대화");
        Assert.DoesNotContain("늦게 이은 답", await page.EvalAsync<string>("document.querySelector('.ses-talk').textContent"));
        await page.WaitForAsync("document.querySelector('.ses-talk').textContent.includes('늦게 이은 답') && document.querySelector('#run-ad00000001')", "이은 실행");
        await ClickAsync(page, ".ses-pages .btn");
        await page.WaitForAsync("!document.querySelector('.ses-pages')", "앞의 말");
        Assert.Equal(string.Join('|', Enumerable.Range(0, 130).Select(i => (i % 2 == 0 ? "물음 " : "답 ") + i)),
            await page.EvalAsync<string>("[...document.querySelectorAll('.ses-talk .msg .body')].map(e => e.textContent.trim()).filter(t => /^(물음|답) \\d+$/.test(t)).join('|')"));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task MissingSession_SaysSo()
    {
        await using var page = await browser.OpenAsync(app.NewUrl($"/Sessions/{SessionRecords.Id(999_999)}"), 1000, 700, ".rec");
        await page.WaitForAsync("document.querySelector('.ses .error-line')", "없는 세션");
        await ClickAsync(page, ".ses > p > a", "← 세션 목록");
        await page.WaitForAsync("location.pathname === '/Sessions' && document.querySelector('.rec-count')", "목록");
        await page.EvalAsync("location.href = '/Sessions?run=ab000000ff'; 0");
        await page.WaitForAsync("document.querySelector('.rec')?.textContent.includes('어느 세션에도 이어지지 않았어요')", "이어지지 않은 실행");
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
