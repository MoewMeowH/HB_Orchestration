using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Chat;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>
/// 새 대화 화면이 기록과 알림을 맞추는 차례. 기록(MessagesJson)과 SSE를 브라우저 안에서 가짜로 바꿔, 실제로는 드물게 겹치는 순서를 그대로 만든다.
/// 가짜 기록은 서버와 같은 규칙으로 쪽을 나눈다 (50개, after가 한 쪽을 넘으면 reset).
/// </summary>
public sealed class ReactChatOrderTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Fake = """
        (() => {
          const real = fetch;
          window.rec = [];
          window.say = (kind, line, text, more) => ({ key: kind + ':' + line, kind, line, at: '2026-01-01T00:00:00Z', who: { name: kind, letter: 'x' }, html: '<p>' + text + '</p>', head: text.slice(0, 80), chars: text.length, narration: false, interim: false, fold: false, failed: false, ...more });
          window.fetch = async (u, o) => {
            const q = new URL(String(u), location.href).searchParams;
            if (window.failing && String(u).includes(window.failing)) throw new TypeError('시험: 끊김');
            if (window.held && String(u).includes(window.held)) await new Promise((r) => { window.release = r; });
            if (q.get('handler') === 'OutsideAsk' && window.asks) return new Response(JSON.stringify(window.asks[q.get('ask')]));
            if (q.get('handler') !== 'MessagesJson') return real(u, o);
            const after = q.get('after'), before = q.get('before');
            const reset = after !== null && rec.filter((m) => m.line > +after).length > 50;
            const end = before === null ? rec.length : rec.filter((m) => m.line < +before).length;
            const start = after !== null && !reset ? rec.length - rec.filter((m) => m.line > +after).length : Math.max(0, end - 50);
            return new Response(JSON.stringify({ items: rec.slice(start, end), trailing: window.trail ?? [], lastLine: rec.at(-1)?.line ?? -1, hasMore: start > 0, reset, session: window.session ?? 's' }));
          };
          window.EventSource = class { static CLOSED = 2; constructor(u) { this.url = u; if (u.includes('/events/')) window.es = this; setTimeout(() => this.onopen?.()); } close() {} };
          window.emit = (...list) => list.forEach((ev) => es.onmessage({ data: JSON.stringify(ev) }));
        })()
        """;
    private static readonly string Idle = Ev(new { kind = "snapshot", busy = false });

    private static string Ev(object ev) => JsonSerializer.Serialize(ev);
    private static string Start(string? prompt) => Ev(new { kind = "start", busy = true, prompt });
    private static string Delta(string text) => Ev(new { kind = "delta", text });
    private static string Stopped => Ev(new { kind = "end", ok = false });
    private static string Done => Ev(new { kind = "end", ok = true });

    /// <summary>record는 say(…)를 늘어놓은 JS. 방을 열어 기록을 받고 SSE가 붙은 데까지 간다.</summary>
    private async Task<ChatPage> OpenAsync(string record, Room? room = null, params string[] events)
    {
        room ??= app.Store.Create("ws", PermissionLevel.App, "opus", "순서 " + Guid.NewGuid().ToString("N")[..6]);
        var page = await browser.OpenAsync(app.NewUrl("/"), 1440, 900, $"[data-room=\"{room.Id}\"]");
        await page.EvalAsync(Fake);
        await page.EvalAsync($"window.rec = [{record}]");
        await ClickAsync(page, $"[data-room=\"{room.Id}\"]");
        await page.WaitForAsync($"window.es?.url.endsWith({Js(room.Id)}) && document.querySelector('.composer .hint')", "붙음");
        await EmitAsync(page, events.Length == 0 ? [Idle] : events);
        return page;
    }

    /// <summary>알림을 한꺼번에 넣고 화면이 다 그릴 때까지 기다린다.</summary>
    private static async Task EmitAsync(ChatPage page, params string[] events)
    {
        await page.EvalAsync($"emit({string.Join(",", events)})");
        await SettleAsync(page);
    }
    private static Task SettleAsync(ChatPage page) => page.EvalAsync("new Promise((r) => setTimeout(r, 300))");
    private static Task RecordAsync(ChatPage page, string more) => page.EvalAsync($"rec.push({more})");

    /// <summary>보이는 말을 차례대로. 기록에 없는 말은 앞에 '?'.</summary>
    private static async Task<string[]> SeenAsync(ChatPage page) =>
        [.. (await page.EvalAsync<string>("[...document.querySelectorAll('.feed .msg')].filter((m) => m.querySelector('.body')?.textContent.trim()).map((m) => (m.matches('.unsaved') ? '?' : '') + m.querySelector('.body').textContent.trim()).join('\\n')")).Split('\n')];

    [ReactFact]
    public async Task OpenWhileThinking_MyWordsOnce_EvenAfterStop()
    {
        await using var page = await OpenAsync("say('user', 1, 'q'), say('conductor', 2, 'a'), say('user', 3, 'new')", null, Ev(new { kind = "snapshot", busy = true, prompt = "new" }));
        Assert.Equal(["q", "a", "new"], await SeenAsync(page));
        await EmitAsync(page, Ev(new { kind = "snapshot", busy = true, prompt = "new" })); // 첫 답 전에 한 번 더 붙음
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "a", "new"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>다른 창에서 답을 되돌리고 더 길게 말했으면 줄 수로는 알 수 없다 — 세션이 바뀐 것을 보고 통째로 다시 받는다.</summary>
    [ReactFact]
    public async Task RecordOfAnotherSession_ReplacesTheWholePage()
    {
        await using var page = await OpenAsync("say('user', 1, 'q'), say('conductor', 2, 'a'), say('user', 3, 'old'), say('conductor', 4, 'old a'), say('user', 5, 'older'), say('conductor', 6, 'older a')");
        await page.EvalAsync("window.session = 't'; window.rec = [say('user', 1, 'q'), say('conductor', 2, 'a'), say('user', 3, 'new'), say('conductor', 7, 'new a')]");
        await EmitAsync(page, Start("new"), Done);
        Assert.Equal(["q", "a", "new", "new a"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>답이 기록에는 다 써졌는데 서버가 그 줄을 아직 처리하지 못한 순간에 열어도 내 말은 한 번 — 같은 말을 다시 보낸 것이면 둘 다 보인다.</summary>
    [ReactTheory]
    [InlineData("2025-12-31T23:59:59.9999999+00:00", new[] { "q", "a" })]
    [InlineData("2026-01-01T09:00:00.0000001+09:00", new[] { "q", "a" })]
    [InlineData("2026-01-01T00:00:01+00:00", new[] { "q", "a", "q" })]
    [InlineData(null, new[] { "q", "a", "q" })]
    public async Task OpenWhileAnswerIsRecorded_MyWordsOnce(string? startedAt, string[] seen)
    {
        await using var page = await OpenAsync("say('user', 1, 'q'), say('conductor', 2, 'a')", null,
            Ev(new { kind = "snapshot", busy = true, prompt = "q", text = startedAt?.StartsWith("2026-01-01T00:00:01") == false ? "a" : "", startedAt }));
        Assert.Equal(seen, await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>'/' 명령 · '!' 결과는 기록에 다른 모양으로 남는다 (`/이름` 인자 · `! 명령` + 출력).</summary>
    [ReactFact]
    public async Task SlashAndShellWords_MatchTheirRecordedShape()
    {
        const string shell = "<bash-input>echo hi</bash-input>\n<bash-stdout>hi</bash-stdout>";
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("/review a b"), Delta("part"));
        await RecordAsync(page, "say('user', 2, '`/review` a b')");
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "`/review` a b", "?part"], await SeenAsync(page));
        await EmitAsync(page, Start(shell));
        await RecordAsync(page, "say('user', 4, '`! echo hi` ```text hi```')");
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "`/review` a b", "?part", "`! echo hi` ```text hi```"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    private static object Asked(string state, string text) => new
    {
        id = "k1", at = "2026-01-01T00:00:00Z", question = "밖에", html = "<p>밖에</p>", quotes = Array.Empty<object>(),
        answers = new[] { new { ai = "codex", name = "Codex", model = "", modelName = "M", state, text, html = state == "done" ? $"<p>{text}</p>" : null, startedAt = "2026-01-01T00:00:00Z" } },
    };
    private static string AskedEv(string state, string text) => Ev(new { kind = "outside-ask", outsideAsk = Asked(state, text) });
    private static string AskDelta(string text) => Ev(new { kind = "outside-ask-delta", outsideId = "k1", outsideAi = "codex", text });
    private static string AskRecord(string state, string text, int? line = null) => $"{{ key: 'outside:k1', kind: 'outside-ask', line: {line?.ToString() ?? "null"}, at: '2026-01-01T00:00:00Z', ask: {Ev(Asked(state, text))} }}";

    /// <summary>지휘자가 쓰는 중에 밖에 물어도 두 말풍선이 갈라지지 않고, 답이 끝나 기록이 와도 카드는 하나다.</summary>
    [ReactFact]
    public async Task AskedOutsideWhileWriting_KeepsBothBubbles()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), Delta("half of "), AskedEv("busy", ""), AskDelta("out"), Delta("the answer"), AskDelta("side"));
        Assert.Equal(["q", "go", "outside", "half of the answer"], await SeenAsync(page));
        await RecordAsync(page, "say('user', 2, 'go'), say('conductor', 3, 'half of the answer')");
        await page.EvalAsync($"window.trail = [{AskRecord("busy", "outside")}]");
        await EmitAsync(page, Done, Ev(new { kind = "idle" }), AskDelta(" more"));
        Assert.Equal(["q", "go", "half of the answer", "outside more"], await SeenAsync(page));
        await EmitAsync(page, Start("next"), Delta("n")); // 다음 턴이 시작돼도 남는다
        Assert.Equal(["q", "go", "half of the answer", "outside more", "next", "n"], await SeenAsync(page));
        await EmitAsync(page, AskedEv("done", "outside more!"));
        Assert.Equal(["q", "go", "half of the answer", "outside more!", "next", "n"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>다시 붙으면 답하는 중인 것은 받은 데서 잇고, 끊긴 사이 끝난 것은 다시 받는다. 카드는 늘 하나.</summary>
    [ReactFact]
    public async Task AskedOutside_ReconnectsMidAnswer_AndCatchesMissedEnd()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), AskedEv("busy", ""), AskDelta("a"));
        await page.EvalAsync($"window.trail = [{AskRecord("busy", "abc")}]");
        await EmitAsync(page, Ev(new { kind = "snapshot", busy = true, prompt = "go", text = "w", outsideAsks = new[] { Asked("busy", "abc") } }), AskDelta("d"));
        Assert.Equal(["abcd", "go", "w"], (await SeenAsync(page))[1..]);
        await page.EvalAsync($"window.asks = {{ k1: {Ev(Asked("done", "abcdef"))} }}");
        await EmitAsync(page, Ev(new { kind = "snapshot", busy = true, prompt = "go", text = "w" }));
        Assert.Equal(["abcdef", "go", "w"], (await SeenAsync(page))[1..]);
        page.AssertNoErrors();
    }

    private static string Closed => Ev(new { kind = "background-closed", text = "작업을 껐어요", logged = true });
    private const string ClosedLines = "[...document.querySelectorAll('.feed .system, .feed .live-line')].filter((e) => e.textContent.includes('작업을 껐어요')).length";

    /// <summary>작업은 답이 흐르는 아무 때나 꺼진다 — 그 줄이 쓰던 말풍선을 둘로 나누지 않고, 멈춘 턴의 글이 또 남지 않는다.</summary>
    [ReactFact]
    public async Task TaskClosedWhileWriting_KeepsOneBubble()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), Delta("half of "), Closed, Delta("the answer"));
        Assert.Equal(["q", "go", "half of the answer"], await SeenAsync(page));
        Assert.Equal(1, await page.EvalAsync<int>(ClosedLines));
        await RecordAsync(page, "say('user', 2, 'go'), say('conductor', 3, 'half of the answer')");
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "go", "half of the answer"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>답이 끝나고 쉬기 전에 온 끈 줄은 기록에서 한 번만 보인다.</summary>
    [ReactFact]
    public async Task TaskClosedBetweenEndAndIdle_ShownOnce()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), Delta("a"));
        await RecordAsync(page, "say('user', 2, 'go'), say('conductor', 3, 'a'), say('system', 4, '작업을 껐어요')");
        await EmitAsync(page, Done, Closed, Ev(new { kind = "idle" }));
        Assert.Equal(1, await page.EvalAsync<int>(ClosedLines));
        page.AssertNoErrors();
    }

    /// <summary>작업 설명이 길어도 꺼지는 시각은 잘리지 않는다.</summary>
    [ReactFact]
    public async Task LongTaskName_KeepsTheTimeVisible()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')", null,
            Ev(new { kind = "snapshot", busy = false, backgroundCount = 1, tasks = new[] { new { id = "b1", kind = "command", description = string.Concat(Enumerable.Repeat("긴 설명 ", 80)), since = "2099-01-01T00:00:00Z", until = "2099-01-01T02:00:00Z" } } }));
        Assert.True(await page.EvalAsync<bool>("""
            (() => {
              const row = document.querySelector('.bg-task'), time = [...row.querySelectorAll('span')].find((e) => /에 꺼요$/.test(e.textContent));
              return time.scrollWidth <= time.clientWidth + 1 && time.getBoundingClientRect().right <= row.getBoundingClientRect().right + 1;
            })()
            """));
        page.AssertNoErrors();
    }

    /// <summary>Codex는 중간 글도 보통 글로 흘리고 기록에는 요약(narration)으로 남긴다.</summary>
    [ReactFact]
    public async Task Stop_RecordedNarrationIsNotShownAgain()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), Delta("look first"), Ev(new { kind = "tool", text = "Read" }), Delta("half"));
        await RecordAsync(page, "say('user', 2, 'go'), say('conductor', 3, 'look first', { narration: true }), say('conductor', 5, 'half')");
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "go", "look first", "half"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Stop_TurnLongerThanAPage_NothingRepeats()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, [Start("long"), .. Enumerable.Range(0, 60).SelectMany(i => new[] { Delta($"step {i}."), Ev(new { kind = "tool", text = "Read" }) }), Delta("cut off")]);
        await RecordAsync(page, "say('user', 2, 'long'), ...Array.from({ length: 60 }, (_, i) => say('conductor', 3 + i, `step ${i}.`))");
        await EmitAsync(page, Stopped);
        await SettleAsync(page);
        string[] expected = ["q", "long", .. Enumerable.Range(0, 60).Select(i => $"step {i}."), "?cut off"];
        Assert.Equal(expected, await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>턴 도중 프로필 · 권한을 바꾸면 쪽 전체 다시 받기는 턴이 끝난 뒤로 미룬다.</summary>
    [ReactFact]
    public async Task ProfilesChangedMidTurn_NothingTwice_RefreshedAtTheEnd()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("go"), Delta("one"));
        await RecordAsync(page, "say('user', 2, 'go'), say('conductor', 3, 'one')");
        await page.EvalAsync("rec[0].who = { name: '새이름', letter: '새' }");
        await EmitAsync(page, Ev(new { kind = "profiles" }));
        Assert.Equal(["q", "go", "one"], await SeenAsync(page));
        await EmitAsync(page, Done);
        Assert.Equal(["q", "go", "one"], await SeenAsync(page));
        Assert.Contains("새이름", await page.EvalAsync<string>("document.querySelector('.history .msg .who').textContent"));
        page.AssertNoErrors();
    }

    /// <summary>멈춘 턴의 끝을 맞출 때 다음 턴의 말이 이미 기록에 있어도, 멈춘 턴의 글이 그 위에 남는다.</summary>
    [ReactFact]
    public async Task Interrupt_StoppedTextStaysAboveNextTurn()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("first"), Delta("half"));
        await RecordAsync(page, "say('user', 2, 'first'), say('user', 3, 'second')");
        await EmitAsync(page, Stopped, Start("second"));
        await RecordAsync(page, "say('conductor', 4, 'answer')");
        await EmitAsync(page, Delta("answer"), Done);
        Assert.Equal(["q", "first", "?half", "second", "answer"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>긴 턴의 앞 말을 받아 둔 채 짧은 턴이 끝나도 받아 둔 말이 남는다.</summary>
    [ReactFact]
    public async Task ShortTurnAfterLongOne_KeepsLoadedOlderWords()
    {
        await using var page = await OpenAsync("say('user', 1, 'q'), ...Array.from({ length: 70 }, (_, i) => say('conductor', 2 + i, `old ${i}`))");
        await page.EvalAsync("document.querySelector('.older')?.click()");
        await page.WaitForAsync("!document.querySelector('.older') && document.querySelectorAll('.history .msg').length === 71", "앞 말");
        await EmitAsync(page, Start("next"), Delta("ok"));
        await RecordAsync(page, "say('user', 80, 'next'), say('conductor', 81, 'ok')");
        await EmitAsync(page, Done);
        string[] expected = ["q", .. Enumerable.Range(0, 70).Select(i => $"old {i}"), "next", "ok"];
        Assert.Equal(expected, await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>앞 쪽을 받는 사이 기록이 짧게 다시 쓰였으면 섞지 않고 다시 받는다. 받지 못하면 단추가 말한다.</summary>
    [ReactFact]
    public async Task OlderPage_RecordRewritten_ReloadsAll_FailureSaysSo()
    {
        await using var page = await OpenAsync("...Array.from({ length: 120 }, (_, i) => say('conductor', 1 + i, `old ${i}`))");
        await page.EvalAsync("window.failing = 'before='");
        await page.EvalAsync("document.querySelector('.older').click()");
        await page.WaitForAsync("document.querySelector('.older').textContent.includes('받지 못했어요')", "실패 표시");
        await page.EvalAsync("(() => { window.failing = null; window.rec = Array.from({ length: 60 }, (_, i) => say('conductor', 1 + i, `new ${i}`)); document.querySelector('.older').click(); })()");
        await page.WaitForAsync("[...document.querySelectorAll('.history .body')].some((b) => b.textContent === 'new 59')", "새 기록");
        await SettleAsync(page);
        Assert.DoesNotContain(await SeenAsync(page), t => t.StartsWith("old"));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task SearchTarget_NotReachable_SaysSo()
    {
        var room = app.Room("못 가는 말", ChatApp.User("q", 0), ChatApp.Conductor("먼곳낱말", 1));
        await using var page = await OpenAsync("...Array.from({ length: 60 }, (_, i) => say('conductor', 100 + i, `old ${i}`))", room);
        await page.EvalAsync("window.failing = 'before='");
        await TypeAsync(page, ".search", "먼곳낱말");
        await page.WaitForAsync("document.querySelector('.hit-row')", "검색 결과");
        await ClickAsync(page, ".hit-row");
        await page.WaitForAsync("document.querySelector('.reach-fail')", "못 갔다는 표시");
        page.AssertNoErrors();
    }

    // ---- 입력칸 ----

    /// <summary>머리의 상태에는 MCP 도구의 긴 이름이 아니라 도구 이름만.</summary>
    [ReactFact]
    public async Task Header_ShowsShortToolName()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("일해 줘"), Ev(new { kind = "face", face = "Tool", text = "mcp__hb-orchestration__run_mode" }));
        Assert.EndsWith(" · run_mode", await page.EvalAsync<string>("document.querySelector('.hdr-sub').textContent"));
        page.AssertNoErrors();
    }

    // ---- 기다리는 동안 ----

    private const string Waiting = "[...document.querySelectorAll('.feed-in .wait-line')].filter((e) => e.checkVisibility()).map((e) => e.textContent).join('|')";
    /// <summary>화면의 시계를 세우고 나아가게 한다 — 바쁜 PC에서 시험이 늦어도 같은 시간이 보이게.</summary>
    private static Task ClockAsync(ChatPage page, int seconds) =>
        page.EvalAsync($"(() => {{ window.clock = (window.clock ?? Date.now()) + {seconds * 1000}; Date.now = () => window.clock; }})()");

    /// <summary>점 셋 옆의 시간은 마지막으로 움직인 때부터 센다. 잠깐이면 보이지 않고, 카드에 답한 뒤와 새 도구 뒤에는 처음부터.</summary>
    [ReactFact]
    public async Task Waiting_ShowsTimeSinceLastMove()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await ClockAsync(page, 0);
        await EmitAsync(page, Start("일해 줘"));
        Assert.Equal("", await page.EvalAsync<string>(Waiting));
        await ClockAsync(page, 65);
        await page.WaitForAsync($"{Waiting} === '1:05'", "흐른 시간");
        await EmitAsync(page, Ev(new { kind = "face", face = "Thinking" }), Ev(new { kind = "queued" })); // 움직인 것이 아니다
        Assert.Equal("1:05", await page.EvalAsync<string>(Waiting));
        foreach (var moved in new[] { new { kind = "tool", text = "Read" }, new { kind = "approval-done", text = "거절" } })
        {
            await EmitAsync(page, Ev(moved));
            Assert.Equal((moved.kind, ""), (moved.kind, await page.EvalAsync<string>(Waiting)));
            await ClockAsync(page, 7);
            await page.WaitForAsync($"{Waiting} === '0:07'", moved.kind + " 뒤의 시간");
        }
        page.AssertNoErrors();
    }

    /// <summary>요약하는 동안은 그렇다고 말한다 — 앞 글 뒤에서도, 도중에 연 화면에서도(시간은 이어서). 끝나면 점 셋으로 돌아간다.</summary>
    [ReactFact]
    public async Task Compacting_SaysSo_AlsoWhenReopened()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await ClockAsync(page, 0);
        await EmitAsync(page, Start("일해 줘"), Delta("앞 글"), Ev(new { kind = "compacting", compacting = true }));
        Assert.Equal("대화를 요약하는 중 · 0:00", await page.EvalAsync<string>(Waiting));
        await EmitAsync(page, Ev(new { kind = "snapshot", busy = true, text = "앞 글", compacting = true, quietMs = 72_000 }));
        Assert.Equal("대화를 요약하는 중 · 1:12", await page.EvalAsync<string>(Waiting));
        await EmitAsync(page, Ev(new { kind = "compacting", compacting = false }), Ev(new { kind = "tool", text = "Read" }));
        Assert.Equal("", await page.EvalAsync<string>(Waiting));
        Assert.Equal(1, await page.EvalAsync<int>("[...document.querySelectorAll('.feed-in .typing')].filter((e) => e.checkVisibility()).length"));
        page.AssertNoErrors();
    }

    // ---- 답하는 중에 넣은 말 ----

    private static object[] Q(params string[] texts) => [.. texts.Select(t => new { id = "id-" + t, text = t, canSteer = !t.StartsWith('/') })];
    private static string Said(string text, params string[] left) => Ev(new { kind = "said", text, steered = Q(left) });
    private static Task<string> QueueAsync(ChatPage page) =>
        page.EvalAsync<string>("[...document.querySelectorAll('.queue')].map((q) => q.querySelector('.muted').textContent + ': ' + [...q.querySelectorAll('.queued')].map((c) => c.querySelector('.cut').textContent + [...c.querySelectorAll('.link')].map((b) => '[' + b.textContent + ']').join('')).join(', ')).join(' / ')");

    /// <summary>넣은 말은 입력칸 위에 있다가 읽히는 순간 대화의 그 자리로 옮겨 간다. 답이 끝나 기록으로 바뀌어도 한 번씩만 보인다.</summary>
    [ReactFact]
    public async Task Steered_MovesIntoTheAnswer_WhenRead()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("일해 줘"), Delta("앞 글"), Ev(new { kind = "queued", pendingItems = Q("나중 말", "/compact"), steered = Q("하나", "둘") }));
        Assert.Equal("곧 읽을 말 2: 하나, 둘 / 기다리는 말 2: 나중 말[끼어들기][멈추고 보내기], /compact[멈추고 보내기]", await QueueAsync(page));
        Assert.Equal(["q", "일해 줘", "앞 글"], await SeenAsync(page));
        await EmitAsync(page, Said("하나", "둘"), Said("둘"), Delta("뒤 글"));
        Assert.Equal("", await QueueAsync(page));
        Assert.Equal(["q", "일해 줘", "앞 글", "하나", "둘", "뒤 글"], await SeenAsync(page));
        await RecordAsync(page, "say('user', 3, '일해 줘'), say('conductor', 4, '앞 글'), say('user', 5, '하나'), say('user', 6, '둘'), say('conductor', 7, '뒤 글')");
        await EmitAsync(page, Done, Ev(new { kind = "idle" }));
        Assert.Equal(["q", "일해 줘", "앞 글", "하나", "둘", "뒤 글"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>읽힌 뒤 새로 연 화면: 기록에 아직 없으면 알림의 것을, 벌써 있으면 기록의 것만 보인다. 이 턴 전에 했던 같은 말은 이 말이 아니다.</summary>
    [ReactTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Steered_ReadThenReopened_ShowsOnce(bool recorded)
    {
        await using var page = await OpenAsync(
            "say('user', 1, '넣은 말'), say('conductor', 2, 'a'), say('user', 3, '일해 줘', { at: '2026-01-01T00:01:00Z' }), say('conductor', 4, '앞 글')" + (recorded ? ", say('user', 5, '넣은 말', { at: '2026-01-01T00:01:09Z' })" : ""),
            null, Ev(new { kind = "snapshot", busy = true, said = new[] { "넣은 말" }, startedAt = "2026-01-01T00:01:00Z", text = "뒤 글", steered = Q("아직") }));
        string[] want = ["넣은 말", "a", "일해 줘", "앞 글", "넣은 말", "뒤 글"];
        Assert.Equal("곧 읽을 말 1: 아직", await QueueAsync(page));
        Assert.Equal(want, await SeenAsync(page));
        await RecordAsync(page, (recorded ? "" : "say('user', 5, '넣은 말', { at: '2026-01-01T00:01:09Z' }), ") + "say('conductor', 6, '뒤 글')");
        await EmitAsync(page, Done, Ev(new { kind = "idle" }));
        Assert.Equal(want, await SeenAsync(page));
        Assert.Equal("", await QueueAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>첫 말과 같은 말을 넣은 뒤 새로 연 화면: 기록에 첫 말만 있으면 넣은 말도 보인다.</summary>
    [ReactFact]
    public async Task Steered_SameWordsAsFirst_ReopenedShowsBoth()
    {
        await using var page = await OpenAsync("say('user', 1, 'q'), say('conductor', 2, 'a'), say('user', 3, '계속', { at: '2026-01-01T00:01:00Z' })",
            null, Ev(new { kind = "snapshot", busy = true, prompt = "계속", said = new[] { "계속" }, startedAt = "2026-01-01T00:01:00Z", text = "뒤 글" }));
        Assert.Equal(["q", "a", "계속", "계속", "뒤 글"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>멈췄는데 기록에 들어가지 않은 말과 글은 그 차례대로 남는다. 안 읽힌 말은 곧 읽을 말에서 사라진다.</summary>
    [ReactFact]
    public async Task Steered_StoppedBeforeRecorded_StaysInPlace()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("계속"), Delta("앞 글"), Said("계속", "안 읽힘"), Delta("쓰던 글"));
        await RecordAsync(page, "say('user', 3, '계속'), say('conductor', 4, '앞 글')");
        await EmitAsync(page, Stopped);
        Assert.Equal(["q", "계속", "앞 글", "계속", "?쓰던 글"], await SeenAsync(page));
        Assert.Equal("", await QueueAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>Codex 방에는 끼어들기가 없다 — 단추도 칩에도.</summary>
    [ReactFact]
    public async Task Steer_IsHiddenInCodexRooms()
    {
        var room = app.Store.Create("ws", PermissionLevel.Command, "", "코덱스 끼어들기", shape: r => r with { Engine = RoomEngines.Codex });
        await using var page = await OpenAsync("say('user', 1, 'q')", room);
        await EmitAsync(page, Start("일해 줘"), Ev(new { kind = "queued", pendingItems = Q("나중 말") }));
        Assert.Equal("기다리는 말 1: 나중 말[멈추고 보내기]", await QueueAsync(page));
        Assert.Equal("중지|멈추고 보내기|보내기", await page.EvalAsync<string>("[...document.querySelectorAll('.island-acts .btn')].map(b => b.textContent).join('|')"));
        page.AssertNoErrors();
    }

    /// <summary>넣은 말과 같은 말을 이어 보내도 앞 답의 것을 가리지 않는다.</summary>
    [ReactFact]
    public async Task Steered_SameWordsNext_KeepBoth()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await EmitAsync(page, Start("일해 줘"), Said("계속"), Delta("a"));
        await RecordAsync(page, "say('user', 3, '일해 줘'), say('user', 4, '계속'), say('conductor', 5, 'a'), say('user', 6, '계속')");
        await EmitAsync(page, Done, Start("계속"), Delta("b"));
        Assert.Equal(["q", "일해 줘", "계속", "a", "계속", "b"], await SeenAsync(page));
        page.AssertNoErrors();
    }

    /// <summary>실행 전에 막힌 말은 첨부째 돌아온다 — 첨부가 빠지면 '!'로 시작하는 말이 셸 명령이 된다.</summary>
    [ReactFact]
    public async Task BlockedWords_ComeBackWithAttachment()
    {
        await using var page = await OpenAsync("say('user', 1, 'q')");
        await page.EvalAsync("(() => { const real = fetch; window.fetch = (u, o) => { if (String(u).includes('handler=Send')) { window.sent = o.body.get('text'); return Promise.resolve(new Response('{}')); } return real(u, o); }; })()");
        await DropFileAsync(page);
        await page.WaitForAsync("document.querySelector('.attach-chip')", "첨부");
        await TypeAsync(page, "#text", "!important 파일");
        await page.EvalAsync("document.querySelector('.island').requestSubmit()");
        await page.WaitForAsync("window.sent && !document.querySelector('.attach-chip')", "보냄");
        var sent = await page.EvalAsync<string>("window.sent");
        await EmitAsync(page, Start(sent), Ev(new { kind = "end", ok = false, prompt = sent, text = "막힘" }));
        await page.WaitForAsync("document.querySelector('#text').value === '!important 파일' && document.querySelector('.attach-chip')", "첨부째 돌아옴");
        page.AssertNoErrors();
    }

    /// <summary>올리는 사이 다른 방에 다녀와도 첨부가 보이고, 이어 써도 남는다.</summary>
    [ReactFact]
    public async Task UploadFinishedWhileAway_ShownAndKept()
    {
        var other = app.Store.Create("ws", PermissionLevel.Read, "opus", "딴 방");
        var room = app.Store.Create("ws", PermissionLevel.App, "opus", "올리는 방");
        await using var page = await OpenAsync("say('user', 1, 'q')", room);
        await page.EvalAsync("window.held = 'handler=Attach'");
        await DropFileAsync(page);
        await page.WaitForAsync("window.release", "올리는 중");
        await ClickAsync(page, $"[data-room=\"{other.Id}\"]");
        await page.WaitForAsync("document.querySelector('.hdr-title').textContent === '딴 방'", "다른 방");
        await ClickAsync(page, $"[data-room=\"{room.Id}\"]");
        await page.WaitForAsync("document.querySelector('.hdr-title').textContent === '올리는 방' && document.querySelector('.attach-chips')?.textContent.includes('올리는 중')", "돌아옴");
        await page.EvalAsync("(() => { window.held = null; release(); })()");
        await page.WaitForAsync("document.querySelector('.attach-chip')", "올라간 첨부");
        await TypeAsync(page, "#text", "이어 쓴 글");
        await SettleAsync(page);
        Assert.True(await page.EvalAsync<bool>("!!document.querySelector('.attach-chip')"));
        page.AssertNoErrors();
    }

    /// <summary>설정은 저장되고 백그라운드 작업 끝내기만 실패하면 스위치는 저장된 값을 보인다. 다른 창에서 바꾼 것도 바로 따라온다.</summary>
    [ReactFact]
    public async Task Switch_ShowsSavedValue_WhenEndRestFails_AndFromOtherWindow()
    {
        const string on = "[...document.querySelectorAll('.switch-chip')].find((b) => b.textContent === '외부 요청 전에 묻기').getAttribute('aria-checked') === ";
        var room = app.Store.Create("ws", PermissionLevel.App, "opus", "스위치");
        app.Store.Update(room.Id, r => r with { AskRunMode = true });
        await using var page = await OpenAsync("say('user', 1, 'q')", room,
            Ev(new { kind = "snapshot", busy = false, backgroundCount = 1, tasks = new[] { new { id = "b1", kind = "command", description = "job", since = "2099-01-01T00:00:00Z", until = "2099-01-01T02:00:00Z" } } }));
        await page.EvalAsync("(() => { window.confirm = () => true; window.failing = 'handler=EndRest'; })()");
        await page.WaitForAsync(on + "'true'", "켜져 있음");
        await ClickAsync(page, ".switch-chip", "외부 요청 전에 묻기");
        await page.WaitForAsync("document.querySelector('.island .error-line')", "실패 까닭");
        await SettleAsync(page);
        Assert.False(app.Store.Get(room.Id)!.AskRunMode);
        Assert.True(await page.EvalAsync<bool>(on + "'false'"));

        app.Store.Update(room.Id, r => r with { AskRunMode = true });
        await EmitAsync(page, Ev(new { kind = "rooms", text = room.Id }));
        await page.WaitForAsync(on + "'true'", "다른 창에서 켠 것");
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task RoomInfoFails_SaysSo_AndRetries()
    {
        var room = app.Store.Create("ws", PermissionLevel.App, "opus", "정보 없음");
        await using var page = await browser.OpenAsync(app.NewUrl("/"), 1440, 900, $"[data-room=\"{room.Id}\"]");
        await page.EvalAsync(Fake);
        await page.EvalAsync("window.failing = 'handler=ChatJson'");
        await ClickAsync(page, $"[data-room=\"{room.Id}\"]");
        await page.WaitForAsync("document.querySelector('.info-fail')", "못 받았다는 표시");
        await DropFileAsync(page);
        await page.WaitForAsync("document.querySelector('.island .error-line')", "놓은 파일의 까닭");
        await page.EvalAsync("window.failing = null");
        await ClickAsync(page, ".info-fail .btn");
        await page.WaitForAsync("document.querySelector('.island .switch-chip') && !document.querySelector('.info-fail')", "다시 받음");
        page.AssertNoErrors();
    }

    private static Task DropFileAsync(ChatPage page) => page.EvalAsync("(() => { const d = new DataTransfer(); d.items.add(new File(['x'], 'note.txt', { type: 'text/plain' })); " +
        "document.querySelector('.main').dispatchEvent(new DragEvent('drop', { dataTransfer: d, bubbles: true, cancelable: true })); })()");
}
