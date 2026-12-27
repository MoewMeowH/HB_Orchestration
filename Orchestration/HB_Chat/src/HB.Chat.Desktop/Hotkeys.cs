using System.Runtime.InteropServices;
using System.Text.Json;

namespace HB.Chat.Desktop;

/// <summary>
/// 다른 앱을 쓰는 중에도 듣는 단축키 하나. 더하려면 MainForm의 표와 화면의 hotkeys 표(shortcuts.ts)에 같은 Name으로 한 줄씩 넣는다.
/// </summary>
/// <param name="Name">저장하는 이름 (shortcuts.json).</param>
/// <param name="Label">경고에 보일 이름.</param>
/// <param name="Fallback">설정 화면에서 바꾸지 않았을 때의 키 ("Ctrl+Alt+Space"). 비우면 없음.</param>
public sealed record HotkeyUse(string Name, string Label, string? Fallback, Action Run);

/// <summary>서버에 알리는 상태 (설정 화면이 보인다). Keys는 들어야 할 키, Held는 지금 듣는 키 (없으면 빈 글), Error는 Keys를 못 듣는 까닭, Base는 설정 화면에서 바꾸지 않았을 때의 키.</summary>
public sealed record HotkeyState(string Name, string Keys, string Held, string? Error, string? Base = null);

/// <summary>`/api/appearance`에서 읽은 것: 설정 화면에서 바꾼 키와, 화면이 새 키를 받는 동안 비켜 줄 시간.</summary>
public sealed record HotkeyWish(IReadOnlyDictionary<string, string> Saved, int PausedMs)
{
    /// <summary>모르는 모양 · 옛 서버면 바꾼 것이 없는 것으로.</summary>
    public static HotkeyWish Parse(string json)
    {
        var saved = new Dictionary<string, string>();
        var paused = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("shortcuts", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                if (s.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Object)
                    foreach (var k in keys.EnumerateObject())
                        if (k.Value.ValueKind == JsonValueKind.String) saved[k.Name] = k.Value.GetString()!;
                if (s.TryGetProperty("pausedMs", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var ms)) paused = Math.Clamp(ms, 0, 60_000);
            }
        }
        catch (JsonException) { /* 바꾼 것이 없는 것으로 */ }
        return new(saved, paused);
    }
}

/// <summary>
/// 전역 단축키를 잡고 바꾼다. 새 키를 먼저 잡고, 잡혔을 때만 옛 키를 푼다 — 다른 프로그램이 쓰는 키로 바꾸다 둘 다 잃지 않게.
/// 못 잡은 키는 <see cref="Apply"/>마다 다시 해 본다 (쓰던 프로그램이 꺼지면 저절로 돌아온다).
/// </summary>
/// <param name="register">(id, 키) → 0이면 성공, 아니면 Win32 오류 번호.</param>
public sealed class Hotkeys(IReadOnlyList<HotkeyUse> uses, Func<int, Hotkey, int> register, Action<int> unregister)
{
    private const int FirstId = 0x4842, AlreadyRegistered = 1409;

    private sealed class Slot
    {
        /// <summary>듣고 있거나, 비켜 준 동안 돌아올 키.</summary>
        public Hotkey? Key;
        public bool Registered;
        /// <summary>새 키를 잡는 동안 옛 키도 잡고 있으므로 번호 둘을 번갈아 쓴다.</summary>
        public int Turn;
    }

    private readonly Slot[] _slots = [.. uses.Select(_ => new Slot())];

    private static int Id(int slot, int turn) => FirstId + slot * 2 + turn;

    /// <summary>들어야 할 키로 맞추고 상태를 돌려준다. 앱의 다른 줄이 쥔 키는 그 줄이 떠난 뒤에 잡고, 서로의 키를 원하면(맞바꾸기) 하나를 먼저 놓는다.</summary>
    public IReadOnlyList<HotkeyState> Apply(IReadOnlyDictionary<string, string> saved)
    {
        var keys = new string[uses.Count];
        var errors = new string?[uses.Count];
        var left = new List<(int Slot, Hotkey Want)>();
        for (var i = 0; i < uses.Count; i++)
        {
            keys[i] = (saved.TryGetValue(uses[i].Name, out var mine) ? mine : uses[i].Fallback)?.Trim() ?? "";
            if (keys[i].Length == 0)
            {
                Release(i);
                _slots[i].Key = null;
            }
            else if (Hotkey.Parse(keys[i]) is not { } want) errors[i] = "키 모양이 맞지 않아요.";
            else
            {
                keys[i] = want.ToString();
                if (!_slots[i].Registered || _slots[i].Key != want) left.Add((i, want));
            }
        }
        while (left.Count > 0)
        {
            var at = left.FindIndex(l => Holder(l.Want) < 0);
            if (at < 0) at = left.FindIndex(l => !left.Exists(o => o.Slot == Holder(l.Want))); // 떠나지 않는 줄이 쥐고 있다
            if (at < 0)
            {
                Release(Holder(left[0].Want));
                continue;
            }
            var (i, want) = left[at];
            left.RemoveAt(at);
            errors[i] = Holder(want) >= 0 ? "앱의 다른 단축키가 쓰고 있어요." : Take(i, want);
        }
        for (var i = 0; i < uses.Count; i++) // 못 잡은 줄은 듣던 키로 — 다른 줄이 새 키를 다 잡은 뒤에
            if (errors[i] is not null && _slots[i] is { Registered: false, Key: { } old } slot && register(Id(i, slot.Turn), old) == 0) slot.Registered = true;
        return [.. uses.Select((use, i) => new HotkeyState(use.Name, keys[i], _slots[i] is { Registered: true, Key: { } held } ? held.ToString() : "", errors[i],
            Hotkey.Parse(use.Fallback)?.ToString() ?? use.Fallback?.Trim() ?? ""))];
    }

    /// <summary>이 키를 듣고 있는 줄. 없으면 -1.</summary>
    private int Holder(Hotkey key) => Array.FindIndex(_slots, s => s.Registered && s.Key == key);

    /// <summary>새 키를 잡고 옛 키를 놓는다. 못 잡으면 그 까닭.</summary>
    private string? Take(int i, Hotkey want)
    {
        var slot = _slots[i];
        var turn = 1 - slot.Turn;
        if (register(Id(i, turn), want) is var error and not 0)
            return error == AlreadyRegistered ? "다른 프로그램이 쓰고 있어서 등록하지 못했어요." : $"등록하지 못했어요 (오류 {error}).";
        Release(i);
        (slot.Key, slot.Registered, slot.Turn) = (want, true, turn);
        return null;
    }

    /// <summary>모두 놓는다 (화면이 새 키를 받는 동안 · 창이 없어질 때). 듣던 키는 기억해 <see cref="Apply"/>에서 돌아온다.</summary>
    public void Release()
    {
        for (var i = 0; i < _slots.Length; i++) Release(i);
    }

    private void Release(int i)
    {
        if (_slots[i].Registered) unregister(Id(i, _slots[i].Turn));
        _slots[i].Registered = false;
    }

    /// <summary>WM_HOTKEY의 번호면 그 일을 한다.</summary>
    public bool Run(nint id)
    {
        for (var i = 0; i < _slots.Length; i++)
            if (_slots[i].Registered && id == Id(i, _slots[i].Turn))
            {
                uses[i].Run();
                return true;
            }
        return false;
    }

    public string LabelOf(string name) => uses.First(u => u.Name == name).Label;

    /// <summary>창에 붙인 진짜 등록.</summary>
    public static Hotkeys For(Form window, IReadOnlyList<HotkeyUse> uses) => new(uses,
        (id, key) => RegisterHotKey(window.Handle, id, key.Modifiers | Hotkey.NoRepeat, (uint)key.Key) ? 0 : Marshal.GetLastWin32Error(),
        id => UnregisterHotKey(window.Handle, id));

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
