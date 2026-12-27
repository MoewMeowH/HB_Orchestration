namespace HB.Chat.Tests;

public sealed class ContextUseTests
{
    /// <summary>압축되는 곳: 설정한 창과 모델 최대 중 작은 쪽보다 3.3만 아래.</summary>
    [Theory]
    [InlineData(283_000, 1_000_000, 250_000)]
    [InlineData(0, 1_000_000, 367_000)]
    [InlineData(283_000, 200_000, 167_000)]
    [InlineData(283_000, null, 250_000)]
    public void CompactAt(int setting, int? window, long want)
    {
        var room = new Room { Id = "a", SessionId = "s", Workspace = "ws", Level = default, Model = "opus", CreatedAt = default, ContextWindow = window };
        Assert.Equal(want, ContextUse.CompactAt(room, setting));
        Assert.Null(ContextUse.CompactAt(room with { Engine = RoomEngines.Codex }, setting));
    }
}
