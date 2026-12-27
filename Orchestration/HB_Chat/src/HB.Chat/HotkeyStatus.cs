namespace HB.Chat;

/// <summary>데스크톱 앱이 알린 전역 단축키 하나. Keys는 들어야 할 키, Held는 지금 듣는 키 (없으면 빈 글), Error는 Keys를 못 듣는 까닭, Base는 설정 화면에서 바꾸지 않았을 때의 키.</summary>
public sealed record HotkeyState(string Name, string Keys, string Held, string? Error, string? Base = null);

/// <summary>
/// 데스크톱 앱과 설정 화면 사이의 쪽지 (메모리에만): 데스크톱이 알린 상태, 화면이 새 키를 받는 동안 전역 단축키를 비켜 달라는 부탁.
/// 부탁은 저절로 풀린다 — 받는 중에 탭이 닫혀도 전역 단축키가 돌아오게.
/// </summary>
public sealed class HotkeyStatus
{
    private const int PauseMs = 20_000, MaxStates = 20, MaxText = 200;

    private readonly Lock _lock = new();
    private HotkeyState[]? _states;
    private long _pausedUntil;

    /// <summary>알린 적이 없거나 데스크톱 앱이 끝났으면 null.</summary>
    public IReadOnlyList<HotkeyState>? States
    {
        get { lock (_lock) return _states; }
    }

    public int PausedMs
    {
        get { lock (_lock) return (int)Math.Clamp(_pausedUntil - Environment.TickCount64, 0, PauseMs); }
    }

    public void Pause(bool on)
    {
        lock (_lock) _pausedUntil = on ? Environment.TickCount64 + PauseMs : 0;
    }

    /// <summary>받은 상태로 바꾼다 (빈 목록은 데스크톱 앱이 끝난 것). Bad면 모양이 틀린 것, Changed는 앞과 다른가.</summary>
    public (bool Bad, bool Changed) Take(HotkeyState[] states)
    {
        if (states.Length > MaxStates || states.Any(s => s is not { Name: { Length: > 0 and <= MaxText }, Keys.Length: <= MaxText, Held.Length: <= MaxText } || s.Error?.Length > MaxText || s.Base?.Length > MaxText)) return (true, false);
        lock (_lock)
        {
            if ((_states ?? []).SequenceEqual(states)) return (false, false);
            _states = states.Length == 0 ? null : states;
            return (false, true);
        }
    }
}
