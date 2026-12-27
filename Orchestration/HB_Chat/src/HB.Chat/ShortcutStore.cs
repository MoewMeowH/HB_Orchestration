using System.Text.Json;
using System.Text.RegularExpressions;

namespace HB.Chat;

/// <summary>`/api/appearance`의 단축키 칸. Keys는 사용자가 바꾼 것만 (이름 → 키, 빈 글은 끈 것), Error는 저장된 것을 읽지 못한 까닭.
/// Hotkeys는 데스크톱 앱이 알린 전역 단축키 (알린 적이 없으면 null), PausedMs는 데스크톱 앱이 전역 단축키를 비켜 줄 남은 시간.</summary>
public sealed record ShortcutsJson(IReadOnlyDictionary<string, string> Keys, string? Error, IReadOnlyList<HotkeyState>? Hotkeys, int PausedMs)
{
    public static ShortcutsJson Of(ShortcutStore store, HotkeyStatus status) => new(store.Read(), store.LoadError, status.States, status.PausedMs);
}

/// <summary>
/// 사용자가 바꾼 단축키 (데이터 폴더 shortcuts.json, 앱 전체). 기본 키는 화면(shortcuts.ts) · 데스크톱(Hotkeys)이 안다 — 여기는 이름과 모양만 본다.
/// 키는 글자가 아니라 키 자리(KeyboardEvent.code)로 적는다: "Ctrl+Shift+KeyB". 빈 글은 끈 것.
/// 읽지 못한 파일은 덮지 않는다. 모르는 이름 · 모양이 틀린 키는 파일에 그대로 두고 틀린 키만 듣지 않는다.
/// </summary>
public sealed partial class ShortcutStore
{
    private const int MaxNames = 100;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Lock _lock = new();
    private readonly JsonFile<ShortcutFile> _file;
    private Dictionary<string, string?> _keys;

    public string? LoadError { get; }

    public ShortcutStore(string path)
    {
        _file = new(path, Json, version: 1);
        var read = _file.Read(patient: true);
        LoadError = read.Error;
        _keys = read.Value?.Keys ?? [];
    }

    /// <summary>들을 수 있는 것만.</summary>
    public IReadOnlyDictionary<string, string> Read()
    {
        lock (_lock)
            return _keys.Where(k => IsName(k.Key) && k.Value is { } keys && (keys.Length == 0 || IsKeys(keys))).ToDictionary(k => k.Key, k => k.Value!);
    }

    /// <summary>저장. keys가 빈 글이면 끄기, null이면 기본값으로. 오류 문구(null이면 저장).</summary>
    public string? Set(string? name, string? keys)
    {
        if (name is null || !IsName(name)) return "알 수 없는 단축키예요.";
        if (keys is { Length: > 0 } && !IsKeys(keys)) return "쓸 수 없는 키예요.";
        lock (_lock)
        {
            if (LoadError is not null) return _file.Refusal(LoadError);
            var next = new Dictionary<string, string?>(_keys);
            if (keys is null) next.Remove(name);
            else next[name] = keys;
            if (next.Count > MaxNames) return $"단축키는 {MaxNames}개까지 바꿀 수 있어요.";
            if (_file.TryWrite(new ShortcutFile { Keys = next }) is { } error) return error;
            _keys = next;
        }
        return null;
    }

    private static bool IsName(string name) => NameShape().IsMatch(name);

    /// <summary>수정 키는 Ctrl · Alt · Shift 차례로. F1~F12가 아니면 Ctrl이나 Alt가 있어야 한다 (글자를 못 치게 되지 않도록).</summary>
    internal static bool IsKeys(string keys) => KeysShape().IsMatch(keys);

    [GeneratedRegex(@"\A[a-z][A-Za-z0-9]{0,30}\z")]
    private static partial Regex NameShape();

    [GeneratedRegex(@"\A(?:(?:Ctrl\+(?:Alt\+)?|Alt\+)(?:Shift\+)?[A-Z][A-Za-z0-9]{1,20}|(?:Shift\+)?F(?:[1-9]|1[0-2]))\z")]
    private static partial Regex KeysShape();

    private sealed class ShortcutFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, string?>? Keys { get; set; }
    }
}
