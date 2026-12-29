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

    /// <summary>RND 사이클을 켠 방은 창을 40만까지 넓힌다. 이미 더 넓거나 CLI 기본(0)이면 그대로.</summary>
    [Theory]
    [InlineData(283_000, 400_000)]
    [InlineData(0, 0)]
    [InlineData(500_000, 500_000)]
    public void Window_RndRoom(int setting, int want)
    {
        var room = new Room { Id = "a", SessionId = "s", Workspace = "ws", Level = PermissionLevel.App, Model = "opus", CreatedAt = default, Rnd = true };
        Assert.Equal(want, ContextUse.Window(room, setting));
        Assert.Equal(setting, ContextUse.Window(room with { Rnd = false }, setting));
        Assert.Equal(setting, ContextUse.Window(room with { Level = PermissionLevel.Command }, setting));
    }
}
