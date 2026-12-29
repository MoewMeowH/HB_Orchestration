using System.Net;

namespace HB.Chat.Tests;

public sealed class RndCycleTests(ChatApp app) : IClassFixture<ChatApp>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 23, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void Take_CountsPerDay_RefusesWhenUnreadable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hbchat-rnd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (var i = 0; i < RndCycle.MaxPerDay; i++) Assert.Null(RndCalls.Take(dir, Now));
            Assert.Contains("다 씀", RndCalls.Take(dir, Now));
            Assert.Null(RndCalls.Take(dir, Now.AddHours(1))); // 다음 날은 0부터
            var file = Path.Combine(dir, "rnd.json");
            File.WriteAllText(file, "{ 깨짐");
            Assert.NotNull(RndCalls.Take(dir, Now));
            Assert.Equal("{ 깨짐", File.ReadAllText(file)); // 덮지 않는다
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>켜기는 앱 단계의 보통 방에서만. 켠 뒤 쓸 수 없는 방이 되면 효과가 없어지고, 끄기는 늘 된다. 갈래는 꺼진 채 시작한다.</summary>
    [Fact]
    public async Task Switch_OnlyInPlainAppRooms()
    {
        using var client = new AppClient(app);
        async Task<HttpStatusCode> Set(Room room, bool on) => (await client.PostAsync($"/Room/{room.Id}?handler=Rnd", ("on", on ? "true" : "false"))).Code;
        foreach (var refused in new[]
                 {
                     app.Store.Create("ws", PermissionLevel.Command, "opus", null),
                     app.Store.Create("ws", PermissionLevel.App, "opus", null, shape: r => r with { IsSub = true }),
                     app.Store.Create("ws", PermissionLevel.App, "opus", null, shape: r => r with { Schedule = new ScheduleMark("s", "r") }),
                 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, await Set(refused, true));
            Assert.False(app.Store.Get(refused.Id)!.Rnd);
        }

        var room = app.Store.Create("ws", PermissionLevel.App, "opus", null);
        Assert.Equal(HttpStatusCode.OK, await Set(room, true));
        Assert.True(app.Store.Get(room.Id)!.RndOn);
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        Assert.False(app.Store.Get(room.Id)!.RndOn);
        Assert.Equal(HttpStatusCode.OK, await Set(room, false));
        Assert.False(app.Store.Get(room.Id)!.Rnd);
    }

    [Fact]
    public void Rules_OnlyWhenOn()
    {
        Assert.DoesNotContain(RndCycle.Mode, RoomRules.For(PermissionLevel.App));
        var on = RoomRules.For(PermissionLevel.App, rnd: true);
        Assert.Contains("RND_CYCLE.md", on);
        Assert.Contains($"하루 {RndCycle.MaxPerDay}번", on);
    }
}
