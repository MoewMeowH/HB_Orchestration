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

    /// <summary>칸 안의 것이 창 폭을 넘거나 칸에서 옆으로 삐져나오지 않는다.</summary>
    internal static async Task AssertFitsAsync(ChatPage page, string box) =>
        Assert.Equal("", await page.EvalAsync<string>($"(() => {{ const at = document.querySelector('{box}'), r = at.getBoundingClientRect(); return [at, ...at.querySelectorAll('button, select, input, textarea, .outside-quote')].filter(e => {{ const b = e.getBoundingClientRect(); return b.left < r.left - 1 || b.right > r.right + 1 || b.left < 0 || b.right > innerWidth; }}).map(e => e.outerHTML.slice(0, 80)).join(' ') + (document.documentElement.scrollWidth > innerWidth ? '창이 옆으로 굴러감' : ''); }})()"));
}
