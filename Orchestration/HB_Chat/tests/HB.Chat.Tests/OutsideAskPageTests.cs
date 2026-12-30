using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Chat;
using HB.Chat.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>밖에 물어보기의 처리기: 설정에서 켜기 · 묻기 · 대화 속 자리 · 내보내기 · 같이 보기 · 지우기.</summary>
public sealed class OutsideAskPageTests(ChatApp app) : IClassFixture<ChatApp>
{
    private static async Task<JsonNode> Json(AppClient c, string url) => (await c.GetAsync<JsonNode>(url));

    private async Task<Room> AskedAsync(AppClient c, string title)
    {
        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("names", "ws"));
        var room = app.Room(title, ChatApp.User("첫 물음", 1), ChatApp.Conductor("첫 답", 2));
        var quotes = JsonSerializer.Serialize(new[] { new OutsideQuote("지휘자", "09:00", "첫 답의 **한 줄**") }, JsonSerializerOptions.Web);
        var (code, text) = await c.PostAsync($"/Room/{room.Id}?handler=OutsideAsk", ("question", "이게 맞아?"), ("quotes", quotes), ("ai", "codex"), ("codex", ""));
        Assert.True(code == HttpStatusCode.OK, text);
        var hub = app.Services.GetRequiredService<RoomHub>();
        for (var until = DateTime.UtcNow.AddSeconds(30); hub.OutsideAsks.Answering > 0; await Task.Delay(20)) Assert.True(DateTime.UtcNow < until, "답이 끝나지 않음");
        return room;
    }

    [Fact]
    public async Task Workspaces_StartOff_AndSwitchInSettings()
    {
        using var own = new ChatApp();
        using var c = new AppClient(own);
        var room = own.Room("꺼진 방", ChatApp.User("안녕", 1));
        Assert.False((bool)(await Json(c, $"/Room/{room.Id}?handler=ChatJson"))["canAskOutside"]!);
        var (code, text) = await c.PostAsync($"/Room/{room.Id}?handler=OutsideAsk", ("question", "q"), ("ai", "codex"));
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Contains("켜지 않았어요", text);

        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("names", "ws"), ("names", "없는 폴더"));
        var folders = (await Json(c, "/Settings?handler=ConnectJson"))["outsideFolders"]!.AsArray();
        Assert.Equal(["ws"], folders.Where(f => (bool)f!["on"]!).Select(f => (string)f!["name"]!));
        Assert.True((bool)(await Json(c, $"/Room/{room.Id}?handler=ChatJson"))["canAskOutside"]!);

        var choices = await Json(c, $"/Room/{room.Id}?handler=OutsideChoices");
        Assert.Null(choices["codexOff"]);
        Assert.NotNull(choices["geminiOff"]); // 이 앱에는 agy가 없다
        Assert.Empty(choices["going"]!.AsArray());
        Assert.False((bool)choices["reads"]!);

        // 파일 읽기는 따로 켜고, 물을 수 없는 폴더에는 켜지지 않는다
        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("names", "ws"), ("reads", "ws"), ("reads", "없는 폴더"));
        Assert.True((bool)(await Json(c, $"/Room/{room.Id}?handler=OutsideChoices"))["reads"]!);
        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("reads", "ws"));
        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("names", "ws"));
        Assert.All((await Json(c, "/Settings?handler=ConnectJson"))["outsideFolders"]!.AsArray(), f => Assert.False((bool)f!["reads"]!));

        // 읽기 설정 파일이 깨져도 물어보기는 끌 수 있다
        File.WriteAllText(Path.Combine(own.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatOptions>>().Value.DataFolder, "outside-read.json"), "{");
        await c.PostAsync("/Settings?handler=OutsideWorkspaces");
        Assert.False((bool)(await Json(c, $"/Room/{room.Id}?handler=ChatJson"))["canAskOutside"]!);
    }

    [Fact]
    public async Task Asked_SitsAtItsTime_AndIsExported()
    {
        using var c = new AppClient(app);
        var room = await AskedAsync(c, "자리");
        var trailing = (await Json(c, $"/Room/{room.Id}?handler=MessagesJson"))["trailing"]!.AsArray();
        var ask = Assert.Single(trailing)!;
        Assert.Equal("outside-ask", (string?)ask["kind"]);
        Assert.Equal("코덱스 답", (string?)ask["ask"]!["answers"]![0]!["text"]);
        var one = await Json(c, $"/Room/{room.Id}?handler=OutsideAsk&ask={ask["ask"]!["id"]}");
        Assert.Equal(ask["ask"]!.ToJsonString(), one.ToJsonString());

        // 그 뒤에 말이 더 오가면 그 말 앞에 남는다
        File.AppendAllText(app.TranscriptPath(room.SessionId), ChatApp.User("나중 말", (int)(DateTimeOffset.Now - ChatApp.Base).TotalSeconds + 60) + "\n");
        var page = await Json(c, $"/Room/{room.Id}?handler=MessagesJson");
        Assert.Equal(["user", "conductor", "outside-ask", "user"], page["items"]!.AsArray().Select(m => (string)m!["kind"]!));
        Assert.Empty(page["trailing"]!.AsArray());

        var export = (await c.Http.GetStringAsync($"/Room/{room.Id}?handler=Export")).ReplaceLineEndings("\n");
        Assert.Contains("> 첫 답의 **한 줄**\n\n이게 맞아?\n\n### Codex (Codex 기본)\n\n> 코덱스 답\n", export);
        Assert.True(export.IndexOf("코덱스 답", StringComparison.Ordinal) < export.IndexOf("나중 말", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Share_MakesAnAttachment_ThatSaysWhoseTextItIs()
    {
        using var c = new AppClient(app);
        var room = await AskedAsync(c, "같이 보기");
        var ask = app.Services.GetRequiredService<RoomHub>().OutsideAsks.All(room.Id).Single();
        var (code, text) = await c.PostAsync($"/Room/{room.Id}?handler=OutsideAskShare", ("ask", ask.Id));
        Assert.True(code == HttpStatusCode.OK, text);
        var saved = JsonNode.Parse(text)!;
        var body = File.ReadAllText((string)saved["path"]!);
        Assert.StartsWith("외부 AI의 글", body);
        foreach (var part in new[] { "이게 맞아?", "첫 답의 **한 줄**", "# Codex의 답 (Codex 기본)", "코덱스 답" }) Assert.Contains(part, body);
        Assert.Equal(body, await c.Http.GetStringAsync((string)saved["url"]!));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync($"/Room/{room.Id}?handler=OutsideAskShare", ("ask", "없음"))).Code);
    }

    /// <summary>Codex 홈의 개인 지침은 글이 있을 때만 나간다. 화면에는 나가는지만 알리고 내용과 경로는 보내지 않는다.</summary>
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "비밀 지침", true)]
    [InlineData("\r\n\r\n비밀 지침", "", true)]
    [InlineData(" \n", "비밀 지침", true)]
    [InlineData("", " \r\n\t\r\n", false)]
    public async Task Choices_TellWhetherPersonalInstructionsGoOut(string? over, string? agents, bool sent)
    {
        using var c = new AppClient(app);
        var room = app.Room("개인 지침");
        var home = Directory.CreateDirectory(Path.Combine(app.Dir, "codex")).FullName;
        string first = Path.Combine(home, "AGENTS.override.md"), second = Path.Combine(home, "AGENTS.md");
        try
        {
            if (over is not null) File.WriteAllText(first, over);
            if (agents is not null) File.WriteAllText(second, agents);
            var text = await c.Http.GetStringAsync($"/Room/{room.Id}?handler=OutsideChoices");
            Assert.Equal(sent, (bool)JsonNode.Parse(text)!["codexPersonal"]!);
            foreach (var secret in new[] { "비밀", "AGENTS", Path.GetFileName(app.Dir) }) Assert.DoesNotContain(secret, text);
        }
        finally { File.Delete(first); File.Delete(second); }
    }

    [Theory]
    [InlineData("{깨짐")]
    [InlineData("[null]")]
    [InlineData("""[{"who":"나","when":"","text":" "}]""")]
    [InlineData("""[{"text":"글"}]""")]
    public async Task BadQuotes_AreRefused(string quotes)
    {
        using var c = new AppClient(app);
        var room = app.Room("깨진 글");
        var (code, text) = await c.PostAsync($"/Room/{room.Id}?handler=OutsideAsk", ("question", "q"), ("quotes", quotes), ("ai", "codex"));
        Assert.Equal((HttpStatusCode.BadRequest, "옮긴 글을 읽지 못했어요."), (code, text));
    }

    [Fact]
    public async Task DeletingTheRoom_DeletesItsAsks()
    {
        using var c = new AppClient(app);
        var room = await AskedAsync(c, "지울 방");
        var file = Path.Combine(app.Dir, "data", OutsideAsks.Folder, room.Id + ".json");
        Assert.True(File.Exists(file));
        app.Store.Update(room.Id, r => r with { Merging = true });
        Assert.Equal((HttpStatusCode.BadRequest, RoomHub.MergingNow), await c.PostAsync($"/Room/{room.Id}?handler=Trash")); // 결과를 전할 데가 없어진다
        app.Store.Update(room.Id, r => r with { Merging = false });
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/Room/{room.Id}?handler=Trash")).Code);
        Assert.True(File.Exists(file)); // 되살리면 다시 보인다
        await c.DoneAsync("/?handler=DeleteTrash", ("ids", room.Id));
        Assert.False(File.Exists(file));
    }

    /// <summary>쓰는 중에 휴지통에 넣으면 답을 멈춘다.</summary>
    [Fact]
    public async Task TrashingTheRoom_StopsItsAnswers()
    {
        using var own = new ChatApp { CodexTurn = _ => Task.CompletedTask };
        using var c = new AppClient(own);
        await c.DoneAsync("/Settings?handler=OutsideWorkspaces", ("names", "ws"));
        var room = own.Room("멈출 방");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/Room/{room.Id}?handler=OutsideAsk", ("question", "q"), ("ai", "codex"))).Code);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/Room/{room.Id}?handler=Trash")).Code);
        var hub = own.Services.GetRequiredService<RoomHub>();
        for (var until = DateTime.UtcNow.AddSeconds(30); hub.OutsideAsks.Answering > 0; await Task.Delay(20)) Assert.True(DateTime.UtcNow < until, "멈추지 않음");
        Assert.Equal("stopped", hub.OutsideAsks.All(room.Id).Single().Answers.Single().State);
    }
}
