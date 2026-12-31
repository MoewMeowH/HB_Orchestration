using System.Net;
using System.Text.Json.Nodes;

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
            var file = Path.Combine(dir, "rnd.json");
            for (var i = 0; i < 3; i++) Assert.Null(DailyCalls.Take(file, 3, Now));
            Assert.Contains("오늘 3번을 다 씀", DailyCalls.Take(file, 3, Now));
            Assert.Null(DailyCalls.Take(file, 3, Now.AddHours(1))); // 다음 날은 0부터
            File.WriteAllText(file, "{ 깨짐");
            Assert.NotNull(DailyCalls.Take(file, 3, Now));
            Assert.Equal("{ 깨짐", File.ReadAllText(file)); // 덮지 않는다
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void WhyCard_MissingMode_And_SecretLookingFiles()
    {
        var list = ModeList.Empty with { ServerDefault = true };
        string? Why(string[] files, string? error = null) => RndCycle.WhyCard(new ModeCard("rnd_main", null, null, "", 0, files, 0, [], [], error), list, "{}");
        Assert.Contains("rnd_main 모드가 없음 (트레이 메뉴 \"새 판 받고 다시 켜기\"나 HB_Orchestration.bat modes", Why([], "모드 목록에 'rnd_main'가 없어요"));
        Assert.Contains("읽지 못함", RndCycle.WhyCard(new ModeCard("rnd_main", null, null, "", 0, [], 0, [], [], "x"), ModeList.Empty with { Error = "x" }, "{}"));
        foreach (var secret in new[] { ".mcp.json:1-9", "@orch/.npmrc:1-2", ".claude/settings.json", "a\\id_rsa", "tools/api-token.json:1-3", "Secrets.yaml" })
            Assert.Contains("비밀", Why([secret]));
        Assert.Null(Why(["연구/2026-12-30_주제/바퀴-01/조건서.md:1-80", "./src/Tokenizer.cs:1-20", "../a/token_count.csv:1-5", "연구/1.2/결과.json"]));
    }

    /// <summary>켜기는 앱 단계의 보통 방에서만. 켠 뒤 단계를 바꾸면 꺼져서 되돌려도 다시 켜야 하고, 끄기는 늘 된다.</summary>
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

        var project = app.Store.Create("ws", PermissionLevel.App, "opus", null, shape: r => r with { Project = true });
        Assert.Equal(HttpStatusCode.OK, await Set(project, true));
        Assert.True(app.Store.Get(project.Id)! is { RndOn: true, ProjectOn: true });
        app.Store.Update(project.Id, r => r with { Project = false }); // 이 앱을 함께 쓰는 다른 시험의 폴더에 프로젝트를 남기지 않는다

        var room = app.Store.Create("ws", PermissionLevel.App, "opus", null);
        Assert.Equal(HttpStatusCode.OK, await Set(room, true));
        async Task Level(string from, string to) => Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/Room/{room.Id}?handler=Settings", ("model", "opus"), ("effort", ""), ("level", to), ("expectedLevel", from))).Code);
        await Level("App", "App");
        Assert.True(app.Store.Get(room.Id)!.RndOn);
        await Level("App", "Command");
        await Level("Command", "App");
        Assert.False(app.Store.Get(room.Id)!.Rnd);

        // 외부 에이전트 서버를 끈 방에서는 켠 스위치만 보인다 (끌 수 있게)
        app.Store.Update(room.Id, r => r with { Rnd = true, McpOff = ["hb-orchestration"] });
        async Task<bool> Shown() => (await client.GetAsync<JsonNode>($"/Room/{room.Id}?handler=ChatJson"))["rnd"] is not null;
        Assert.True(await Shown());
        Assert.Equal(HttpStatusCode.OK, await Set(room, false));
        Assert.False(await Shown());
    }

    [Fact]
    public void Rules_OnlyWhenOn()
    {
        Assert.All(RndCycle.Modes, m => Assert.DoesNotContain(m, RoomRules.For(PermissionLevel.App)));
        var on = RoomRules.For(PermissionLevel.App, rnd: true);
        Assert.Contains("RND_CYCLE.md", on);
        Assert.Contains("rnd_main · rnd_check", on);
        Assert.Contains($"하루 {RndCycle.MaxPerDay}번", on);

        // 프로젝트의 "작업방에 나눈다"와 부딪히는 자리는 둘 다 켠 방에서만 정한다
        const string both = "프로젝트의 총괄이기도 하다";
        Assert.DoesNotContain(both, on);
        Assert.DoesNotContain(both, RoomRules.For(PermissionLevel.App, terminal: true, project: true, workspace: "ws"));
        Assert.Contains(both, RoomRules.For(PermissionLevel.App, terminal: true, rnd: true, project: true, workspace: "ws"));
    }
}
