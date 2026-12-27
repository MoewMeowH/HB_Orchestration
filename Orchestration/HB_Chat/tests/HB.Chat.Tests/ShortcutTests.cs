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

    private const string Keys = "[...document.querySelectorAll('[data-shortcut={0}] .combo')].map(k => k.textContent).join()";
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
        await page.EvalAsync("new Promise(r => requestAnimationFrame(() => r(1)))"); // 앞 줄을 닫으며 다음 프레임에 옮기는 초점이 새로 연 칸을 닫지 않게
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

    /// <summary>데스크톱 앱이 꺼진 뒤에도 서버에는 마지막 상태가 남아 있을 수 있다. 앞의 키로 듣는 중이면 그 키도 쓰고 있는 것이다.</summary>
    [ReactFact]
    public async Task Hotkey_ResetAndClash_FollowRealKeys()
    {
        Assert.Null(app.Services.GetRequiredService<ShortcutStore>().Set("mini", "Ctrl+Alt+KeyM"));
        app.Services.GetRequiredService<HotkeyStatus>().Take([new("mini", "Ctrl+Alt+KeyM", "Ctrl+Alt+KeyQ", "다른 프로그램이 쓰고 있어요.")]);
        await using var page = await SettingsAsync();
        await page.WaitForAsync(Shown("mini") + " === 'Ctrl+Alt+M'", "바꾼 키");
        await ChangeAsync(page, "rooms");
        await PressAsync(page, "Ctrl+Alt+KeyQ");
        await page.WaitForAsync(Note("rooms") + ".includes(\"'미니 창 열기 · 닫기'에 쓰고 있어요\")", "아직 듣고 있는 앞의 키");
        await page.PressEscapeAsync();
        await ClickAsync(page, "[data-shortcut=mini] button:nth-of-type(2)");
        await page.WaitForAsync(Shown("mini") + " === 'Ctrl+Alt+Space'", "기본값이 바로 보임");
        await TellAsync(new HotkeyState("mini", "Ctrl+Alt+KeyH", "Ctrl+Alt+KeyH", null, "Ctrl+Alt+KeyH")); // desktop.json에 적은 키
        await page.WaitForAsync(Shown("mini") + " === 'Ctrl+Alt+H'", "그 컴퓨터의 기본 키");
        page.AssertNoErrors();
    }

    /// <summary>누르고 있는 키는 저장한 뒤에도 뗄 때까지 되풀이해 온다 — 브라우저나 단추로 새지 않게.</summary>
    [ReactFact]
    public async Task Taking_SwallowsHeldKey_AndWaitsWhileTrying()
    {
        const string repeat = "document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: 'F5', code: 'F5', repeat: true, bubbles: true, cancelable: true }))";
        await using var page = await SettingsAsync();
        await ChangeAsync(page, "find");
        await PressAsync(page, "F5");
        await page.WaitForAsync("!document.querySelector('.key-field')", "받음");
        Assert.False(await page.EvalAsync<bool>(repeat)); // false = 막음
        await page.EvalAsync("document.activeElement.dispatchEvent(new KeyboardEvent('keyup', { code: 'F5', bubbles: true }))");
        Assert.True(await page.EvalAsync<bool>(repeat));

        // 못 쓰는 키를 눌러도 기다리는 시간을 다시 센다. 줄을 바로 옮겨도 전역 단축키는 계속 비켜 있다
        var status = app.Services.GetRequiredService<HotkeyStatus>();
        await TellAsync(new HotkeyState("mini", "Ctrl+Alt+Space", "Ctrl+Alt+Space", null));
        await page.WaitForAsync("!document.body.textContent.includes('데스크톱 앱에서 받은 상태가 없어요')", "상태를 받음");
        await page.EvalAsync("window.waits = 0; const real = window.setTimeout; window.setTimeout = (f, ms, ...a) => { if (ms === 20000) window.waits++; return real(f, ms, ...a); };");
        await ChangeAsync(page, "rooms");
        await Task.Delay(1500);
        await PressAsync(page, "KeyA");
        await page.WaitForAsync("window.waits === 2", "다시 셈");
        for (var i = 0; i < 50 && status.PausedMs < 19_000; i++) await Task.Delay(50);
        Assert.InRange(status.PausedMs, 19_000, 20_000);
        await ChangeAsync(page, "palette");
        await Task.Delay(700);
        Assert.InRange(status.PausedMs, 1, 20_000);
        page.AssertNoErrors();
    }

    private static string At(Room room, string more = "") => $"location.pathname + location.search === '/Room/{room.Id}{more}'";
    private const string Flash = "document.querySelector('.flash').textContent";

    /// <summary>오래 기다린 방부터 지금 방 다음으로 돈다. 갈 곳이 없으면 까닭을 잠깐 보인다. 쓰던 글은 방에 남는다.</summary>
    [ReactFact]
    public async Task Waiting_GoesRoundOldestFirst()
    {
        var hub = app.Services.GetRequiredService<RoomHub>();
        Room New(string title) => app.Store.Create("ws", PermissionLevel.Command, "opus", title);
        var (here, first, second) = (New("쓰는 방"), New("먼저 기다린 방"), New("나중에 기다린 방"));
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + here.Id), 1440, 900, "#text");
        await page.WaitForAsync("document.querySelector('.sidebar [data-room]')", "방 목록을 받음");
        await TypeAsync(page, "#text", "쓰던 글");
        await PressAsync(page, "Ctrl+KeyJ");
        await page.WaitForAsync(Flash + " === '기다리는 방이 없어요'", "없음");
        await ShotAsync(page, "waiting-none");
        await page.WaitForAsync(Flash + " === ''", "잠깐만 보임");
        try
        {
            async Task WaitAsync(Room room)
            {
                hub.Send(room.Id, "approve please");
                await page.WaitForAsync($"document.querySelector('.wait-badge.other')?.title.includes('{room.Title}')", "화면도 앎", ChatPage.TurnWait);
            }
            await WaitAsync(first);
            app.Store.Update(first.Id, r => r with { LastRunAt = DateTimeOffset.Now.AddMinutes(5) }); // 기다리는 동안 서브에이전트 말이 늘어 마지막 활동이 더 새것이어도
            await WaitAsync(second);

            await PressAsync(page, "Ctrl+KeyJ");
            await page.WaitForAsync(At(first) + " && document.activeElement.matches('#text')", "오래된 것부터, 초점은 입력칸");
            await PressAsync(page, "Ctrl+KeyJ");
            await page.WaitForAsync(At(second), "다음");
            await PressAsync(page, "Ctrl+KeyJ");
            await page.WaitForAsync(At(first), "처음으로 돌아옴");

            hub.Stop(second.Id);
            await page.WaitForAsync("!document.querySelector('.wait-badge.other')", "하나만 남음", ChatPage.TurnWait);
            await PressAsync(page, "Ctrl+KeyJ");
            await page.WaitForAsync(Flash + " === '이 방만 기다리고 있어요'", "지금 방뿐");
            Assert.True(await page.EvalAsync<bool>(At(first)));
            await page.EvalAsync("history.go(-3)");
            await page.WaitForAsync(At(here) + " && document.querySelector('#text')?.value === '쓰던 글'", "쓰던 글이 남음");
            await PressAsync(page, "Ctrl+KeyK");
            await page.WaitForAsync("document.querySelector('.palette [data-key=waiting] kbd')?.textContent === 'Ctrl+J'", "명령 창에도");
            await ClickAsync(page, ".palette [data-key=waiting]");
            await page.WaitForAsync(At(first), "명령으로 감");
            page.AssertNoErrors();

            await using var mini = await browser.OpenAsync(app.NewUrl($"/Room/{here.Id}?view=mini"), 364, 491, ".wait-badge.other"); // 뒤에 연다 — 가려진 탭은 초점을 옮기지 못한다
            await PressAsync(mini, "Ctrl+KeyJ");
            await mini.WaitForAsync(At(first, "?view=mini") + " && document.activeElement.matches('#text')", "미니 창 그대로");
            await PressAsync(mini, "Ctrl+KeyJ");
            await mini.WaitForAsync(Flash + " === '이 방만 기다리고 있어요'", "미니 창에서도 알림");
            await ShotAsync(mini, "waiting-only-mini");
            mini.AssertNoErrors();
        }
        finally { hub.Stop(first.Id); hub.Stop(second.Id); }
    }

    /// <summary>한눈에 보기: 바꾼 키 · 끈 키 · 전역 단축키가 지금 듣는 대로 보인다. 키를 꺼도 설정에서 열 수 있다.</summary>
    [ReactFact]
    public async Task Overview_ShowsWhatIsHeard()
    {
        const string rows = "[...document.querySelectorAll('.key-sheet li')].map(l => l.querySelector('.grow').textContent + '=' + [...l.querySelectorAll('kbd, .muted')].map(k => k.textContent).join('/'))";
        var keys = app.Services.GetRequiredService<ShortcutStore>();
        Assert.Null(keys.Set("rooms", "Ctrl+Alt+KeyB"));
        Assert.Null(keys.Set("find", ""));
        Assert.Null(keys.Set("mini", "Ctrl+Alt+KeyM"));
        app.Services.GetRequiredService<HotkeyStatus>().Take([new("mini", "Ctrl+Alt+KeyM", "", "다른 프로그램이 쓰고 있어요.")]);
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", "보는 방");
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, "#text");
        await page.WaitForAsync("document.querySelector('.hide-btn').title.includes('Ctrl+Alt+B')", "바꾼 키를 받음");
        await PressAsync(page, "Ctrl+Slash");
        await page.WaitForAsync("document.querySelector('.key-sheet[open]')", "열림");
        Assert.Equal("방 · 명령 찾기=Ctrl+K|방 목록 접기 · 펴기=Ctrl+Alt+B|이 방에서 찾기=꺼짐|나를 기다리는 방으로 가기=Ctrl+J|단축키 한눈에 보기=Ctrl+/|미니 창 열기 · 닫기=등록 못 함|빠른 질문=데스크톱 앱에서|캡처해서 묻기=데스크톱 앱에서|" +
            "보내기=Enter|줄 바꾸기=Shift+Enter|닫기 · 그만두기=Esc|목록에서 고르기=↑/↓|터미널 복사 · 붙여넣기=Ctrl+C/Ctrl+V", await page.EvalAsync<string>(rows + ".join('|')"));
        await ShotAsync(page, "sheet");
        await PressAsync(page, "Ctrl+KeyK"); // 다른 창이 떠 있으면 듣지 않는다
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.palette')"));
        await PressAsync(page, "Ctrl+Slash");
        await page.WaitForAsync("!document.querySelector('.key-sheet')", "다시 누르면 닫힘");
        await PressAsync(page, "Ctrl+Slash");
        await page.WaitForAsync("document.querySelector('.key-sheet[open]')", "열림");
        await ClickAsync(page, ".key-sheet > div:last-child .btn");
        await page.WaitForAsync("location.pathname + location.hash === '/Settings#tab-keys' && document.querySelector('[data-shortcut=overview]') && !document.querySelector('.key-sheet')", "설정으로");

        await ClickAsync(page, "[data-shortcut=overview] button:last-child");
        await page.WaitForAsync("document.querySelector('[data-shortcut=overview]').textContent.includes('꺼짐')", "끔");
        await PressAsync(page, "Ctrl+Slash");
        Assert.False(await page.EvalAsync<bool>("!!document.querySelector('.key-sheet')"));
        foreach (var (id, opened) in new[] { ("overview", ".key-sheet[open]"), ("palette", ".palette[open]") })
        {
            await ClickAsync(page, $"[data-run={id}]");
            await page.WaitForAsync($"document.querySelector('{opened}')", id);
            await page.PressEscapeAsync();
            await page.WaitForAsync($"!document.querySelector('{opened}')", id + " 닫힘");
        }
        await ClickAsync(page, "[data-run=waiting]");
        await page.WaitForAsync(Flash + " === '기다리는 방이 없어요'", "기다리는 방");
        await ShotAsync(page, "keys-all");
        page.AssertNoErrors();

        Assert.Null(keys.Set("overview", null));
        app.Services.GetRequiredService<HotkeyStatus>().Take([]); // 데스크톱 앱이 끝남
        await using (var narrow = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 700, 800, "#text"))
        {
            await PressAsync(narrow, "Ctrl+Slash");
            await narrow.WaitForAsync("document.querySelector('.key-sheet[open]')", "좁은 창");
            var shown = await narrow.EvalAsync<string>(rows + ".join('|')");
            Assert.DoesNotContain("방 목록", shown); // 좁으면 듣지 않는다
            Assert.Contains("미니 창 열기 · 닫기=데스크톱 앱에서", shown);
        }
        await using var mini = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}?view=mini"), 284, 251, "#text");
        await PressAsync(mini, "Ctrl+Slash");
        await mini.WaitForAsync("document.querySelector('.key-sheet[open]')", "미니 창");
        Assert.False(await mini.EvalAsync<bool>("document.querySelector('.key-sheet').textContent.includes('설정에서') || document.querySelector('.key-sheet').textContent.includes('방 목록')"));
        Assert.True(await mini.EvalAsync<bool>("(r => r.left >= 0 && r.right <= innerWidth && r.bottom <= innerHeight)(document.querySelector('.key-sheet').getBoundingClientRect()) && document.querySelector('.key-cols').scrollWidth <= document.querySelector('.key-cols').clientWidth"));
        await ShotAsync(mini, "sheet-mini");
        mini.AssertNoErrors();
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
        Assert.Equal((false, true), status.Take([])); // 데스크톱 앱이 끝남
        Assert.Null(status.States);
        Assert.Equal((false, false), status.Take([]));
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
