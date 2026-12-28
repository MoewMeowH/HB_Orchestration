using HB.Chat;

namespace HB.Chat.Tests;

/// <summary>모르는 권한 단계가 든 방 색인은 오류로 두고 덮어쓰지 않는다.</summary>
public sealed class PermissionLevelMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-level-" + Guid.NewGuid().ToString("N")[..8]);

    public PermissionLevelMigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void UnknownLevel_IsLoadError_NotOverwritten()
    {
        var path = Path.Combine(_dir, "rooms.json");
        new RoomStore(path).Create("ws", PermissionLevel.Read, "opus", null);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"level\": \"Read\"", "\"level\": \"Nope\""));
        Assert.NotNull(new RoomStore(path).LoadError);
    }
}
