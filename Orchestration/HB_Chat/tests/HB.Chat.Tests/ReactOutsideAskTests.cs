using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>밖에 물어보기를 켠 앱 — Codex · Gemini는 가짜.</summary>
public sealed class OutsideApp : IDisposable
{
    public ChatApp App { get; } = ChatApp.WithAgy();
    public OutsideApp() => Allow(App, "ws");
    internal static void Allow(ChatApp app, params string[] names)
    {
        var o = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatOptions>>();
        new OutsideAskSettings(() => o.Value.DataFolder, o.Value.WorkspacePath).Save(names);
    }
    public void Dispose() => App.Dispose();
}

/// <summary>밖에 물어보기 화면 (실제 브라우저 · 처리기).</summary>
public sealed class ReactOutsideAskTests(OutsideApp outside, ChatBrowser browser) : IClassFixture<OutsideApp>, IClassFixture<ChatBrowser>
{
    private const string Box = ".outside-ask", Ask = Box + " textarea", Send = Box + " .btn.primary", Plus = ".island .menu > button";
    private const string Neon = "gemini-4-neon-high", Helium = "gemini-4-helium";
    private ChatApp App => outside.App;
    private OutsideAsks Asks => App.Services.GetRequiredService<RoomHub>().OutsideAsks;

    private Task<ChatPage> OpenAsync(Room room, int width = 1440, int height = 900) => browser.OpenAsync(App.NewUrl($"/Room/{room.Id}"), width, height, ".hdr-title",
        "if (!sessionStorage.seen) { sessionStorage.seen = 1; localStorage.removeItem('hbchat.outside'); }"); // 앞 시험이 고른 것은 잊고, 새로 고침에는 남긴다
    internal static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name));
    }
    private static Task KeyAsync(ChatPage page, string key, bool composing = false) =>
        page.EvalAsync($"document.querySelector('{Ask}').dispatchEvent(new KeyboardEvent('keydown', {{ key: '{key}', isComposing: {(composing ? "true" : "false")}, bubbles: true, cancelable: true }}))");
    private static Task ChooseAsync(ChatPage page, string label, string value) =>
        page.EvalAsync($"(() => {{ const e = document.querySelector('{Box} select[aria-label=\"{label}\"]'); e.value = {Js(value)}; e.dispatchEvent(new Event('change', {{ bubbles: true }})); }})()");
    private static Task<string> ValuesAsync(ChatPage page) =>
        page.EvalAsync<string>($"[...document.querySelectorAll('{Box} input, {Box} select')].map(e => e.type === 'checkbox' ? e.checked : e.value).join('|')");
    /// <summary>모델 목록까지 온 칸.</summary>
    private static async Task ReadyAsync(ChatPage page)
    {
        await page.WaitForAsync($"document.querySelector('{Box} [aria-label=\"Gemini 모델\"]')?.value.startsWith('gemini-') || document.querySelector('{Box} .note')", "묻는 칸");
        Assert.Equal("", await page.EvalAsync<string>($"document.querySelector('{Box} .note')?.textContent ?? ''"));
    }

    /// <summary>그 말풍선을 우클릭해 메뉴의 항목들을 준다. pick이면 그것을 누른다.</summary>
    private static async Task<string> MenuAsync(ChatPage page, string on, bool pick)
    {
        await page.EvalAsync($"document.querySelector({Js(on)}).dispatchEvent(new MouseEvent('contextmenu', {{ bubbles: true, cancelable: true, clientX: 500, clientY: 300 }}))");
        await page.WaitForAsync("document.querySelector('.ctx-menu')", "메뉴");
        var names = await page.EvalAsync<string>("[...document.querySelectorAll('.ctx-menu button')].map(b => b.textContent).join('|')");
        if (pick) await ClickAsync(page, ".ctx-menu button", "밖에 물어보기");
        else await page.PressEscapeAsync();
        await page.WaitForAsync("!document.querySelector('.ctx-menu')", "메뉴 닫힘");
        return names;
    }

    private async Task<OutsideAskJson> AskedAsync(Room room, int count = 1)
    {
        for (var until = DateTime.UtcNow.AddSeconds(30); ; await Task.Delay(20))
        {
            if (Asks.All(room.Id) is { } all && all.Count == count && all[^1].Answers.All(a => a.State != "busy")) return all[^1];
            Assert.True(DateTime.UtcNow < until, "물음이 끝나지 않음");
        }
    }

    /// <summary>카나리를 돌리라는 까닭이면 그 자리에서 돌린다 — 화면을 떠났다 와도 도는 중과 결과가 보인다.</summary>
    [ReactFact]
    public async Task Canary_RunsFromTheAskBox()
    {
        using var old = ChatApp.WithAgy();
        OutsideApp.Allow(old, "ws");
        var state = Path.Combine(old.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatOptions>>().Value.DataFolder, "agy.json");
        var passed = File.ReadAllText(state);
        File.WriteAllText(state, passed.Replace(AgyRelay.Scheme, "old-check"));
        var release = new TaskCompletionSource();
        old.AgyTurn = async (_, ct) => await release.Task.WaitAsync(ct);
        old.AgyRun = ct => release.Task.WaitAsync(ct);
        var room = old.Room("카나리 방", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        async Task<ChatPage> BoxAsync()
        {
            var page = await browser.OpenAsync(old.NewUrl($"/Room/{room.Id}"), 384, 800, ".ask-out");
            await ClickAsync(page, ".ask-out");
            return page;
        }
        await using (var page = await BoxAsync())
        {
            await page.WaitForAsync($"[...document.querySelectorAll('{Box} .btn')].some(b => b.textContent.startsWith('카나리 돌리기'))", "단추");
            await AssertFitsAsync(page, Box);
            await ShotAsync(page, "canary-ask.png");
            await ClickAsync(page, Box + " .btn", "카나리 돌리기 (몇 분)");
            await page.WaitForAsync($"document.querySelector('{Box}').textContent.includes('카나리를 돌리고 있어요')", "도는 중");
            page.AssertNoErrors();
        }
        await using (var page = await BoxAsync())
        {
            await page.WaitForAsync($"document.querySelector('{Box}').textContent.includes('카나리를 돌리고 있어요')", "도는 중");
            await page.EvalAsync("""
                (() => {
                  const real = window.fetch;
                  window.canary = { needed: true, going: false, passed: true, text: "통과 — 폴더 읽기는 확인하지 못했어요", leaked: "1.5.14" };
                  window.fetch = async (url, init) => String(url).includes("handler=CanaryJson") ? new Response(JSON.stringify(window.canary), { headers: { "Content-Type": "application/json" } }) : real(url, init);
                })()
                """);
            await page.WaitForAsync($"document.querySelector('{Box} .note .err')?.textContent.includes('폴더 읽기는')", "통과했어도 이 방에서는 아직 못 묻는다");
            Assert.True(await page.EvalAsync<bool>($"[...document.querySelectorAll('{Box} .note .err')].some(e => e.textContent.includes('agy(1.5.14)'))")); // 막은 것이 풀렸던 판이면 돌리기 전에 안다
            await page.EvalAsync("window.canary.needed = false");
            await ClickAsync(page, Box + " .btn", "카나리 돌리기 (몇 분)");
            await page.WaitForAsync($"document.querySelector('{Box}').textContent.includes('이제 물을 수 있어요')", "통과");
        }
        await using var again = await BoxAsync();
        await again.WaitForAsync($"document.querySelector('{Box}').textContent.includes('카나리를 돌리고 있어요')", "떠났다 와도 도는 중");
        release.SetResult();
        await again.WaitForAsync($"document.querySelector('{Box} .note .err') && [...document.querySelectorAll('{Box} .btn')].some(b => b.textContent.startsWith('카나리 돌리기'))", "실패한 까닭과 다시 돌리기"); // 가짜 agy는 카나리를 통과하지 못한다
        await ShotAsync(again, "canary-failed.png");
        again.AssertNoErrors();
        await using var later = await BoxAsync();
        await later.WaitForAsync($"document.querySelector('{Box} .note .err')", "떠났다 와도 실패한 까닭");
        later.AssertNoErrors();
    }

    [ReactFact]
    public async Task Off_NoWayToAsk()
    {
        using var off = new ChatApp();
        var room = off.Room("꺼진 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await browser.OpenAsync(off.NewUrl($"/Room/{room.Id}"), 1440, 900, ".hdr-title");
        await page.WaitForAsync($"document.querySelector('{Plus}') && document.querySelector('.answer-acts')", "+ 단추 · 답 아래 단추");
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.ask-out')"));
        Assert.DoesNotContain("밖에", await MenuAsync(page, ".msg.conductor .body", pick: false));
        Assert.DoesNotContain("밖에", await page.EvalAsync<string>($"document.querySelector('{Plus}').title"));
        await ClickAsync(page, Plus);
        Assert.DoesNotContain("밖에", await page.EvalAsync<string>("document.querySelector('.menu-items.up').textContent"));
        page.AssertNoErrors();
    }

    /// <summary>설정에서 켜면 그 폴더의 방에 묻는 길이 생기고 끄면 사라진다. 켤 때만 밖으로 나가는 것을 확인받는다.</summary>
    [ReactFact]
    public async Task Settings_TurnOnAndOff()
    {
        const string Row = "[...document.querySelectorAll('.set-rows input')].filter(e => e.closest('section, .card')?.textContent.includes('이어 묻는 대화의 답이 OpenAI와 Google로'))";
        using var off = new ChatApp();
        var room = off.Room("설정으로 켜는 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        var allowed = () => new OutsideAskSettings(() => Path.Combine(off.Dir, "data")).Workspaces();
        async Task<bool> WayAsync()
        {
            await using var chat = await browser.OpenAsync(off.NewUrl($"/Room/{room.Id}"), 1110, 800, ".hdr-title");
            await chat.WaitForAsync($"document.querySelector('{Plus}') && document.querySelector('.answer-acts')", "대화");
            return await chat.EvalAsync<bool>("!!document.querySelector('.ask-out')");
        }
        await using var page = await browser.OpenAsync(off.NewUrl("/Settings#tab-connect"), 1110, 900, ".hdr-title");
        await page.WaitForAsync($"{Row}.length === 2", "작업 폴더 둘");
        Assert.False(await page.EvalAsync<bool>($"{Row}.some(e => e.checked)"));
        await page.EvalAsync("(() => { window.asked = []; window.yes = false; window.confirm = t => { asked.push(t); return yes; }; })()");
        await page.EvalAsync($"{Row}.find(e => e.value === 'ws').click()"); // 확인에서 그만두면 켜지 않는다
        Assert.Contains("OpenAI(Codex)와 Google(Gemini)로 나가요", await page.EvalAsync<string>("asked[0]"));
        Assert.False(await page.EvalAsync<bool>($"{Row}.some(e => e.checked)"));
        Assert.Empty(allowed());

        await page.EvalAsync($"window.yes = true, {Row}.find(e => e.value === 'ws').click()");
        await page.WaitForAsync($"{Row}.find(e => e.value === 'ws').checked", "켬");
        for (var until = DateTime.UtcNow.AddSeconds(10); allowed().Count == 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Equal(["ws"], allowed());
        Assert.True(await WayAsync());
        await page.EvalAsync($"{Row}[0].closest('section, .card').scrollIntoView()");
        await ShotAsync(page, "outside-settings.png");

        await page.WaitForAsync($"!{Row}.find(e => e.value === 'ws').disabled", "저장 끝");
        // 파일 읽기는 켠 폴더에서만 따로 켠다. 밖에 물어보기를 끄면 같이 꺼진다
        var reads = () => new OutsideReadSettings(() => Path.Combine(off.Dir, "data")).Workspaces();
        const string Read = Row + ".find(e => e.name === 'reads')";
        Assert.Empty(reads());
        await page.EvalAsync($"{Read}.click()");
        Assert.Contains("파일을 스스로 골라 읽게 할까요", await page.EvalAsync<string>("asked[2]"));
        for (var until = DateTime.UtcNow.AddSeconds(10); reads().Count == 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Equal(["ws"], reads());
        await page.WaitForAsync($"{Read}.checked && !{Read}.disabled", "읽기 켬");
        await ShotAsync(page, "outside-settings-reads.png");
        await using (var chat = await browser.OpenAsync(off.NewUrl($"/Room/{room.Id}"), 1110, 800, ".hdr-title"))
        {
            await chat.WaitForAsync("document.querySelector('.ask-out')", "묻는 길");
            await chat.EvalAsync("document.querySelector('.ask-out').click()");
            await chat.WaitForAsync($"[...document.querySelectorAll('{Box} .note')].some(e => e.textContent.includes('작업 폴더의 파일을 읽을 수 있고'))", "읽는다는 알림");
            await ShotAsync(chat, "outside-ask-reads.png");
        }

        await page.EvalAsync($"{Row}.find(e => e.value === 'ws').click()");
        for (var until = DateTime.UtcNow.AddSeconds(10); allowed().Count > 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Empty(allowed());
        Assert.Empty(reads());
        Assert.Equal(3, await page.EvalAsync<int>("asked.length")); // 끌 때는 묻지 않는다
        Assert.False(await WayAsync());
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Bubble_SendsWholeSource()
    {
        var said = "점의 개수가 $\\#E(\\mathbb{F}_q) = q + 1 - a_q$이고, **하세의 부등식**이 성립해요.\n\n$$|a_q| \\le 2\\sqrt{q}$$\n\n" + string.Join("\n", Enumerable.Range(1, 60).Select(i => $"- {i}번째 줄의 글")) + "\n\n끝 [[icon:설명]]";
        var room = App.Room("통째", ChatApp.User("타원곡선?", 1), ChatApp.Conductor(said, 2));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.ask-out') && document.querySelector('.msg.conductor .katex')", "답 · 답 아래 단추");
        Assert.Contains("|옆에서 묻기|밖에 물어보기|", await MenuAsync(page, ".msg.conductor .body", pick: true));
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}') && document.querySelector('.outside-quote .katex')", "칸 · 그려진 수식");
        Assert.StartsWith("지휘자 10-29 ", await page.EvalAsync<string>("document.querySelector('.outside-quote').textContent"));
        await ClickAsync(page, ".ask-out"); // 같은 말은 한 번만
        Assert.Equal(1, await page.EvalAsync<int>("document.querySelectorAll('.outside-quote').length"));
        await ReadyAsync(page);

        await TypeAsync(page, Ask, "왜 성립해?");
        await KeyAsync(page, "Enter", composing: true);
        Assert.Empty(Asks.All(room.Id));
        await KeyAsync(page, "Enter");
        await page.WaitForAsync($"!document.querySelector('{Box}')", "보낸 뒤 닫힘");
        var ask = await AskedAsync(room);
        var quote = Assert.Single(ask.Quotes);
        Assert.Equal(said.Replace("[[icon:설명]]", "").Trim(), quote.Text);
        Assert.Equal(("왜 성립해?", "codex|gemini"), (ask.Question, string.Join("|", ask.Answers.Select(a => a.Ai))));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task PickedText_KeepsMathSource_AndIsNotCut()
    {
        var room = App.Room("고른 글", ChatApp.User("질문", 1), ChatApp.Conductor("앞 문단.\n\n둘째 $x^2 + 1$ " + new string('가', 2500) + " 끝.\n\n뒤 문단", 2));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.msg.conductor .katex')", "수식");
        await page.EvalAsync("(() => { const p = document.querySelectorAll('.msg.conductor .body p')[1]; getSelection().selectAllChildren(p); })()");
        await MenuAsync(page, ".msg.conductor .body", pick: true);
        await ReadyAsync(page);
        Assert.Contains("자를 보내요", await page.EvalAsync<string>("document.querySelector('.outside-quote').textContent"));
        await ClickAsync(page, Send); // 물음 없이 고른 말만으로도 된다
        await page.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
        Assert.Equal("둘째 $x^2 + 1$ " + new string('가', 2500) + " 끝.", (await AskedAsync(room)).Quotes[0].Text);
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task PlusMenu_RemembersPicks_NewConversation_Refused()
    {
        var room = App.Room("고른 것", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        await using var page = await OpenAsync(room);
        async Task OpenBoxAsync()
        {
            await page.WaitForAsync($"document.querySelector('{Plus}')?.title.includes('밖에 물어보기')", "+ 단추");
            await ClickAsync(page, Plus);
            await ClickAsync(page, ".menu-items.up button", "밖에 물어보기");
            await ReadyAsync(page);
        }
        await OpenBoxAsync();
        Assert.Equal($"true|||true|{Neon}", await ValuesAsync(page)); // 처음에는 둘 다
        Assert.True(await page.EvalAsync<bool>($"document.querySelector('{Send}').disabled && [...document.querySelectorAll('{Box} .btn')].find(b => b.textContent === '새 대화로').disabled"));
        await ChooseAsync(page, "Codex 강도", "high");
        await ChooseAsync(page, "Gemini 모델", Helium);
        await ClickAsync(page, Box + " .outside-ask-ai:nth-child(2) input");
        await TypeAsync(page, Ask, "첫 물음");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
        var first = Assert.Single((await AskedAsync(room)).Answers);
        Assert.Equal(("codex", "high"), (first.Ai, first.Effort));

        await page.EvalAsync("location.reload()");
        await page.WaitForAsync("document.readyState === 'complete' && document.querySelector('.msg.conductor')", "새로 고침");
        await OpenBoxAsync();
        Assert.Equal($"true||high|false|{Helium}", await ValuesAsync(page));

        // 거절: 까닭이 보이고 쓴 글이 남는다
        var hold = new TaskCompletionSource();
        var turn = App.CodexTurn;
        App.CodexTurn = async s => { await hold.Task; await turn(s); };
        try
        {
            Assert.Null(App.Services.GetRequiredService<RoomHub>().AskOutside(room.Id, "둘째", [], "", null, null, false));
            await TypeAsync(page, Ask, "셋째");
            await ClickAsync(page, Send);
            await page.WaitForAsync($"document.querySelector('{Box} .error-line')?.textContent.startsWith('Codex가 이 방에서 아직 답하는 중이에요')", "까닭");
            Assert.Equal("셋째", await page.EvalAsync<string>($"document.querySelector('{Ask}').value"));
        }
        finally { hold.SetResult(); App.CodexTurn = turn; }
        await AskedAsync(room, 2);

        await ClickAsync(page, Box + " .btn", "새 대화로");
        await page.WaitForAsync($"document.querySelector('{Box} .btn.on')?.ariaPressed === 'true'", "새 대화로 켬");
        await page.EvalAsync("(() => { const real = fetch; window.fetch = (u, o) => { if (String(u).includes('handler=OutsideAsk') && o?.body) window.fresh = o.body.get('fresh'); return real(u, o); }; })()");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
        Assert.Equal("true", await page.EvalAsync<string>("window.fresh"));
        Assert.All(page.Errors, e => Assert.Contains(" 400 ", e)); // 거절 하나뿐
    }

    [ReactFact]
    public async Task Box_LooksAsDrawn_AndFitsNarrow()
    {
        var room = App.Room("모양", ChatApp.User("설명해 줘", 1),
            ChatApp.Conductor("유한체 위의 타원곡선에서는 점의 개수가 $\\#E(\\mathbb{F}_q) = q + 1 - a_q$이고, 하세의 부등식이 성립해요.\n\n$$|a_q| \\le 2\\sqrt{q}$$", 2));
        foreach (var (width, name) in new[] { (1110, "outside-ask.png"), (384, "outside-ask-narrow.png") })
        {
            await using var page = await OpenAsync(room, width, 800);
            await page.WaitForAsync("document.querySelector('.ask-out')", "단추");
            await ClickAsync(page, ".ask-out");
            await ReadyAsync(page);
            await page.WaitForAsync("document.querySelector('.outside-quote .katex')", "수식");
            await TypeAsync(page, Ask, "이 부등식이 왜 성립하는지 프로베니우스로 설명해 줘");
            await AssertFitsAsync(page, Box);
            await ShotAsync(page, name);
            page.AssertNoErrors();
        }
    }

    private const string Card = ".outside-card";
    private static string Said(string ai) => $"{Card} [data-ai=\"{ai}\"]";
    private static Task<string> TextAsync(ChatPage page, string selector) => page.EvalAsync<string>($"document.querySelector({Js(selector)})?.textContent ?? ''");
    private static Task SaysAsync(ChatPage page, string ai, string text) => page.WaitForAsync($"document.querySelector({Js(Said(ai) + " .body")})?.textContent.includes({Js(text)})", $"{ai}: {text}");
    private static Task StateAsync(ChatPage page, string ai, string state) => page.WaitForAsync($"document.querySelector({Js(Said(ai))})?.dataset.state === '{state}'", $"{ai} {state}");
    private static Task<string> ActsAsync(ChatPage page, string ai) => page.EvalAsync<string>($"[...document.querySelectorAll({Js(Said(ai) + " .outside-answer-acts button")})].map(b => b.textContent).join('|')");
    private void AskNow(Room room, string question, string? codex = "", string? gemini = Neon, bool fresh = false, params OutsideQuote[] quotes) =>
        Assert.Null(App.Services.GetRequiredService<RoomHub>().AskOutside(room.Id, question, quotes, codex, codex is null ? null : "high", gemini, fresh));
    private static Task DeltaAsync(FakeAppServer s, string text) => s.NotifyAsync("item/agentMessage/delta", new() { ["itemId"] = "m1", ["delta"] = text });

    [ReactFact]
    public async Task Card_BothFlow_SurviveReload_ThenLookAsDrawn()
    {
        const string codexSaid = "프로베니우스 $\\pi$로 보면 돼요.\n\n$$\\deg(m - n\\pi) = m^2 - mn\\,a_q + n^2 q \\ge 0$$\n\n이고, 이 이차형식의 판별식이 $a_q^2 - 4q \\le 0$이라 부등식이 나와요.";
        const string geminiSaid = "고윳값을 $\\alpha, \\beta$라 하면 $\\alpha\\beta = q$예요.\n\n$$|a_q| = |\\alpha + \\bar\\alpha| \\le 2\\sqrt{q}$$";
        var room = App.Room("답 카드", ChatApp.User("설명해 줘", 1), ChatApp.Conductor("하세의 부등식이 성립해요.\n\n$$|a_q| \\le 2\\sqrt{q}$$", 2));
        TaskCompletionSource more = new(), end = new();
        var (codex, agy) = (App.CodexTurn, App.AgyTurn);
        App.CodexTurn = async s => { await DeltaAsync(s, "코덱스 앞"); await more.Task; await DeltaAsync(s, " 코덱스 뒤"); await end.Task; await s.AgentMessageAsync("m1", codexSaid); await s.CompleteTurnAsync(); };
        App.AgyTurn = async (line, _) => { ChatApp.AgySays(line, "제미나이 앞"); await more.Task; ChatApp.AgySays(line, " 제미나이 뒤"); await end.Task; ChatApp.AgyEnds(line, geminiSaid); };
        try
        {
            await using var page = await OpenAsync(room, 1110, 800);
            await page.WaitForAsync("document.querySelector('.ask-out')", "대화");
            AskNow(room, "왜 성립하는지 프로베니우스로 설명해 줘", quotes: new OutsideQuote("지휘자", "12-28 21:40", "하세의 부등식이 성립해요. $|a_q| \\le 2\\sqrt{q}$"));
            await SaysAsync(page, "codex", "코덱스 앞");
            await SaysAsync(page, "gemini", "제미나이 앞");
            Assert.Equal("멈춤|복사", await ActsAsync(page, "codex"));
            Assert.True(await page.EvalAsync<bool>($"document.querySelector('{Card} .btn.primary').disabled"));
            await page.EvalAsync("location.reload()"); // 쓰는 중에 새로 고쳐도 받은 데서 잇는다
            await page.WaitForAsync("document.readyState === 'complete' && document.querySelector('.msg.conductor')", "새로 고침");
            await SaysAsync(page, "codex", "코덱스 앞");
            more.SetResult();
            await page.WaitForAsync($"document.querySelector({Js(Said("codex") + " .body")})?.textContent.trim() === '코덱스 앞 코덱스 뒤' && document.querySelector({Js(Said("gemini") + " .body")})?.textContent.trim() === '제미나이 앞 제미나이 뒤'", "이어 흐름");
            end.SetResult();
            await StateAsync(page, "codex", "done");
            await StateAsync(page, "gemini", "done");
            await page.WaitForAsync($"document.querySelectorAll('{Card} .outside-answer .katex-display').length === 2", "수식");
            Assert.Equal(1, await page.EvalAsync<int>($"document.querySelectorAll('{Card}').length"));
            Assert.Equal("이어 묻기|복사", await ActsAsync(page, "codex"));
            Assert.StartsWith("지휘자 12-28 21:40: ", await TextAsync(page, Card + " .outside-quote"));
            Assert.Contains("high · ", await TextAsync(page, Said("codex") + " .detail"));
            await page.EvalAsync("document.activeElement.blur()");
            await AssertFitsAsync(page, Card);
            await ShotAsync(page, "outside-card.png");
            page.AssertNoErrors();
        }
        finally { more.TrySetResult(); end.TrySetResult(); (App.CodexTurn, App.AgyTurn) = (codex, agy); }
        await using var narrow = await OpenAsync(room, 384, 800);
        await narrow.WaitForAsync($"document.querySelectorAll('{Card} .outside-answer .katex-display').length === 2", "좁은 창의 카드");
        await AssertFitsAsync(narrow, Card);
        await ShotAsync(narrow, "outside-card-narrow.png");
    }

    [ReactFact]
    public async Task Card_Stop_Again_FollowUp()
    {
        var room = App.Room("멈춤", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        var agy = App.AgyTurn;
        App.AgyTurn = async (line, ct) => { ChatApp.AgySays(line, "쓰다 만"); await Task.Delay(-1, ct); };
        try
        {
            await using var page = await OpenAsync(room);
            await page.WaitForAsync("document.querySelector('.ask-out')", "대화");
            AskNow(room, "첫 물음");
            await SaysAsync(page, "gemini", "쓰다 만");
            await StateAsync(page, "codex", "done");
            await ClickAsync(page, Said("gemini") + " button", "멈춤");
            await StateAsync(page, "gemini", "stopped");
            Assert.StartsWith("다시 묻기|", await ActsAsync(page, "gemini"));
            Assert.Equal("멈췄어요.", await TextAsync(page, Said("gemini") + " .outside-note"));
            App.AgyTurn = agy;
            await ClickAsync(page, Said("gemini") + " button", "다시 묻기");
            await StateAsync(page, "gemini", "done");
            Assert.Equal("제미나이 답", (await TextAsync(page, Said("gemini") + " .body")).Trim());

            // 이어 묻기: 그 AI만 고른 채로, 둘에게는 둘 다 — 기억해 둔 고른 것은 그대로
            await ClickAsync(page, Said("gemini") + " button", "이어 묻기");
            await ReadyAsync(page);
            Assert.StartsWith("false|", await ValuesAsync(page));
            Assert.Contains("|true|" + Neon, await ValuesAsync(page));
            await ClickAsync(page, Card + " .btn", "둘에게 이어 묻기");
            await page.WaitForAsync($"document.querySelectorAll('{Box} input:checked').length === 2", "둘 다");
            await ClickAsync(page, Said("codex") + " button", "이어 묻기");
            await TypeAsync(page, Ask, "둘째 물음");
            await page.WaitForAsync($"!document.querySelector('{Send}').disabled", "보낼 수 있음");
            await ClickAsync(page, Send);
            await page.WaitForAsync($"document.querySelectorAll('{Card}').length === 2 && document.querySelectorAll('{Card}')[1].querySelector('[data-state=done]')", "둘째 카드");
            Assert.Equal("codex", Assert.Single((await AskedAsync(room, 2)).Answers).Ai);

            // 새 대화로 물으면 앞의 대화는 더 이을 수 없다
            Assert.Equal("이어 묻기|복사", await ActsAsync(page, "gemini"));
            App.AgyTurn = (line, ct) => { line("""{"event":"init","conversation_id":"c-2"}"""); ChatApp.AgyEnds(line, "새 답"); return Task.CompletedTask; };
            AskNow(room, "새 대화", codex: null, fresh: true);
            await page.WaitForAsync($"document.querySelectorAll('{Card}').length === 3 && document.querySelectorAll('{Card}')[2].querySelector('[data-state=done]')", "셋째 카드");
            Assert.Equal(("이어 묻기|복사|이어 묻기|복사", "복사|이어 묻기|복사"), (await ActsAsync(page, "codex"), await ActsAsync(page, "gemini")));
            Assert.DoesNotContain("둘에게", await TextAsync(page, Card));
            Assert.True(await page.EvalAsync<bool>("localStorage.getItem('hbchat.outside') === null"));
            page.AssertNoErrors();
        }
        finally { App.AgyTurn = agy; }
    }

    /// <summary>이어 묻기로 고른 AI는 그 물음에만 쓴다. 기억하는 것은 칸에서 직접 고른 것뿐이다.</summary>
    [ReactFact]
    public async Task FollowUp_PicksOnlyForThatQuestion()
    {
        var room = App.Room("이어 묻고 나서", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        await using var page = await OpenAsync(room);
        const string Checks = $"[...document.querySelectorAll('{Box} input')].map(e => e.checked).join('|')";
        async Task FollowAsync(string ai)
        {
            await ClickAsync(page, $"{Card} [data-ai={ai}] button", "이어 묻기");
            await ReadyAsync(page);
        }
        async Task<string> FromBubbleAsync()
        {
            await ClickAsync(page, ".ask-out", "");
            await ReadyAsync(page);
            return await page.EvalAsync<string>(Checks);
        }
        await page.WaitForAsync("document.querySelector('.ask-out')", "대화");
        AskNow(room, "첫 물음");
        await StateAsync(page, "codex", "done");
        await StateAsync(page, "gemini", "done");

        await FollowAsync("gemini");
        Assert.Equal("false|true", await page.EvalAsync<string>(Checks));
        await ChooseAsync(page, "Gemini 모델", Helium); // 모델은 기억하고, 꺼 둔 Codex는 기억하지 않는다
        await page.WaitForAsync($"localStorage.getItem('hbchat.outside')?.includes('{Helium}')", "모델 기억");
        Assert.Equal("true|true", await page.EvalAsync<string>("(p => p.codex + '|' + p.gemini)(JSON.parse(localStorage.getItem('hbchat.outside')))"));
        await TypeAsync(page, Ask, "둘째 물음");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
        Assert.Equal("gemini", Assert.Single((await AskedAsync(room, 2)).Answers).Ai);
        Assert.Equal("true|true", await FromBubbleAsync());

        // 닫아도 같고, 이어 묻는 칸에서 직접 끄고 켠 AI는 기억한다
        await ClickAsync(page, Box + " .btn", "닫기");
        await FollowAsync("codex");
        Assert.Equal("true|false", await page.EvalAsync<string>(Checks));
        await ClickAsync(page, Box + " .outside-ask-ai:nth-child(1) input");
        await page.WaitForAsync($"{Checks} === 'false|false'", "Codex 끔");
        await ClickAsync(page, Box + " .btn", "닫기");
        Assert.Equal("false|true", await FromBubbleAsync());
        page.AssertNoErrors();
    }

    /// <summary>개인 지침에 글이 있고 Codex에 물을 때만 같이 나간다고 알린다. 묻기는 막지 않는다.</summary>
    [ReactFact]
    public async Task PersonalInstructions_AreMentioned_OnlyWhenTheyGoOut()
    {
        const string Note = "Codex에는 이 PC의 Codex에 적어 둔 개인 지침도 같이 나가요.";
        var notes = $"[...document.querySelectorAll('{Box} .note')].map(e => e.textContent).join('|')";
        var room = App.Room("개인 지침", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(App.Dir, "codex")).FullName, "AGENTS.md");
        try
        {
            File.WriteAllText(file, "\n");
            await using (var none = await OpenAsync(room))
            {
                await none.WaitForAsync("document.querySelector('.ask-out')", "단추");
                await ClickAsync(none, ".ask-out");
                await ReadyAsync(none);
                await ShotAsync(none, "outside-personal-none.png");
            }
            File.WriteAllText(file, "한국어로 답한다\n");
            await using var page = await OpenAsync(room);
            await page.WaitForAsync("document.querySelector('.ask-out')", "단추");
            await ClickAsync(page, ".ask-out");
            await page.WaitForAsync($"document.querySelector('{Box} [aria-label=\"Gemini 모델\"]')?.value.startsWith('gemini-')", "묻는 칸");
            Assert.Equal(Note, await page.EvalAsync<string>(notes));
            await ShotAsync(page, "outside-personal.png");
            await page.EvalAsync($"document.querySelector('{Box} input').click()"); // Codex를 끈다
            await page.WaitForAsync(notes + " === ''", "Codex를 끄면 사라짐");
            await page.EvalAsync($"document.querySelector('{Box} input').click()");
            await page.WaitForAsync(notes + " !== ''", "다시 켬");
            await page.EvalAsync($"(() => {{ const e = document.querySelector('{Ask}'); Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(e, '물음'); e.dispatchEvent(new Event('input', {{ bubbles: true }})); }})()");
            await page.WaitForAsync($"document.querySelector('{Send}').disabled === false", "물을 수 있음");
            page.AssertNoErrors();

            await using var narrow = await OpenAsync(room, 390, 844);
            await narrow.WaitForAsync("document.querySelector('.ask-out')", "단추");
            await ClickAsync(narrow, ".ask-out");
            await narrow.WaitForAsync(notes + $" === '{Note}'", "폰 폭에서도");
            await ShotAsync(narrow, "outside-personal-narrow.png");
        }
        finally { File.Delete(file); }
    }

    /// <summary>"새 대화로"를 켜 둔 칸에서 카드의 이어 묻기를 누르면 이어 묻는다.</summary>
    [ReactFact]
    public async Task FollowUp_TurnsOffNewConversation()
    {
        var room = App.Room("새 대화로 켠 뒤", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        await using var page = await OpenAsync(room);
        await page.WaitForAsync("document.querySelector('.ask-out')", "대화");
        AskNow(room, "첫 물음");
        await StateAsync(page, "codex", "done");
        await StateAsync(page, "gemini", "done");
        await ClickAsync(page, ".ask-out");
        await ReadyAsync(page);
        await ClickAsync(page, Box + " .btn", "새 대화로");
        await page.WaitForAsync($"document.querySelector('{Box} .btn.on')", "새 대화로 켬");
        await ClickAsync(page, Said("codex") + " button", "이어 묻기");
        await page.WaitForAsync($"document.querySelectorAll('{Box} input:checked').length === 1", "Codex만");
        Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('{Box} .btn.on')"));
        page.AssertNoErrors();
    }

    /// <summary>SSE와 물음 다시 받기를 붙잡아 볼 수 있게 연 방. es로 끊고, slow면 물음의 답이 free()까지 오지 않는다.</summary>
    private async Task<ChatPage> OpenHeldAsync(Room room)
    {
        var page = await browser.OpenAsync(App.NewUrl("/"), 1440, 900, $"[data-room=\"{room.Id}\"]");
        await page.EvalAsync("""
            (() => {
              const Real = EventSource, get = fetch;
              window.EventSource = class extends Real { constructor(u) { super(u); window.es = this; } };
              window.slow = false; window.held = 0;
              const freed = new Promise(r => { window.free = r; });
              window.fetch = async (u, o) => {
                const got = await get(u, o);
                if (slow && String(u).includes('handler=OutsideAsk&')) { await got.clone().text(); held++; await freed; }
                return got;
              };
            })()
            """);
        await ClickAsync(page, $"[data-room=\"{room.Id}\"]");
        await page.WaitForAsync("document.querySelector('.history .msg') && window.es?.readyState === 1 && window.es.url.includes('/events/')", "붙음");
        return page;
    }
    private static async Task DropAsync(ChatPage page)
    {
        await page.EvalAsync("(() => { es.close(); es.onerror(); })()");
        await page.WaitForAsync("document.querySelector('.hdr-sub.err')", "끊김 표시");
    }
    private void Again(Room room, string ask, string ai) => Assert.Null(App.Services.GetRequiredService<RoomHub>().AskOutsideAgain(room.Id, ask, ai));

    /// <summary>다시 붙을 때 본 대화는 물음의 답을 기다리지 않고, 늦게 온 답이 그사이 온 알림을 덮지 않는다. 기록에만 있는 못 한 답도 다시 받는다.</summary>
    [ReactFact]
    public async Task Reconnect_DoesNotWaitForAsks_NorTakeOldOnes()
    {
        var room = App.Room("다시 붙은 물음", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        var codex = App.CodexTurn;
        try
        {
            App.CodexTurn = s => s.CompleteTurnAsync("failed", error: "한도");
            AskNow(room, "첫 물음", gemini: null);
            var first = (await AskedAsync(room)).Id;
            var after = (int)(DateTimeOffset.Now - ChatApp.Base).TotalSeconds + 1; // 물음 뒤에 말이 이어져, 다시 붙을 때 새로 받는 쪽에 물음이 없다
            File.AppendAllLines(App.TranscriptPath(room.SessionId), Enumerable.Range(0, 12).SelectMany(i => new[] { ChatApp.User($"다음 질문 {i}", after), ChatApp.Conductor($"다음 답 {i}", after) }));
            await Task.Delay(1500);
            await using var page = await OpenHeldAsync(room);
            await StateAsync(page, "codex", "failed"); // 기록으로만 받았다

            // 끊긴 사이 다른 창에서 다시 물어 답이 왔다
            await DropAsync(page);
            App.CodexTurn = codex;
            Again(room, first, "codex");
            Assert.Equal("done", (await AskedAsync(room)).Answers[0].State);
            await StateAsync(page, "codex", "done");

            // 물음을 받는 사이: 본 대화의 진행이 먼저 보이고, 다시 물은 답(알림)을 옛 답이 덮지 않는다
            App.CodexTurn = s => s.CompleteTurnAsync("failed", error: "한도");
            AskNow(room, "둘째 물음", gemini: null, fresh: true);
            var second = (await AskedAsync(room, 2)).Id;
            var state = $"document.querySelector('[data-ask=\"{second}\"]')?.dataset.state";
            await page.WaitForAsync(state + " === 'failed'", "둘째도 못 함");
            await page.EvalAsync("window.slow = true");
            await DropAsync(page);
            Assert.Null(App.Services.GetRequiredService<RoomHub>().Send(room.Id, "sleep"));
            await page.WaitForAsync("window.held > 0", "물음의 답을 붙잡음");
            await page.WaitForAsync("[...document.querySelectorAll('.msg.conductor .body')].some(e => e.textContent.trim() === 'wait')", "도는 턴", ChatPage.TurnWait);
            App.CodexTurn = codex;
            Again(room, second, "codex");
            await page.WaitForAsync(state + " === 'done'", "알림으로 온 답");
            await page.EvalAsync("(() => { free(); return new Promise(r => setTimeout(r, 300)); })()");
            Assert.Equal("done", await page.EvalAsync<string>(state));
            page.AssertNoErrors();
        }
        finally { App.CodexTurn = codex; App.Services.GetRequiredService<RoomHub>().Stop(room.Id); }
    }

    /// <summary>답하는 중에 다른 창에서 앞쪽(이 화면이 아직 받지 않은 쪽) 물음을 다시 물어도 대화 끝에 붙지 않는다. 새로 물은 것은 붙는다.</summary>
    [ReactFact]
    public async Task OldAskAgain_WhileAnswering_StaysWhereItWas()
    {
        var room = App.Room("앞쪽 물음", ChatApp.User("질문", 1), ChatApp.Conductor("답", 2));
        var codex = App.CodexTurn;
        var hub = App.Services.GetRequiredService<RoomHub>();
        try
        {
            App.CodexTurn = s => s.CompleteTurnAsync("failed", error: "한도");
            AskNow(room, "앞쪽 물음", gemini: null);
            var old = (await AskedAsync(room)).Id;
            var after = (int)(DateTimeOffset.Now - ChatApp.Base).TotalSeconds + 1;
            File.AppendAllLines(App.TranscriptPath(room.SessionId), Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? ChatApp.User($"물음 {i}", after) : ChatApp.Conductor($"답 {i}\n\n" + string.Concat(Enumerable.Repeat("줄\n\n", 8)), after)));
            await Task.Delay(1500); // 이제부터는 받아 둔 말보다 뒤다
            await using var page = await OpenAsync(room);
            await page.WaitForAsync("document.querySelector('.older') && document.querySelectorAll('.history .msg').length > 20", "마지막 쪽만");
            Assert.Null(hub.Send(room.Id, "sleep"));
            await page.WaitForAsync("[...document.querySelectorAll('.msg.conductor .body')].some(e => e.textContent.trim() === 'wait')", "답하는 중", ChatPage.TurnWait);
            App.CodexTurn = codex;
            Again(room, old, "codex");
            Assert.Equal("done", (await AskedAsync(room)).Answers[0].State);
            AskNow(room, "새 물음", gemini: null);
            await page.WaitForAsync($"[...document.querySelectorAll('{Card}')].some(e => e.textContent.includes('새 물음'))", "새 물음은 끝에");
            Assert.Equal(1, await page.EvalAsync<int>($"document.querySelectorAll('{Card}').length"));
            page.AssertNoErrors();
        }
        finally { App.CodexTurn = codex; hub.Stop(room.Id); }
    }

    [ReactFact]
    public async Task Card_ShareOnlyAttaches_NoRunButton_MenuAsksOther()
    {
        const string said = "이렇게 해요 [파일](a/b.md):\n\n```cmd\ndir\n```\n\n`x.cs` $x^2$";
        var room = App.Room("같이 보기", ChatApp.User("질문", 1), ChatApp.Conductor("```cmd\ndir\n```", 2));
        var codex = App.CodexTurn;
        App.CodexTurn = async s => { await s.AgentMessageAsync("m1", said); await s.CompleteTurnAsync(); };
        try
        {
            await using var page = await OpenAsync(room);
            await page.WaitForAsync("document.querySelector('.msg.conductor .run-cmd')", "지휘자 글에는 실행 단추");
            AskNow(room, "어떻게?");
            await StateAsync(page, "codex", "done");
            await StateAsync(page, "gemini", "done");
            await page.WaitForAsync($"document.querySelector('{Card} pre .copy')", "코드 꾸밈");
            Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('{Card} .run-cmd')"));
            var at = await page.EvalAsync<string>("location.href");
            await ClickAsync(page, Said("codex") + " .body a");
            Assert.Equal(at, await page.EvalAsync<string>("location.href"));

            await ClickAsync(page, Card + " .btn", "지휘자와 같이 보기");
            await page.WaitForAsync($"document.querySelector('{Card} .btn.primary').disabled && document.querySelector('{Card}-acts').textContent.includes('붙였어요')", "붙임");
            Assert.Contains("밖에 물은 답.md", await TextAsync(page, ".composer"));
            Assert.DoesNotContain("같이", await page.EvalAsync<string>("[...document.querySelectorAll('.msg.user')].map(e => e.textContent).join()")); // 보내지 않았다
            Assert.False(App.Services.GetRequiredService<RoomHub>().IsBusy(room.Id));

            await MenuAsync(page, Said("codex") + " .body", pick: true);
            await page.WaitForAsync($"document.querySelector('{Box} .outside-quote')", "옮긴 답");
            Assert.StartsWith("Codex ", await TextAsync(page, Box + " .outside-quote"));
            await ReadyAsync(page);
            await ClickAsync(page, Send);
            await page.WaitForAsync($"!document.querySelector('{Box}')", "보냄");
            var quote = Assert.Single((await AskedAsync(room, 2)).Quotes);
            Assert.Equal(("Codex", said), (quote.Who, quote.Text));
            page.AssertNoErrors();
        }
        finally { App.CodexTurn = codex; }
    }

    /// <summary>칸 안의 것이 창 폭을 넘거나 칸에서 옆으로 삐져나오지 않는다.</summary>
    internal static async Task AssertFitsAsync(ChatPage page, string box) =>
        Assert.Equal("", await page.EvalAsync<string>($"(() => {{ const at = document.querySelector('{box}'), r = at.getBoundingClientRect(); return [at, ...at.querySelectorAll('button, select, input, textarea, .outside-quote')].filter(e => {{ const b = e.getBoundingClientRect(); return b.left < r.left - 1 || b.right > r.right + 1 || b.left < 0 || b.right > innerWidth; }}).map(e => e.outerHTML.slice(0, 80)).join(' ') + (document.documentElement.scrollWidth > innerWidth ? '창이 옆으로 굴러감' : ''); }})()"));
}
