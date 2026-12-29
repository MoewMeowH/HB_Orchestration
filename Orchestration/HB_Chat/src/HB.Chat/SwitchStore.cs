using System.Text.Json;

namespace HB.Chat;

/// <summary>
/// 켜고 끄는 앱 전체 설정 하나 (기본 켬): 코드를 고친 답 뒤의 컴파일 확인(unity-check.json) · 쉬는 동안 대화 요약(idle-compact.json).
/// 파일을 읽지 못하면 덮지 않고 끈 것으로 본다 — 꺼 둔 것을 앱이 몰래 하지 않게.
/// </summary>
public sealed class SwitchStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly JsonFile<SwitchFile> _file;
    private bool _on;

    public string? LoadError { get; }

    public SwitchStore(string path)
    {
        _file = new(path, Json, version: 1);
        var read = _file.Read(patient: true);
        LoadError = read.Error;
        _on = read.Error is null && (read.Value?.On ?? true);
    }

    public bool On
    {
        get { lock (_lock) return _on; }
    }

    /// <summary>저장. 오류 문구(null이면 저장).</summary>
    public string? Set(bool on)
    {
        lock (_lock)
        {
            if (LoadError is not null) return _file.Refusal(LoadError);
            if (_file.TryWrite(new SwitchFile { On = on }) is { } error) return error;
            _on = on;
        }
        return null;
    }

    private sealed class SwitchFile
    {
        public int Version { get; set; } = 1;
        public bool On { get; set; } = true;
    }
}
