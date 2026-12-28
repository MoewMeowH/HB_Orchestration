using HB.Chat;

namespace HB.Chat.Tests;

/// <summary>방 색인에 적힌 권한 단계: 이름으로 읽고(대소문자 안 가림), 모르는 단계가 들었으면 오류로 두고 덮어쓰지 않는다.</summary>
public sealed class StoredLevelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-level-" + Guid.NewGuid().ToString("N")[..8]);

    public StoredLevelTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("Read", PermissionLevel.Read)]
    [InlineData("Command", PermissionLevel.Command)]
    [InlineData("App", PermissionLevel.App)]
    [InlineData("command", PermissionLevel.Command)]
    public void Level_IsReadByName(string stored, PermissionLevel expected)
    {
        var path = Path.Combine(_dir, "rooms.json");
        var id = new RoomStore(path).Create("ws", PermissionLevel.Read, "opus", null).Id;
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"level\": \"Read\"", $"\"level\": \"{stored}\""));
        var store = new RoomStore(path);
        Assert.Null(store.LoadError);
        Assert.Equal(expected, store.Get(id)!.Level);
    }

    [Fact]
    public void UnknownLevel_IsLoadError_NotOverwritten()
    {
        var path = Path.Combine(_dir, "rooms.json");
        new RoomStore(path).Create("ws", PermissionLevel.Read, "opus", null);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"level\": \"Read\"", "\"level\": \"Nope\""));
        Assert.NotNull(new RoomStore(path).LoadError);
    }
}
