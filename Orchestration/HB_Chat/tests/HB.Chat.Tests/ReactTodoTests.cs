using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>부탁한 일 화면: 곁칸 탭과 모두 보기 (넓은 창 · 좁은 창). 진짜 claude 대신 TestData/fake-claude.ps1.</summary>
public sealed class ReactTodoTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private UserTodos Todos => app.Services.GetRequiredService<UserTodos>();

    private Room Room(string title, params TodoAdd[] add)
    {
        app.Room("기록 폴더"); // 가짜 claude가 기록을 쓸 폴더를 만든다
        var room = app.Store.Create("ws", PermissionLevel.Command, "", title);
        Assert.Null(Todos.Apply(room.Id, add, [], DateTimeOffset.Now).Error);
        return room;
    }

    private static string Item(UserTodo t) => $"[data-todo='{t.Id}']";
    private static Task<string> TextAsync(ChatPage page, string selector) => page.EvalAsync<string>($"document.querySelector({Js(selector)}).textContent");

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "light", "dark" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
    }

    private static async Task AssertFits(ChatPage page, string box) =>
        Assert.Equal("", await page.EvalAsync<string>($"(() => {{ const b = document.querySelector({Js(box)}).getBoundingClientRect(); return [...document.querySelectorAll({Js(box + " *")})].filter(e => {{ const r = e.getBoundingClientRect(); return r.width && (r.right > b.right + 1 || r.left < b.left - 1); }}).map(e => e.outerHTML.slice(0, 80)).join('|'); }})()"));

    [ReactTheory]
    [InlineData(1440)]
    [InlineData(384)]
    public async Task Tab_RunsCommand_ChecksItself_ThenTells(int width)
    {
        var room = Room($"곁칸 {width}", new("앱 설정의 MCP 목록에서 하나 빼기"), new("되는 명령", "echo todo-ran"),
            new("아주 길어서 좁은 곁칸에서는 한 줄에 다 들어가지 않는 이름을 가진 안 되는 명령", "cmd /c \"echo 아주 길어서 한 줄에 다 보이지 않는 명령이에요 아주 길어서 한 줄에 다 보이지 않는 명령이에요 & exit 3\""), new("그만둘 일"));
        var (plain, good, bad, drop) = Todos.Of(room.Id) is var all ? (all[0], all[1], all[2], all[3]) : default;
        await using var page = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}"), width, 900, "#text");
        if (width < 760) await ClickAsync(page, ".dock-btn");
        await TabAsync(page, "todos");
        await page.WaitForAsync("document.querySelectorAll('#panel-todos [data-todo]').length === 4", "네 가지");
        Assert.Equal("4", await TextAsync(page, "[data-tab=todos] .tab-count"));

        var code = Js(Item(bad) + " .todo-cmd code");
        await page.WaitForAsync($"(c => c.scrollWidth <= c.clientWidth && c.offsetHeight > 30)(document.querySelector({code}))", "자르지 않은 명령 전문");
        await ClickAsync(page, $"{Item(bad)} .todo-cmd .btn");
        await page.WaitForAsync($"document.querySelector({Js(Item(bad) + " .todo-ran")})?.textContent.includes('종료 코드 3')", "안 된 까닭", ChatPage.TurnWait);
        await page.WaitForAsync($"document.querySelector({Js(Item(bad) + " .todo-cmd .btn")}).textContent === '▶ 다시'", "다시 돌리기");
        await page.WaitForAsync($"!document.querySelector({Js(Item(good) + " .todo-cmd .btn")}).disabled", "앞 명령이 끝남", ChatPage.TurnWait);
        await ClickAsync(page, $"{Item(plain)} .todo-box");
        await page.WaitForAsync($"document.querySelector({Js(".done " + Item(plain))})", "직접 체크");
        await page.WaitForAsync("!document.querySelector('.stop-btn, .island .btn.danger')", "답이 끝남", ChatPage.TurnWait);
        await ShotAsync(page, $"todos-tab-{width}");
        await AssertFits(page, "#panel-todos");

        await ClickAsync(page, $"{Item(good)} .todo-cmd .btn");
        await page.WaitForAsync($"document.querySelector({Js(".done " + Item(good))})", "저절로 체크", ChatPage.TurnWait);
        await ClickAsync(page, $"{Item(drop)} .todo-foot .link");
        await page.WaitForAsync($"document.querySelector({Js(".done " + Item(drop))})?.textContent.includes('안 하기로 함')", "안 할래요");
        await ClickAsync(page, $".done {Item(drop)} .todo-box");
        await page.WaitForAsync($"document.querySelector({Js(".todos:not(.done) " + Item(drop))})", "되돌리기");
        await page.WaitForAsync("document.querySelector('[data-tab=todos] .tab-count').textContent === '2'", "남은 수");
        page.AssertNoErrors();
    }

    /// <summary>PC에서는 한 번에 돌고, 도는 것에 멈추는 단추가 보인다.</summary>
    [ReactFact]
    public async Task Tab_StopsRunningCommand()
    {
        var room = Room("멈추기", new("오래 도는 것", "ping -n 60 127.0.0.1"), new("다음 것", "echo next"));
        var (first, next) = (Item(Todos.Of(room.Id)[0]), Item(Todos.Of(room.Id)[1]));
        await using var page = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}"), 1440, 900, "#text");
        await TabAsync(page, "todos");
        await page.WaitForAsync($"document.querySelector({Js(first + " .todo-cmd .btn")})", "목록");
        await ClickAsync(page, $"{first} .todo-cmd .btn", "▶ 실행");
        await page.WaitForAsync($"document.querySelector({Js(first + " .todo-cmd")}).textContent.endsWith('도는 중중지') && document.querySelector({Js(next + " .todo-cmd .btn")}).disabled", "도는 중", ChatPage.TurnWait);
        await ShotAsync(page, "todos-running");
        await AssertFits(page, "#panel-todos");
        await ClickAsync(page, $"{first} .todo-cmd .btn", "중지");
        await page.WaitForAsync($"document.querySelector({Js(first + " .todo-ran")})?.textContent.startsWith('중지했어요') && !document.querySelector({Js(next + " .todo-cmd .btn")}).disabled", "중지", ChatPage.TurnWait);
        page.AssertNoErrors();
    }

    /// <summary>지금 알리기: 띠가 사라지고, 대화에는 사용자 말풍선이 아니라 앱이 전한 글로 보인다. 말 끝에 함께 실은 줄은 보이지 않는다.</summary>
    [ReactFact]
    public async Task Tell_ShowsAsAppLine_AndCarriedLineIsHidden()
    {
        var room = Room("알리기", new("하나"), new("둘"));
        var items = Todos.Of(room.Id);
        await using var page = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}"), 1440, 900, "#text");
        await TabAsync(page, "todos");
        await page.WaitForAsync($"document.querySelector({Js(Item(items[0]))})", "목록");
        await ClickAsync(page, $"{Item(items[0])} .todo-box");
        await page.WaitForAsync("document.querySelector('.todo-tell')", "띠");
        await ClickAsync(page, ".todo-tell .btn");
        await page.WaitForAsync("!document.querySelector('.todo-tell')", "알림");
        await page.WaitForAsync("document.querySelector('.main').textContent.includes('부탁한 일')", "앱이 전한 글", ChatPage.TurnWait);
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; Todos.Of(room.Id)[0].Known != TodoState.Done; await Task.Delay(100)) Assert.True(DateTime.UtcNow < until, "알린 것으로 적히지 않음");

        await ClickAsync(page, $"{Item(items[1])} .todo-box");
        await page.WaitForAsync("document.querySelector('.todo-tell')", "다시 띠");
        await TypeAsync(page, "#text", "say 1");
        await ClickAsync(page, ".island .btn", "보내기");
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; Todos.Of(room.Id)[1].Known != TodoState.Done; await Task.Delay(100)) Assert.True(DateTime.UtcNow < until, "말에 실리지 않음");
        await page.WaitForAsync("!document.querySelector('.todo-tell')", "실어 보냄");
        Assert.DoesNotContain("[부탁한 일", await TextAsync(page, ".main"));
        page.AssertNoErrors();
    }

    [ReactTheory]
    [InlineData(1440)]
    [InlineData(384)]
    public async Task All_ListsRooms_ChecksAndOpens(int width)
    {
        var hub = app.Services.GetRequiredService<RoomHub>(); // 앞 시험의 답이 끝나며 알린 것을 적은 뒤에 치운다
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; Todos.All().Any(t => hub.IsBusy(t.RoomId)); await Task.Delay(50)) Assert.True(DateTime.UtcNow < until, "앞 시험의 답이 끝나지 않음");
        foreach (var old in Todos.All()) // 앞 시험의 방은 남은 것도 알릴 것도 없게
        {
            Assert.Null(Todos.Set(old.RoomId, old.Id, TodoState.Skipped, DateTimeOffset.Now));
            Assert.Null(Todos.Told(old.RoomId, [new(old.Id, TodoState.Skipped)], DateTimeOffset.Now));
        }
        var one = Room("하나만 남은 방", new TodoAdd("고친 파일 복사하기", "echo all-ran"));
        var many = Room("이름이 아주 길어서 좁은 창에서는 한 줄에 다 들어가지 않는 부탁이 여럿 있는 방", new("트레이 메뉴에서 \"다시 빌드하고 켜기\""), new("설정에서 \"카나리 실행\""));
        await using var page = await browser.OpenAsync(app.NewUrl("/"), width, 900, ".hdr-title");
        if (width < 760) await ClickAsync(page, ".list-btn");
        await ClickAsync(page, ".side-foot a[href='/?todos=1']");
        await page.WaitForAsync("document.querySelectorAll('[data-todo-room]').length === 2", "방 둘");
        Assert.Equal("/?todos=1", await page.EvalAsync<string>("location.pathname + location.search"));
        Assert.Contains("방 2개 · 3개 남음", await TextAsync(page, ".page"));

        await ClickAsync(page, $"{Item(Todos.Of(many.Id)[0])} .todo-box");
        await page.WaitForAsync($"document.querySelector(\"[data-todo-room='{many.Id}'] .todo-tell\")?.textContent.includes('그 방의 다음 말에')", "그 방의 띠");
        await ShotAsync(page, $"todos-all-{width}");
        await AssertFits(page, ".page");
        await ClickAsync(page, $"{Item(Todos.Of(one.Id)[0])} .todo-cmd .btn");
        await page.WaitForAsync($"!document.querySelector(\"[data-todo-room='{one.Id}']\")", "명령이 끝나 저절로 체크하고 결과를 알림", ChatPage.TurnWait);
        await ClickAsync(page, $"{Item(Todos.Of(many.Id)[1])} .todo-box");
        await page.WaitForAsync($"document.querySelectorAll(\"[data-todo-room='{many.Id}'] [data-todo]\").length === 0 && document.querySelector(\"[data-todo-room='{many.Id}'] .todo-tell .btn\")", "마지막 것을 체크해도 알릴 수 있다");
        await AssertFits(page, ".page");
        await ClickAsync(page, ".todo-head a");
        await page.WaitForAsync($"location.pathname === '/Room/{many.Id}' && document.querySelector('#text')", "방 열기");
        page.AssertNoErrors();
    }
}
