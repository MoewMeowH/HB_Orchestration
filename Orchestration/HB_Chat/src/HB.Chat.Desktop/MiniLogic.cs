using System.Text.Json;

namespace HB.Chat.Desktop;

/// <summary>미니 창이 보여 줄 방 (물을 것 1): 고정한 방이 있으면 그 방, 아니면 승인 기다림 방 → 없으면 가장 최근 활동 방.</summary>
public static class MiniRoom
{
    /// <param name="rooms">`/api/rooms` 차례(최근 활동 순)</param>
    /// <param name="pinned">사용자가 고정한 방 (없어졌으면 무시)</param>
    public static string? Pick(IReadOnlyList<RoomState> rooms, string? pinned)
    {
        if (pinned is not null && rooms.Any(r => r.Id == pinned)) return pinned;
        return (rooms.FirstOrDefault(r => r.IsApproval) ?? rooms.FirstOrDefault())?.Id;
    }

    /// <summary>
    /// 지금 방에서 바꿀 방, 바꾸지 않으면 null. 신호마다 "가장 최근 방"을 다시 고르면 두 방이 번갈아 움직일 때 미니 창이 오가며
    /// 다시 읽으므로(지휘자 검토 R1) 바꾸는 때를 좁힌다: 고정한 방 · 승인 기다림이 새로 생김 · 지금 방이 없음 ·
    /// 지금 방은 쉬는데 가장 최근 방이 도는 중.
    /// </summary>
    public static string? Next(IReadOnlyList<RoomState> rooms, string? pinned, string? current)
    {
        string? To(string? id) => id == current ? null : id;
        if (pinned is not null && rooms.Any(r => r.Id == pinned)) return To(pinned);
        var now = rooms.FirstOrDefault(r => r.Id == current);
        if (rooms.FirstOrDefault(r => r.IsApproval) is { } approval && now is not { IsApproval: true }) return To(approval.Id);
        if (now is null) return To(rooms.FirstOrDefault()?.Id);
        return now.IsIdle && rooms.FirstOrDefault() is { IsIdle: false } recent ? To(recent.Id) : null;
    }

    /// <summary>고정한 방 정리: 목록에 없으면 풀지만, 빈 목록(서버를 다시 켜는 중 등)이면 그대로 둔다.</summary>
    public static string? KeepPin(IReadOnlyList<RoomState> rooms, string? pinned) =>
        pinned is null || rooms.Count == 0 || rooms.Any(r => r.Id == pinned) ? pinned : null;
}

/// <summary>
/// 사용자가 고른 방의 기억. 머리줄에서 고정한 방 · 펫을 눌러 연 방 · 미니 화면 안에서 옮겨 간 방(Ctrl+K, 다른 방 배지)을 가려, 창을 떠날 때 앞서 고른 방으로 되돌아가지 않게 한다.
/// </summary>
public sealed class MiniChoice
{
    private string? _moved; // 자동일 때 옮겨 간 방
    private readonly HashSet<string> _seen = []; // 옮길 때 이미 기다리던 방 — 두고 온 것이라 되돌아가지 않는다
    private string? _held;
    private int _unlisted; // 옮기거나 고정한 방이 아직 목록에 없으면(방금 만든 방), 없어진 방으로 보기 전에 더 기다릴 목록 수

    /// <summary>고정한 방 (null = 자동).</summary>
    public string? Pinned { get; private set; }

    /// <summary>펫을 눌러 연 방 — 숨길 때까지 자동 전환하지 않는다. 숨기거나 머리줄에서 고르면 null.</summary>
    public string? Held
    {
        get => _held;
        set
        {
            _held = value;
            if (value is not null) _moved = null; // 숨긴 뒤 그 전에 옮겼던 방으로 가지 않게
        }
    }

    /// <summary>머리줄에서 고름 (null = 자동). 방금 만든 방은 이 창의 목록에 아직 없을 수 있다(listed = false).</summary>
    public void Pin(string? id, bool listed = true) => (Pinned, Held, _moved, _unlisted) = (id, null, null, listed ? 0 : 2);

    /// <summary>새 목록을 받음: 고정한 방이 없어졌으면 푼다. 방금 옮기거나 고정한 방은 두 번째 목록에도 없을 때만 — 첫 목록은 방을 만들기 전에 받기 시작한 것일 수 있다.</summary>
    public void KeepPin(IReadOnlyList<RoomState> rooms)
    {
        if (rooms.Count == 0) return; // 서버를 다시 켜는 중
        if (_unlisted > 0) _unlisted = rooms.Any(r => r.Id == (Pinned ?? _moved)) ? 0 : _unlisted - 1;
        if (_unlisted == 0) Pinned = MiniRoom.KeepPin(rooms, Pinned);
    }

    /// <summary>미니 화면 안에서 다른 방으로 옮김: 펫으로 열었으면 그 방을 붙잡고, 고정했으면 고정을 옮기고, 자동이면 새로 기다리는 방이 생길 때까지 머문다.</summary>
    public void Move(string id, IReadOnlyList<RoomState> rooms)
    {
        if (Held is not null)
        {
            Held = id;
            return;
        }
        _unlisted = rooms.Any(r => r.Id == id) ? 0 : 2;
        if (Pinned is not null) Pinned = id;
        else
        {
            _moved = id;
            _seen.Clear();
            _seen.UnionWith(rooms.Where(r => r.IsApproval).Select(r => r.Id));
        }
    }

    /// <summary>지금 방에서 바꿀 방, 바꾸지 않으면 null.</summary>
    public string? Next(IReadOnlyList<RoomState> rooms, string? current, bool visible)
    {
        if (Held is not null && visible) return null;
        if (_unlisted > 0 && (Pinned ?? _moved) is { } fresh) return fresh == current ? null : fresh;
        if (_moved is not { } moved) return MiniRoom.Next(rooms, Pinned, current);
        if (rooms.Count == 0) return null; // 서버를 다시 켜는 중
        _seen.IntersectWith(rooms.Where(r => r.IsApproval).Select(r => r.Id)); // 답한 방이 또 기다리면 새것
        if (rooms.FirstOrDefault(r => r.Id == moved) is { } room && (room.IsApproval || rooms.All(r => !r.IsApproval || _seen.Contains(r.Id))))
            return moved == current ? null : moved;
        _moved = null;
        return (rooms.FirstOrDefault(r => r.IsApproval && !_seen.Contains(r.Id)) is { } asks ? asks.Id : MiniRoom.Next(rooms, null, current)) is { } to && to != current ? to : null;
    }
}

/// <summary>미니 화면의 머리줄이 보낸 부탁: 큰 창에서 열기, 또는 방 고정 (RoomId가 null이면 자동).</summary>
public readonly record struct MiniMessage(bool OpenMain, string? RoomId)
{
    /// <summary>{"type":"open-main"} · {"type":"pin-room","roomId":방 ID 또는 null}. 그 밖의 모양이면 null.</summary>
    public static MiniMessage? Parse(string? json)
    {
        if (json is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return null;
            switch (type.GetString())
            {
                case "open-main": return new(true, null);
                case "pin-room" when root.TryGetProperty("roomId", out var room):
                    if (room.ValueKind == JsonValueKind.Null) return new(false, null);
                    return room.ValueKind == JsonValueKind.String && room.GetString() is { } id && MainForm.IsRoomId(id) ? new(false, id) : null;
                default: return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) // 뒤쪽은 짝이 맞지 않는 유니코드 글
        {
            return null;
        }
    }
}

/// <summary>미니 창이 스스로 여는 이동 하나. 닿기 전의 주소는 사용자가 옮긴 것이 아니다. 닿지 못하고 끝나면(취소) 기다리기를 그만둔다.</summary>
public sealed class MiniTrip
{
    private string? _to;
    private ulong? _id;

    /// <summary>방을 열기 시작함 (null = 기다릴 것 없음).</summary>
    public void Start(string? room) => (_to, _id) = (room, null);

    /// <summary>웹 화면이 이동을 시작함.</summary>
    public void Started(string? room, ulong id)
    {
        if (_to is not null && room == _to) _id = id;
    }

    /// <summary>주소가 이 방으로 바뀜. 아직 다른 방으로 가는 중이면 false.</summary>
    public bool Reached(string room)
    {
        if (_to is not null && _to != room) return false;
        _to = null;
        return true;
    }

    /// <summary>이동이 끝남. 가려던 방에 닿지 못했으면 true.</summary>
    public bool Failed(ulong id)
    {
        if (_to is null || _id != id) return false;
        _to = null;
        return true;
    }
}

/// <summary>전역 단축키 (물을 것 2, 설정 Hotkey — 기본 Ctrl+Alt+Space). RegisterHotKey의 수정 키 · 가상 키.</summary>
public readonly record struct Hotkey(uint Modifiers, Keys Key)
{
    public const uint Alt = 0x1, Control = 0x2, Shift = 0x4, Win = 0x8, NoRepeat = 0x4000;

    /// <summary>화면의 키 자리 이름(KeyboardEvent.code) ↔ 가상 키. 글자 · 숫자 · F1~F12는 이름에서 바로 나온다.</summary>
    private static readonly (string Code, Keys Key)[] Codes =
    [
        ("Minus", Keys.OemMinus), ("Equal", Keys.Oemplus), ("BracketLeft", Keys.OemOpenBrackets), ("BracketRight", Keys.OemCloseBrackets), ("Backslash", Keys.OemPipe),
        ("Semicolon", Keys.OemSemicolon), ("Quote", Keys.OemQuotes), ("Backquote", Keys.Oemtilde), ("Comma", Keys.Oemcomma), ("Period", Keys.OemPeriod), ("Slash", Keys.OemQuestion),
        ("NumpadAdd", Keys.Add), ("NumpadSubtract", Keys.Subtract), ("NumpadMultiply", Keys.Multiply), ("NumpadDivide", Keys.Divide), ("NumpadDecimal", Keys.Decimal),
        .. Enumerable.Range(0, 26).Select(i => ($"Key{(char)('A' + i)}", Keys.A + i)),
        .. Enumerable.Range(0, 10).SelectMany(i => new[] { ($"Digit{i}", Keys.D0 + i), ($"Numpad{i}", Keys.NumPad0 + i) }),
    ];

    /// <summary>화면이 저장하는 모양 ("Ctrl+Alt+KeyM"). 화면에 없는 키는 Keys 이름 그대로.</summary>
    public override string ToString()
    {
        var key = Key;
        return string.Concat((Modifiers & Win) != 0 ? "Win+" : "", (Modifiers & Control) != 0 ? "Ctrl+" : "", (Modifiers & Alt) != 0 ? "Alt+" : "", (Modifiers & Shift) != 0 ? "Shift+" : "",
            Codes.FirstOrDefault(c => c.Key == key).Code ?? key.ToString());
    }

    /// <summary>"Ctrl+Alt+Space" 같은 글 (키는 Keys 이름이나 화면의 키 자리 이름). 수정 키가 하나도 없거나 키가 없으면 null (아무 키나 가로채지 않게). 비우면 단축키 없음.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint mods = 0;
        Keys? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= Control; break;
                case "alt": mods |= Alt; break;
                case "shift": mods |= Shift; break;
                case "win": mods |= Win; break;
                case var code when Array.FindIndex(Codes, c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at:
                    if (key is not null) return null;
                    key = Codes[at].Key;
                    break;
                default:
                    // 숫자만 쓴 글은 Enum.TryParse가 값으로 읽고("1" → LButton), 쉼표는 플래그를 합친다("A,B") — 키 이름 하나만 받는다
                    if (key is not null || raw.All(char.IsDigit) || raw.Contains(',') || !Enum.TryParse<Keys>(raw, ignoreCase: true, out var k)
                        || k is Keys.None || (k & Keys.Modifiers) != 0 || !Enum.IsDefined(k)
                        || k is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin
                            or Keys.LButton or Keys.RButton or Keys.MButton or Keys.XButton1 or Keys.XButton2)
                        return null;
                    key = k;
                    break;
            }
        }
        return mods != 0 && key is { } final ? new Hotkey(mods, final) : null;
    }
}
