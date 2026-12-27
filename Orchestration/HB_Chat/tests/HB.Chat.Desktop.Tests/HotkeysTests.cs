using System.Windows.Forms;
using HB.Chat.Desktop;

namespace HB.Chat.Desktop.Tests;

/// <summary>전역 단축키 잡기 · 바꾸기. Windows 대신 같은 규칙의 표를 쓴다 — 이미 잡힌 키는 1409.</summary>
public sealed class HotkeysTests
{
    private readonly Dictionary<int, Hotkey> _held = [];
    private readonly HashSet<Hotkey> _others = []; // 다른 프로그램이 쓰는 키
    private readonly List<string> _ran = [];

    private Hotkeys Make(string? mini = "Ctrl+Alt+Space", string? quick = null)
    {
        List<HotkeyUse> uses = [new("mini", "미니 창", mini, () => _ran.Add("mini"))];
        if (quick is not null) uses.Add(new("quick", "빠른 질문", quick, () => _ran.Add("quick")));
        return new(uses, (id, key) =>
        {
            if (_others.Contains(key) || _held.ContainsValue(key)) return 1409;
            _held.Add(id, key); // 쓰는 번호를 또 쓰면 예외
            return 0;
        }, id => Assert.True(_held.Remove(id)));
    }

    private static Dictionary<string, string> Saved(string? mini = null) => mini is null ? [] : new() { ["mini"] = mini };
    private static Hotkey Key(string text) => Hotkey.Parse(text)!.Value;

    [Fact]
    public void Apply_SavedFirst_ThenFile()
    {
        var keys = Make("Ctrl+Shift+H");
        Assert.Equal([new HotkeyState("mini", "Ctrl+Shift+KeyH", "Ctrl+Shift+KeyH", null, "Ctrl+Shift+KeyH")], keys.Apply(Saved()));
        Assert.Equal("Ctrl+Alt+KeyM", keys.Apply(Saved("Ctrl+Alt+KeyM"))[0].Held);
        Assert.Equal([Key("Ctrl+Alt+M")], _held.Values); // 옛 키는 놓았다
        Assert.True(keys.Run(_held.Keys.Single()));
        Assert.False(keys.Run(1));
        Assert.Equal(["mini"], _ran);
        Assert.Equal(new("mini", "", "", null, "Ctrl+Shift+KeyH"), keys.Apply(Saved(""))[0]); // 끄기
        Assert.Empty(_held);
        Assert.Equal("Ctrl+Shift+KeyH", keys.Apply(Saved())[0].Held); // 기본값으로
    }

    [Fact]
    public void Apply_KeepsOldKey_WhenNewOneIsTaken_AndRetries()
    {
        var keys = Make();
        keys.Apply(Saved());
        _others.Add(Key("Ctrl+Alt+M"));
        var state = keys.Apply(Saved("Ctrl+Alt+KeyM"))[0];
        Assert.Equal(("Ctrl+Alt+KeyM", "Ctrl+Alt+Space"), (state.Keys, state.Held));
        Assert.Contains("다른 프로그램", state.Error);
        Assert.Equal([Key("Ctrl+Alt+Space")], _held.Values);
        keys.Release(); // 키를 받는 동안 비켜 준 뒤에도 옛 키로 돌아온다
        Assert.Empty(_held);
        Assert.Equal("Ctrl+Alt+Space", keys.Apply(Saved("Ctrl+Alt+KeyM"))[0].Held);
        _others.Clear(); // 쓰던 프로그램이 꺼졌다
        Assert.Equal(new("mini", "Ctrl+Alt+KeyM", "Ctrl+Alt+KeyM", null, "Ctrl+Alt+Space"), keys.Apply(Saved("Ctrl+Alt+KeyM"))[0]);
        Assert.Equal([Key("Ctrl+Alt+M")], _held.Values);
    }

    [Fact]
    public void Apply_ReportsWhenNothingIsHeld()
    {
        _others.Add(Key("Ctrl+Alt+Space"));
        var keys = Make(quick: "그냥 Q");
        var states = keys.Apply(Saved());
        Assert.Equal(["", ""], states.Select(s => s.Held));
        Assert.All(states, s => Assert.NotNull(s.Error));
        Assert.Empty(Make(mini: " ").Apply(Saved())[0].Keys); // desktop.json에서 비운 것은 없음
    }

    private static Dictionary<string, string> Both(string mini, string quick) => new() { ["mini"] = mini, ["quick"] = quick };
    private static IEnumerable<string> Held(IEnumerable<HotkeyState> states) => states.Select(s => s.Held);

    [Fact]
    public void Apply_SwapsTwoKeys()
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        var states = keys.Apply(Both("Ctrl+Alt+KeyQ", "Ctrl+Alt+Space"));
        Assert.Equal(["Ctrl+Alt+KeyQ", "Ctrl+Alt+Space"], Held(states));
        Assert.All(states, s => Assert.Null(s.Error));
        Assert.Equal(2, _held.Count);
        keys.Run(_held.Single(h => h.Value == Key("Ctrl+Alt+Q")).Key);
        Assert.Equal(["mini"], _ran);
    }

    [Theory]
    [InlineData("Ctrl+Alt+KeyQ", "Ctrl+Alt+KeyM")] // 앞줄이 뒷줄의 키를
    [InlineData("Ctrl+Alt+KeyM", "Ctrl+Alt+Space")] // 뒷줄이 앞줄의 키를
    public void Apply_TakesKeyTheOtherRowLeaves(string mini, string quick)
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        Assert.Equal([mini, quick], Held(keys.Apply(Both(mini, quick))));
    }

    [Fact]
    public void Apply_BothKeepOldKeys_WhenTheOtherRowCannotLeave()
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        _others.Add(Key("Ctrl+Alt+M"));
        var states = keys.Apply(Both("Ctrl+Alt+KeyQ", "Ctrl+Alt+KeyM"));
        Assert.Equal(["Ctrl+Alt+Space", "Ctrl+Alt+KeyQ"], Held(states));
        Assert.Contains("앱의 다른 단축키", states[0].Error);
        Assert.Contains("다른 프로그램", states[1].Error);
        _others.Clear();
        Assert.Equal(["Ctrl+Alt+KeyQ", "Ctrl+Alt+KeyM"], Held(keys.Apply(Both("Ctrl+Alt+KeyQ", "Ctrl+Alt+KeyM"))));
    }

    [Fact]
    public void Apply_SameKeyForTwoRows_FirstGetsIt()
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        var states = keys.Apply(Both("Ctrl+Alt+KeyM", "Ctrl+Alt+KeyM"));
        Assert.Equal(["Ctrl+Alt+KeyM", "Ctrl+Alt+KeyQ"], Held(states));
        Assert.Contains("앱의 다른 단축키", states[1].Error);
    }

    [Fact]
    public void Apply_AfterRelease_NewKeyWins_OverTheOldKeyOfAFailedRow()
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        keys.Release();
        _others.Add(Key("Ctrl+Alt+M"));
        var states = keys.Apply(Both("Ctrl+Alt+KeyM", "Ctrl+Alt+Space")); // 앞줄은 못 잡고, 앞줄의 옛 키는 뒷줄이 가져갔다
        Assert.Equal(["", "Ctrl+Alt+Space"], Held(states));
        Assert.Contains("다른 프로그램", states[0].Error);
    }

    [Fact]
    public void Release_ThenApply_HoldsAgain_EachWithOwnId()
    {
        var keys = Make(quick: "Ctrl+Alt+Q");
        keys.Apply(Saved());
        keys.Release();
        keys.Release(); // 두 번 놓아도 된다
        keys.Apply(Saved());
        foreach (var id in _held.Keys.Order().ToList()) Assert.True(keys.Run(id));
        Assert.Equal(["mini", "quick"], _ran);
    }

    [Theory]
    [InlineData("Ctrl+Alt+KeyM", Keys.M)]
    [InlineData("Ctrl+Alt+Digit1", Keys.D1)]
    [InlineData("Ctrl+Alt+Numpad1", Keys.NumPad1)]
    [InlineData("Ctrl+Alt+NumpadAdd", Keys.Add)]
    [InlineData("Ctrl+Alt+Slash", Keys.OemQuestion)]
    [InlineData("Ctrl+Alt+Backslash", Keys.OemPipe)]
    [InlineData("Ctrl+Alt+BracketRight", Keys.OemCloseBrackets)]
    [InlineData("Ctrl+Alt+Backquote", Keys.Oemtilde)]
    [InlineData("Ctrl+Alt+F9", Keys.F9)]
    [InlineData("Ctrl+Alt+Space", Keys.Space)]
    public void ScreenNames_GoBothWays(string text, Keys key)
    {
        Assert.Equal(new Hotkey(Hotkey.Control | Hotkey.Alt, key), Hotkey.Parse(text));
        Assert.Equal(text, new Hotkey(Hotkey.Control | Hotkey.Alt, key).ToString());
    }

    [Theory]
    [InlineData("""{"theme":"light"}""", 0, 0)] // 옛 서버
    [InlineData("""{"shortcuts":{"keys":{"mini":"Ctrl+Alt+KeyM","rooms":""},"pausedMs":1500}}""", 2, 1500)]
    [InlineData("""{"shortcuts":{"keys":{"mini":3},"pausedMs":-1}}""", 0, 0)]
    [InlineData("""{"shortcuts":[]}""", 0, 0)]
    [InlineData("[", 0, 0)]
    public void Wish_ReadsAppearance(string json, int saved, int paused)
    {
        var wish = HotkeyWish.Parse(json);
        Assert.Equal((saved, paused), (wish.Saved.Count, wish.PausedMs));
    }
}
