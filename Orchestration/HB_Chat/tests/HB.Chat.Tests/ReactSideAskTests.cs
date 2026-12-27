using System.Net;
using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>옆 질문 칸 (실제 브라우저 · 처리기). 옆 질문의 claude는 fake-side-ask.ps1.</summary>
public sealed class ReactSideAskTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Box = ".side-ask", Ask = Box + " textarea", Send = Box + " .btn.primary", Input = "#text";
    private const string Answers = "[...document.querySelectorAll('.side-ask-turn .body')].map(b => b.innerText.trim()).join('|')";
    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();
    private SideAskView? Now(Room room) => Hub.SideAsks.Snapshot(room.Id);
    private string Gate(string name) => Path.Combine(app.Dir, name);

    private Task<ChatPage> OpenAsync(Room room, int width = 1440, int height = 900, string view = "") =>
        browser.OpenAsync(app.NewUrl($"/Room/{room.Id}{view}"), width, height, ".hdr-title");
    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name));
    }
    private static Task<string> ValueAsync(ChatPage page, string selector) => page.EvalAsync<string>($"document.querySelector('{selector}').value");
    private static Task EnterAsync(ChatPage page, string selector) =>
        page.EvalAsync($"document.querySelector('{selector}').dispatchEvent(new KeyboardEvent('keydown', {{ key: 'Enter', bubbles: true, cancelable: true }}))");

    /// <summary>+ 메뉴를 연다 — 단추는 방 정보가 온 뒤에 생긴다.</summary>
    private static async Task OpenPlusAsync(ChatPage page)
    {
        await page.WaitForAsync("document.querySelector('.island .menu > button')", "+ 단추");
        await ClickAsync(page, ".island .menu > button");
    }

    private static async Task SayAsync(ChatPage page, string text)
    {
        await TypeAsync(page, Input, text);
        await ClickAsync(page, ".island .btn.primary");
    }

    [ReactFact]
    public async Task Menu_Ask_FollowUp_Quote_New_Close()
    {
        var room = app.Room("옆 질문", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await OpenAsync(room);
        Assert.False(await page.EvalAsync<bool>($"!!document.querySelector('{Box}')"));
        await OpenPlusAsync(page);
        await ClickAsync(page, ".menu-items.up button", "옆 질문");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}')", "칸이 열리고 초점");
        Assert.True(await page.EvalAsync<bool>($"document.querySelector('{Box}').nextElementSibling.matches('.composer')")); // 입력칸 바로 위

        await TypeAsync(page, Ask, "say **굵은** 답");
        await EnterAsync(page, Ask);
        await page.WaitForAsync("document.querySelector('.side-ask-turn .body strong')?.textContent === '굵은' && document.querySelector('.side-ask-turn .side-ask-acts')", "그린 답", ChatPage.TurnWait);
        Assert.Equal("", await ValueAsync(page, Ask));
        await ShotAsync(page, "sideask-wide.png");

        // 이어 묻기
        await page.WaitForAsync($"document.querySelector('{Ask}')?.placeholder === '이어서 묻기' && document.querySelector('{Box} .cut').textContent.startsWith('처음 물은 때까지')", "이어 물을 수 있음", ChatPage.TurnWait);
        await TypeAsync(page, Ask, "say 둘째");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"{Answers} === '굵은 답|둘째' && document.querySelectorAll('.side-ask-turn .side-ask-acts').length === 2", "이어진 답", ChatPage.TurnWait);
        // 본 대화에는 아무것도 없다
        Assert.Equal(2, await page.EvalAsync<int>("document.querySelectorAll('.feed .msg').length"));
        Assert.DoesNotContain("say", File.ReadAllText(app.TranscriptPath(room.SessionId)));

        // 새로고침해도 남고, 입력칸에 넣으면 인용으로만 들어간다
        await page.EvalAsync("location.reload()");
        await page.WaitForAsync($"document.querySelector('{Box}') && {Answers} === '굵은 답|둘째'", "새로고침 뒤", ChatPage.TurnWait);
        await page.EvalAsync("window.copied = []; navigator.clipboard.writeText = async t => { copied.push(t); }");
        await ClickAsync(page, ".side-ask-turn:last-child .btn", "복사");
        Assert.Equal("둘째", await page.EvalAsync<string>("copied.join()"));
        await ClickAsync(page, ".side-ask-turn:last-child .btn", "입력칸에 넣기");
        await page.WaitForAsync("document.querySelector('.island .tag')?.textContent.includes('옆 질문 \"say 둘째\"의 답: 둘째')", "인용");
        Assert.Equal(2, await page.EvalAsync<int>("document.querySelectorAll('.feed .msg').length"));

        // 새로 묻기: 앞 것은 지워지고 빈 칸
        var first = Now(room)!.Id;
        await ClickAsync(page, Box + " .btn", "새로 묻기");
        await page.WaitForAsync($"!document.querySelector('.side-ask-turn') && document.activeElement === document.querySelector('{Ask}')", "빈 칸");
        await TypeAsync(page, Ask, "say 셋째");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"{Answers} === '셋째'", "새 답", ChatPage.TurnWait);
        Assert.NotEqual(first, Now(room)!.Id);

        await ClickAsync(page, Box + " [aria-label='옆 질문 닫기']");
        await page.WaitForAsync($"!document.querySelector('{Box}')", "닫힘");
        for (var i = 0; i < 100 && Now(room) is not null; i++) await Task.Delay(50); // 칸은 서버의 답을 기다리지 않고 닫힌다
        Assert.Null(Now(room));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Btw_WhileRoomAnswers_NoQueue_Stop_Errors()
    {
        var room = app.Room("답하는 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await OpenAsync(room);
        Assert.Null(Hub.Send(room.Id, "sleep")); // 멈출 때까지 끝나지 않는 답
        try
        {
            await page.WaitForAsync("document.querySelector('.island .btn.danger')", "답하는 중", ChatPage.TurnWait);
            await TypeAsync(page, Input, "/bt");
            await page.WaitForAsync("document.querySelector('.cmd-item')?.textContent.startsWith('/btw 물음')", "/ 목록", ChatPage.TurnWait);
            await SayAsync(page, $"/btw wait {Gate("btw")}");
            await page.WaitForAsync($"{Answers} === 'half'", "흐르는 답", ChatPage.TurnWait);
            Assert.Equal("", await ValueAsync(page, Input));
            Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.queued')"));
            await ShotAsync(page, "sideask-busy.png");

            await SayAsync(page, "/btw 또"); // 아직 답하는 중 — 까닭을 보이고 쓴 글은 돌려준다
            await page.WaitForAsync($"document.querySelector('.island .error-line')?.textContent === {Js(SideAsks.BusyError)}", "까닭");
            Assert.Equal("/btw 또", await ValueAsync(page, Input));
            await ClickAsync(page, Box + " .btn", "멈춤");
            await page.WaitForAsync("document.querySelector('.side-ask-note')?.textContent === '멈췄어요.'", "멈춤", ChatPage.TurnWait);
            Assert.True(Hub.IsBusy(room.Id));
            Assert.Equal("half", await page.EvalAsync<string>(Answers));

            await SayAsync(page, "/btw say 이어서"); // 열린 옆 질문이 있으면 거기에 이어서
            await page.WaitForAsync($"{Answers} === 'half|이어서'", "이어진 답", ChatPage.TurnWait);
        }
        finally { Hub.Stop(room.Id); }
    }

    [ReactFact]
    public async Task Btw_Alone_OpensBox_EndedOne_AsksAnew()
    {
        var room = app.Room("쉬는 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await OpenAsync(room);
        await SayAsync(page, "/btw");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}')", "칸만 열림");
        Assert.Null(Now(room));
        await TypeAsync(page, Ask, "die");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"document.querySelector('.side-ask-note')?.textContent === 'fake died' && !document.querySelector('{Ask}')", "까닭 · 이어 묻지 못함", ChatPage.TurnWait);
        await SayAsync(page, "/btw");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}')", "다시 열림");
        await TypeAsync(page, Ask, "say 다시");
        await ClickAsync(page, Send);
        await page.WaitForAsync($"{Answers} === '다시'", "새 답", ChatPage.TurnWait);

        var empty = app.Store.Create("ws", PermissionLevel.Read, "opus", "빈 방");
        await using var other = await OpenAsync(empty);
        await SayAsync(other, "/btw");
        await TypeAsync(other, Ask, "물음");
        await ClickAsync(other, Send);
        await other.WaitForAsync($"document.querySelector('{Box} .error-line')?.textContent.startsWith('아직 대화가 없어요')", "까닭");
        Assert.Equal("물음", await ValueAsync(other, Ask));
    }

    /// <summary>물음을 보내는 중에 닫으면 다시 열리지 않고 서버에도 남지 않는다. 보내는 동안 고쳐 쓴 물음은 남는다.</summary>
    [ReactFact]
    public async Task SlowSend_CloseStaysClosed_EditedTextStays()
    {
        var room = app.Room("느린 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await OpenAsync(room);
        await page.EvalAsync("""
            window.sent = 0; window.closes = 0; const real = fetch;
            window.fetch = async (url, o) => {
              const ask = String(url).endsWith('handler=SideAsk');
              if (ask) { sent++; await new Promise(r => { window.release = r; }); }
              const res = await real(url, o);
              if (String(url).endsWith('handler=SideAskClose')) closes++;
              return res;
            };
            window.shown = 0; new MutationObserver(() => { if (document.querySelector('.side-ask')) shown++; }).observe(document.body, { childList: true, subtree: true });
            """);
        await SayAsync(page, "/btw");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}')", "칸");
        await TypeAsync(page, Ask, $"wait {Gate("never")}");
        await ClickAsync(page, Send);
        await page.WaitForAsync("sent === 1 && window.release", "보내는 중");
        await ClickAsync(page, Box + " [aria-label='옆 질문 닫기']");
        await page.WaitForAsync($"!document.querySelector('{Box}')", "닫힘");
        await page.EvalAsync("shown = 0; release(); window.release = null;");
        await page.WaitForAsync("closes === 1", "서버에서도 닫음", ChatPage.TurnWait);
        await page.EvalAsync("new Promise(r => setTimeout(r, 300))");
        Assert.Equal(0, await page.EvalAsync<int>("shown"));
        Assert.Null(Now(room));

        await SayAsync(page, "/btw");
        await page.WaitForAsync($"document.activeElement === document.querySelector('{Ask}')", "다시 열림");
        await TypeAsync(page, Ask, "say 첫째");
        await ClickAsync(page, Send);
        await page.WaitForAsync("sent === 2 && window.release", "보내는 중");
        await TypeAsync(page, Ask, "다음 물음");
        await page.EvalAsync("release()");
        await page.WaitForAsync($"{Answers} === '첫째'", "답", ChatPage.TurnWait);
        Assert.Equal("다음 물음", await ValueAsync(page, Ask));
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task CodexRoom_HasNoMenuItems()
    {
        const string Items = "[...document.querySelectorAll('.menu-items button')].map(b => b.textContent).join('|')";
        var room = app.Store.Create("ws", PermissionLevel.Read, "", "코덱스", shape: r => r with { Engine = RoomEngines.Codex });
        await using var page = await OpenAsync(room);
        await OpenPlusAsync(page);
        await page.WaitForAsync($"{Items}.includes('파일 첨부')", "메뉴");
        Assert.DoesNotContain("옆 질문", await page.EvalAsync<string>(Items));
    }

    [ReactTheory]
    [InlineData(364, 491)]
    [InlineData(284, 251)]
    public async Task Mini_Fits(int width, int height)
    {
        var room = app.Room("미니", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        await using var page = await OpenAsync(room, width, height, "?view=mini");
        Assert.Null(Hub.AskSide(room.Id, "say " + string.Join(" ", Enumerable.Repeat("길게 이어지는 답이에요.", 60)), null));
        await page.WaitForAsync("document.querySelector('.side-ask-turn .side-ask-acts')", "답", ChatPage.TurnWait);
        await page.WaitForAsync($"document.querySelector('{Ask}')", "이어 묻기", ChatPage.TurnWait);
        await page.EvalAsync("new Promise(r => setTimeout(r, 300))");
        await ShotAsync(page, $"sideask-mini-{width}.png");
        foreach (var part in new[] { Input, ".island-acts", Ask, Send, Box + " [aria-label='옆 질문 닫기']" })
            Assert.Equal("", await page.EvalAsync<string>($"(r => r.height > 0 && r.top >= 0 && r.left >= 0 && r.right <= innerWidth && r.bottom <= innerHeight ? '' : {Js(part)} + JSON.stringify(r))(document.querySelector({Js(part)}).getBoundingClientRect())"));
        Assert.True(await page.EvalAsync<bool>("(b => b.scrollHeight - b.scrollTop - b.clientHeight < 5)(document.querySelector('.side-ask-turns'))"), "답의 끝을 따라 내려감");
        page.AssertNoErrors();
    }

    /// <summary>방을 지우거나 새 대화로 넘어가면 옆 질문도 끝난다.</summary>
    [Theory]
    [InlineData("Trash")]
    [InlineData("NewSession")]
    public async Task RoomGoes_SideAskGoes(string handler)
    {
        var room = app.Room("가는 방", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        using var client = new AppClient(app);
        var (code, why) = await client.PostAsync($"/Room/{room.Id}?handler=SideAsk", ("text", $"wait {Gate("never")}"));
        Assert.True(code == HttpStatusCode.OK, why);
        Assert.NotNull(Now(room));
        (code, why) = await client.PostAsync($"/Room/{room.Id}?handler={handler}");
        Assert.True(code is HttpStatusCode.OK or HttpStatusCode.Redirect, why);
        Assert.Null(Now(room));
    }

    [Fact]
    public async Task Handlers_RefuseWithReason_CodexHasNoCommand()
    {
        var room = app.Store.Create("ws", PermissionLevel.Read, "", "코덱스", shape: r => r with { Engine = RoomEngines.Codex });
        using var client = new AppClient(app);
        var (code, why) = await client.PostAsync($"/Room/{room.Id}?handler=SideAsk", ("text", "물음"));
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Contains("Codex", why);
        Assert.DoesNotContain("\"btw\"", await client.Http.GetStringAsync($"/Room/{room.Id}?handler=Commands"));
        Assert.Contains("\"btw\"", await client.Http.GetStringAsync($"/Room/{app.Room("보통", ChatApp.User("안녕", 1)).Id}?handler=Commands"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/Room/x?handler=SideAskClose")).Code);
        // 화면을 거치지 않고 온 /btw는 본 대화로 가지 않는다
        (code, _) = await client.PostAsync($"/Room/{app.Room("바로", ChatApp.User("안녕", 1)).Id}?handler=Send", ("text", "/btw 물음"));
        Assert.Equal(HttpStatusCode.BadRequest, code);
    }
}
