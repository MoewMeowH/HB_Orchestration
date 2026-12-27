using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>Unity 컴파일 확인 줄 · 설정 스위치 (실제 브라우저, Unity CLI는 가짜 답).</summary>
public sealed class ReactUnityTests : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string Line = ".system.unity-line", Text = "document.querySelector('" + Line + "')?.innerText ?? ''";
    private readonly ChatApp app;
    private readonly ChatBrowser browser;
    private volatile string _editor = UnityCheckTests.Stopped, _compiled = UnityCheckTests.Broken(25);
    private readonly ManualResetEventSlim _compile = new(true);

    public ReactUnityTests(ChatApp app, ChatBrowser browser)
    {
        (this.app, this.browser) = (app, browser);
        Directory.CreateDirectory(Path.Combine(app.Dir, "ws", "game"));
        var o = app.Services.GetRequiredService<IOptions<ChatOptions>>().Value;
        o.UnityProjects["game"] = Path.Combine(app.Dir, "ws", "game");
        File.WriteAllText(o.UnityCliPath = Path.Combine(app.Dir, "unity.exe"), "");
        app.UnityCli = call =>
        {
            if (call.Arguments[0] == "status") return UnityCheckTests.Ready;
            if (call.Arguments[0] != "recompile") return _editor;
            _compile.Wait(TimeSpan.FromSeconds(30));
            return _compiled;
        };
    }

    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();
    private static Task PressAsync(ChatPage page, string label) =>
        page.EvalAsync<bool>($"[...document.querySelectorAll('{Line} button')].find(b => b.textContent === '{label}').click(), true");
    private static Task<string> ButtonsAsync(ChatPage page) => page.EvalAsync<string>($"[...document.querySelectorAll('{Line} button')].map(b => b.textContent).join('|')");
    private static Task ShowsAsync(ChatPage page, string text) => page.WaitForAsync($"({Text}).includes('{text}')", text, ChatPage.TurnWait);
    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "light", "dark" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
    }

    private Room NewRoom(string title)
    {
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", title);
        return app.Store.Update(room.Id, r => r with { UnityProject = "game" })!;
    }

    [ReactFact]
    public async Task Line_FromCheckingToFixed()
    {
        var room = NewRoom("Unity 방");
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, ".feed .empty");
        _compile.Reset();
        Assert.Null(Hub.Send(room.Id, @"edit game\A.cs=1"));
        await ShowsAsync(page, "확인하고 있어요"); // 화면을 새로 열지 않아도 나온다
        Assert.Equal("", await ButtonsAsync(page));
        _compile.Set();
        await ShowsAsync(page, "Unity 컴파일 오류 25개");
        Assert.Equal("고쳐 달라고 하기|다시 확인|닫기", await ButtonsAsync(page));
        Assert.Equal(3, await page.EvalAsync<int>($"document.querySelectorAll('{Line} > ul li').length"));
        await ShotAsync(page, "unity-errors");
        await page.EvalAsync<bool>($"document.querySelector('{Line} summary').click(), true");
        await ShowsAsync(page, "이 밖에 5개가 더 있어요");
        Assert.Equal(20, await page.EvalAsync<int>($"document.querySelectorAll('{Line} li').length"));
        await page.ResizeAsync(390, 800);
        Assert.True(await page.EvalAsync<bool>($"(() => {{ const c = document.querySelector('{Line}'); return c.scrollWidth <= c.clientWidth && document.documentElement.scrollWidth <= innerWidth; }})()"));
        await ShotAsync(page, "unity-errors-narrow");
        await page.ResizeAsync(1440, 900);

        _editor = UnityCheckTests.Playing;
        await PressAsync(page, "다시 확인");
        await ShowsAsync(page, "플레이 중이라");
        Assert.Equal("다시 확인|닫기", await ButtonsAsync(page));
        _editor = UnityCheckTests.Stopped;
        await PressAsync(page, "다시 확인");
        await ShowsAsync(page, "오류 25개");
        await PressAsync(page, "고쳐 달라고 하기");
        await page.WaitForAsync($"!document.querySelector('{Line}')", "줄이 없어짐", ChatPage.TurnWait);
        await page.WaitForAsync("document.body.innerText.includes('Unity 컴파일 오류')", "보낸 말", ChatPage.TurnWait);
        Assert.Equal(0, await page.EvalAsync<int>("[...document.querySelectorAll('.msg.user')].filter(m => m.innerText.includes('Unity 컴파일')).length")); // 내 말풍선이 아니다
        await page.WaitForAsync("!document.querySelector('.stop, [data-busy=true]')", "쉼", ChatPage.TurnWait);

        var until = DateTime.UtcNow + ChatPage.TurnWait;
        while (Hub.IsBusy(room.Id) && DateTime.UtcNow < until) await Task.Delay(50);
        _compiled = UnityCheckTests.Fixed;
        Assert.Null(Hub.Send(room.Id, @"edit game\A.cs=2"));
        await ShowsAsync(page, "오류가 없어요");
        Assert.Equal("", await ButtonsAsync(page));
        await ShotAsync(page, "unity-clean");
    }

    /// <summary>고쳐 달라는 말은 앱이 쓴 글이라 내 말풍선이 아니라 이름 붙은 상자로 보인다.</summary>
    [ReactFact]
    public async Task FixText_IsNotMyBubble()
    {
        var room = app.Room("고친 방", ChatApp.User("해 줘", 0), ChatApp.Conductor("했어요", 1),
            ChatApp.User(RoomRelay.UnityHead + "\n\n열려 있는 Unity 에디터에서 컴파일 오류가 1개 나왔어요.\n\n> Assets\\A.cs:1 CS0029: x", 2), ChatApp.Conductor("고쳤어요", 3));
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, ".history .relay");
        Assert.Equal("Unity 컴파일 오류", await page.EvalAsync<string>("document.querySelector('.history .relay').ariaLabel"));
        await ShotAsync(page, "unity-sent");
    }

    [ReactFact]
    public async Task Setting_IsOn_AndTurnsOff()
    {
        var check = app.Services.GetRequiredService<IOptions<ChatOptions>>().Value.UnityCheck!;
        Assert.True(check.On);
        const string toggle = "[...document.querySelectorAll('label.toggle')].find(l => l.textContent.includes('컴파일 확인'))?.querySelector('input')";
        await using var page = await browser.OpenAsync(app.NewUrl("/Settings"), 1440, 900, "#tab-btn-work");
        await page.EvalAsync<bool>("document.querySelector('#tab-btn-work').click(), true");
        await page.WaitForAsync($"{toggle}?.checked === true", "켜져 있음", ChatPage.TurnWait);
        await page.EvalAsync<bool>($"{toggle}.scrollIntoView({{ block: 'center' }}), true");
        await ShotAsync(page, "unity-setting");
        await page.EvalAsync<bool>($"{toggle}.click(), true");
        await page.WaitForAsync($"{toggle}.checked === false", "꺼짐", ChatPage.TurnWait);
        var until = DateTime.UtcNow + ChatPage.TurnWait;
        while (check.On && DateTime.UtcNow < until) await Task.Delay(50);
        Assert.False(check.On);
        Assert.Null(check.Set(true));
    }
}
