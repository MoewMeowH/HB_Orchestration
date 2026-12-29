namespace HB.Chat;

/// <summary>방의 컨텍스트가 자동으로 압축되는 곳 (어림).</summary>
public static class ContextUse
{
    /// <summary>설정이 0일 때 CLI가 쓰는 창.</summary>
    private const long CliWindow = 400_000;

    /// <summary>실제 압축은 창보다 이만큼 아래에서 걸린다 — 창 23.3만 · 28.3만 · 40만에서 잰 값.</summary>
    private const long Below = 33_000;

    /// <summary><paramref name="setting"/>은 <see cref="ChatOptions.AutoCompactWindow"/>. 모델 최대가 더 작으면 그쪽을 본다. Codex 방은 기준을 몰라 null.</summary>
    public static long? CompactAt(Room room, int setting) =>
        room.IsCodexConductor ? null : Math.Min(Window(room, setting) is > 0 and { } window ? window : CliWindow, room.ContextWindow is > 0 and { } max ? max : long.MaxValue) - Below;

    /// <summary>그 방을 띄울 때 줄 자동 압축 창. 0이면 CLI 기본.</summary>
    public static int Window(Room room, int setting) => room.RndOn && setting is > 0 and < RndCycle.AutoCompactWindow ? RndCycle.AutoCompactWindow : setting;
}
