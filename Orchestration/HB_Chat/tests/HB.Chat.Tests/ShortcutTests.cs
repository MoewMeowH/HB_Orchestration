using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>바꾼 단축키의 저장 (shortcuts.json).</summary>
public sealed class ShortcutStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-keys-").FullName;
    private string File1 => Path.Combine(_dir, "shortcuts.json");
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Set_KeepsOnlyChanged_AndSurvivesRestart()
    {
        var store = new ShortcutStore(File1);
        Assert.Empty(store.Read());
        Assert.Null(store.Set("rooms", "Ctrl+Shift+KeyB"));
        Assert.Null(store.Set("find", "")); // 끄기
        Assert.Null(store.Set("palette", "F2"));
        Assert.Null(store.Set("palette", null)); // 기본값으로
        var again = new ShortcutStore(File1);
        Assert.Null(again.LoadError);
        Assert.Equal([("find", ""), ("rooms", "Ctrl+Shift+KeyB")], again.Read().OrderBy(k => k.Key).Select(k => (k.Key, k.Value)));
    }

    [Theory]
    [InlineData("Ctrl+KeyK", true)]
    [InlineData("Ctrl+Alt+Shift+Numpad1", true)]
    [InlineData("Alt+Slash", true)]
    [InlineData("F12", true)]
    [InlineData("Shift+F2", true)]
    [InlineData("KeyK", false)] // 글자를 못 치게 된다
    [InlineData("Shift+KeyK", false)]
    [InlineData("F13", false)]
    [InlineData("Ctrl", false)]
    [InlineData("Ctrl+", false)]
    [InlineData("Shift+Ctrl+KeyK", false)] // 차례가 다르면 화면이 누른 것과 맞지 않는다
    [InlineData("Ctrl+KeyK\n", false)]
    [InlineData("Ctrl+<b>", false)]
    public void Set_ChecksShape(string keys, bool ok)
    {
        Assert.Equal(ok, new ShortcutStore(File1).Set("rooms", keys) is null);
        Assert.Equal(ok, File.Exists(File1));
    }

    [Fact]
    public void Read_SkipsBadKeys_KeepsUnknownNames()
    {
        File.WriteAllText(File1, """{"version":1,"keys":{"rooms":"그냥 B","find":null,"side":"Ctrl+KeyI"}}""");
        var store = new ShortcutStore(File1);
        Assert.Equal(["side"], store.Read().Keys);
        Assert.Null(store.Set("palette", "F2"));
        var keys = JsonNode.Parse(File.ReadAllText(File1))!["keys"]!.AsObject();
        Assert.Equal(["find", "palette", "rooms", "side"], keys.Select(k => k.Key).Order());
        Assert.Equal("그냥 B", (string?)keys["rooms"]);
    }

    [Theory]
    [InlineData("{ 깨짐")]
    [InlineData("""{"version":2,"keys":{"rooms":"F2"}}""")] // 더 새 앱이 쓴 것
    public void UnreadableFile_UsesDefaults_AndIsNotOverwritten(string text)
    {
        File.WriteAllText(File1, text);
        var store = new ShortcutStore(File1);
        Assert.Empty(store.Read());
        Assert.NotNull(store.LoadError);
        Assert.Contains("shortcuts.json", store.Set("rooms", "F2"));
        Assert.Equal(text, File.ReadAllText(File1));
    }
}

/// <summary>설정 "단축키" 탭과 바꾼 키로 듣기를 실제 브라우저로. 바꾼 키는 앱 전체에 남으므로 시험마다 앱을 따로 쓴다.</summary>
public sealed class ReactShortcutTests(ChatBrowser browser) : IClassFixture<ChatBrowser>, IDisposable
{
    private readonly ChatApp app = new();
    public void Dispose() => app.Dispose();

    private const string Keys = "[...document.querySelectorAll('[data-shortcut={0}] kbd')].map(k => k.textContent).join()";
    private static string Shown(string id) => Keys.Replace("{0}", id);
    private static string Note(string id) => $"(document.querySelector('[data-shortcut={id}] .note')?.textContent ?? '')";
    private Task<ChatPage> SettingsAsync(int width = 1440, int height = 900) => browser.OpenAsync(app.NewUrl("/Settings#tab-keys"), width, height, "[data-shortcut=rooms]");

    /// <summary>keys는 저장하는 모양 ("Ctrl+Shift+KeyB").</summary>
    private static Task PressAsync(ChatPage page, string keys, string more = "")
    {
        var parts = keys.Split('+');
        string Has(string mod) => parts[..^1].Contains(mod) ? "true" : "false";
        return page.EvalAsync($"(document.activeElement ?? document.body).dispatchEvent(new KeyboardEvent('keydown', {{ key: 'x', code: '{parts[^1]}', ctrlKey: {Has("Ctrl")}, altKey: {Has("Alt")}, shiftKey: {Has("Shift")}, bubbles: true, cancelable: true{more} }}))");
    }

    private static async Task ChangeAsync(ChatPage page, string id)
    {
        await ClickAsync(page, $"[data-shortcut={id}] [data-change]");
        await page.WaitForAsync("document.activeElement.matches('.key-field')", "키를 받는 칸");
    }

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is not { } shots) return;
        foreach (var theme in new[] { "dark", "light" })
        {
            await page.EvalAsync($"document.documentElement.dataset.theme = '{theme}'");
            await page.ScreenshotAsync(Path.Combine(shots, $"{name}-{theme}.png"));
        }
        await page.EvalAsync("document.documentElement.dataset.theme = 'dark'");
    }

    [ReactFact]
    public async Task Change_IsHeardEverywhereAtOnce()
    {
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", "단축키 방");
        await using var other = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, "#text");
        await using var page = await SettingsAsync();
        Assert.Equal("Ctrl+B", await page.EvalAsync<string>(Shown("rooms")));

        // 받는 동안 다른 단축키는 움직이지 않는다. 쓰고 있는 키면 까닭을 보이고 계속 받는다
        await ChangeAsync(page, "rooms");
        await PressAsync(page, "Ctrl+KeyK");
        await page.WaitForAsync(Note("rooms") + ".includes(\"'방 · 명령 찾기'에 쓰고 있어요\")", "겹침");
        Assert.True(await page.EvalAsync<bool>("!document.querySelector('.palette') && document.activeElement.matches('.key-field')"));
        await ShotAsync(page, "keys-taking");
        await PressAsync(page, "Ctrl+Shift+KeyB");
        await page.WaitForAsync(Shown("rooms") + " === 'Ctrl+Shift+B' && document.activeElement.matches('[data-shortcut=rooms] [data-change]')", "저장하고 초점은 그 줄로");
        await ShotAsync(page, "keys");

        // 옛 키는 안 듣고 새 키는 듣는다 — 열려 있던 다른 창도
        foreach (var p in new[] { page, other })
        {
            await p.WaitForAsync("document.querySelector('.hide-btn').title === '방 목록 접기 (Ctrl+Shift+B)'", "안내 글");
            await PressAsync(p, "Ctrl+KeyB");
            Assert.False(await p.EvalAsync<bool>("!!document.querySelector('.rooms-hidden')"));
        }
        await PressAsync(other, "Ctrl+Shift+KeyB");
        await other.WaitForAsync("document.querySelector('.rooms-hidden')", "새 키로 접힘");
        await PressAsync(other, "Ctrl+Shift+KeyB");

        // 끄면 안내 글에서도 빠진다. 기본값이면 파일에 남기지 않는다
        await ClickAsync(page, "[data-shortcut=rooms] button:last-child");
        await page.WaitForAsync("document.querySelector('[data-shortcut=rooms]').textContent.includes('꺼짐') && document.querySelector('.hide-btn').title === '방 목록 접기'", "꺼짐");
        await PressAsync(page, "Ctrl+Shift+KeyB");
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.rooms-hidden')"));
        await ChangeAsync(page, "rooms");
        await PressAsync(page, "Ctrl+KeyB");
        await page.WaitForAsync(Shown("rooms") + " === 'Ctrl+B'", "기본 키를 눌러 되돌림");
        Assert.DoesNotContain("rooms", File.ReadAllText(Path.Combine(app.Dir, "data", "shortcuts.json")));
        page.AssertNoErrors();
        other.AssertNoErrors();
    }

    [ReactFact]
    public async Task Change_RefusesUnusableKeys_AndLetsGo()
    {
        await using var page = await SettingsAsync(420, 800);
        await ChangeAsync(page, "find");
        foreach (var (keys, why) in new[]
        {
            ("KeyA", "Ctrl이나 Alt와 함께"), ("Shift+KeyA", "Ctrl이나 Alt와 함께"), ("Ctrl+KeyC", "글을 고칠 때"), ("Ctrl+KeyT", "브라우저가 먼저"), ("Ctrl+Shift+KeyN", "브라우저가 먼저"),
            ("Alt+F4", "Windows가 먼저"), ("Ctrl+Enter", "쓸 수 없어요"), ("Ctrl+ArrowUp", "쓸 수 없어요"), ("Lang1", "한 · 영"), ("Ctrl+Tab", "쓸 수 없어요"),
        })
        {
            await PressAsync(page, keys);
            await page.WaitForAsync(Note("find") + $".includes('{why}')", keys);
        }
        await PressAsync(page, "Ctrl+KeyE", ", metaKey: true");
        await page.WaitForAsync(Note("find") + ".includes('Windows 키')", "Win 조합");
        await ShotAsync(page, "keys-narrow");
        await PressAsync(page, "Ctrl+KeyE", ", isComposing: true"); // 조합 중의 것은 버리고, 끝난 뒤 다시 오는 것을 받는다
        Assert.True(await page.EvalAsync<bool>("document.activeElement.matches('.key-field')"));

        await page.PressEscapeAsync();
        await page.WaitForAsync("document.activeElement.matches('[data-shortcut=find] [data-change]') && " + Shown("find") + " === 'Ctrl+F'", "Esc로 그만둠");
        await ChangeAsync(page, "find");
        await page.PressTabAsync();
        await page.WaitForAsync("!document.querySelector('.key-field')", "Tab으로 빠져나감");

        // 브라우저가 하던 일을 대신하는 키는 알리고 저장한다. 숫자판은 위쪽 숫자와 다른 키다
        await ChangeAsync(page, "find");
        await PressAsync(page, "Ctrl+KeyP");
        await page.WaitForAsync(Shown("find") + " === 'Ctrl+P' && " + Note("find") + ".includes(\"'인쇄' 대신\")", "인쇄 대신");
        await ChangeAsync(page, "find");
        await PressAsync(page, "Ctrl+Numpad1");
        await page.WaitForAsync(Shown("find") + " === 'Ctrl+숫자판 1'", "숫자판");

        // 기본 키를 다른 데서 쓰면 되돌리지 않고 알린다
        await ChangeAsync(page, "rooms");
        await PressAsync(page, "Ctrl+KeyF");
        await page.WaitForAsync(Shown("rooms") + " === 'Ctrl+F'", "find의 기본 키를 rooms에");
        await ClickAsync(page, "[data-shortcut=find] button:nth-of-type(2)");
        await page.WaitForAsync(Note("find") + ".includes('그쪽을 먼저 바꾸세요')", "기본 키가 쓰이는 중");
        Assert.True(await page.EvalAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        page.AssertNoErrors();
    }

    /// <summary>한글 조합 중에 누르면 같은 키가 두 번 온다 — 한 번만 움직인다.</summary>
    [ReactFact]
    public async Task Composing_MovesOnce()
    {
        await using var page = await SettingsAsync();
        await PressAsync(page, "Ctrl+KeyK", ", isComposing: true");
        await PressAsync(page, "Ctrl+KeyK");
        await page.WaitForAsync("document.querySelector('.palette[open]')", "명령 창이 열린 채");
        page.AssertNoErrors();
    }

    /// <summary>받는 동안 전역 단축키를 비켜 달라고 하고, 데스크톱이 알린 실패를 그 줄에 보인다. 전역 단축키와도 겹치지 않게 한다.</summary>
    [ReactFact]
    public async Task Hotkey_ShowsDesktopState_AndAsksToStepAside()
    {
        var status = app.Services.GetRequiredService<HotkeyStatus>();
        await using var page = await SettingsAsync();
        Assert.True(await page.EvalAsync<bool>("document.body.textContent.includes('데스크톱 앱에서 받은 상태가 없어요')"));
        Assert.Equal(HttpStatusCode.NoContent, await TellAsync(new HotkeyState("mini", "Ctrl+Alt+Space", "Ctrl+Alt+Space", null)));
        await page.WaitForAsync("!document.body.textContent.includes('데스크톱 앱에서 받은 상태가 없어요')", "상태를 받음");

        await ChangeAsync(page, "rooms");
        for (var i = 0; i < 50 && status.PausedMs == 0; i++) await Task.Delay(100);
        Assert.InRange(status.PausedMs, 1, 20_000);
        await PressAsync(page, "Ctrl+Alt+Space");
        await page.WaitForAsync(Note("rooms") + ".includes(\"'미니 창 열기 · 닫기'에 쓰고 있어요\")", "전역과 겹침");
        await page.PressEscapeAsync();
        for (var i = 0; i < 50 && status.PausedMs > 0; i++) await Task.Delay(100);
        Assert.Equal(0, status.PausedMs);

        await ChangeAsync(page, "mini");
        await PressAsync(page, "F9");
        await page.WaitForAsync(Note("mini") + ".includes('Ctrl이나 Alt와 함께')", "혼자 쓰는 F키는 전역으로 안 됨");
        await PressAsync(page, "Ctrl+KeyK");
        await page.WaitForAsync(Note("mini") + ".includes(\"'방 · 명령 찾기'\")", "화면 단축키와 겹침");
        await PressAsync(page, "Ctrl+Alt+KeyM");
        await page.WaitForAsync(Shown("mini") + " === 'Ctrl+Alt+M'", "저장");
        await TellAsync(new HotkeyState("mini", "Ctrl+Alt+KeyM", "Ctrl+Alt+Space", "다른 프로그램이 쓰고 있어서 등록하지 못했어요."));
        await page.WaitForAsync(Note("mini") + " === '다른 프로그램이 쓰고 있어서 등록하지 못했어요. 지금은 앞의 키 Ctrl+Alt+Space로 들어요.'", "실패 까닭");
        await ShotAsync(page, "keys-hotkey");
        page.AssertNoErrors();
    }

    private async Task<HttpStatusCode> TellAsync(params HotkeyState[] states) => await SendStatesAsync(app.BaseAddress.GetLeftPart(UriPartial.Authority), states);
    private async Task<HttpStatusCode> SendStatesAsync(string? origin, HotkeyState[] states)
    {
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/hotkeys") { Content = JsonContent.Create(states) };
        if (origin is not null) req.Headers.Add("Origin", origin);
        return (await http.SendAsync(req)).StatusCode;
    }

    [Fact]
    public async Task HotkeyStates_OnlySameOrigin_AndSaneSizes()
    {
        HotkeyState ok = new("mini", "Ctrl+Alt+Space", "", null);
        foreach (var origin in new[] { null, "https://evil.example" }) Assert.Equal(HttpStatusCode.Forbidden, await SendStatesAsync(origin, [ok]));
        foreach (var bad in new HotkeyState[][] { [ok with { Name = "" }], [ok with { Keys = new('a', 201) }], [ok with { Error = new('a', 201) }], [.. Enumerable.Repeat(ok, 21)] })
            Assert.Equal(HttpStatusCode.BadRequest, await TellAsync(bad));
        Assert.Null(app.Services.GetRequiredService<HotkeyStatus>().States);
        var status = new HotkeyStatus();
        Assert.Equal((false, true), status.Take([ok]));
        Assert.Equal((false, false), status.Take([ok with { }])); // 같은 내용이면 신호를 내지 않는다
    }

    [Fact]
    public async Task Handlers_AnswerWithReasons()
    {
        using var http = new AppClient(app);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=ShortcutSave", ("name", "rooms"), ("keys", "F2"))).Code);
        foreach (var (name, keys) in new[] { ("rooms", ""), ("rooms", "KeyB"), ("<b>", "F2") })
        {
            var (code, text) = await http.PostAsync("/Settings?handler=ShortcutSave", ("name", name), ("keys", keys));
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.NotEmpty(text);
        }
        Assert.Equal("F2", (string?)(await http.GetAsync<JsonNode>("/api/appearance"))["shortcuts"]!["keys"]!["rooms"]);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=ShortcutOff", ("name", "rooms"))).Code);
        Assert.Equal("", (string?)(await http.GetAsync<JsonNode>("/api/appearance"))["shortcuts"]!["keys"]!["rooms"]);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=ShortcutReset", ("name", "rooms"))).Code);
        Assert.Null((await http.GetAsync<JsonNode>("/api/appearance"))["shortcuts"]!["keys"]!["rooms"]);
    }
}
