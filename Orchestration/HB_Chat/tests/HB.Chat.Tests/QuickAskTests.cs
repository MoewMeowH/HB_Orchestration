using System.Net;
using System.Text.Json;
using HB.Chat;
using HB.Chat.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>빠른 질문의 서버 쪽: 만들기 · 방으로 만들기 · 지우기 · 보이는 곳.</summary>
public sealed class QuickAskTests : IDisposable
{
    private readonly ChatApp app = new();
    private readonly AppClient http;
    public QuickAskTests() => http = new(app);
    public void Dispose() { http.Dispose(); app.Dispose(); }

    private RoomHub Hub => app.Services.GetRequiredService<RoomHub>();
    private RoomRemover Remover => app.Services.GetRequiredService<RoomRemover>();
    private string Data => Path.Combine(app.Dir, "data");

    private async Task<Room> NewAsync(string workspace = "ws") => app.Store.Get((await http.DoneAsync("/?handler=Quick", ("workspace", workspace))).Id!)!;

    /// <summary>말이 오간 빠른 질문 (마지막 답에서 ago 지남).</summary>
    private Room Asked(string title, TimeSpan ago = default)
    {
        var room = app.Room(title, ChatApp.User("찾을 글 " + title, 1), ChatApp.Conductor("답", 2));
        return app.Store.Update(room.Id, r => r with { Quick = true, LastRunAt = DateTimeOffset.Now - ago })!;
    }

    [Fact]
    public async Task Create_ReadRoomWithDefaultModel_ReusesUnsent()
    {
        var room = await NewAsync();
        Assert.Equal((true, PermissionLevel.Read, app.Services.GetRequiredService<IOptions<ChatOptions>>().Value.DefaultModel, "ws"), (room.Quick, room.Level, room.Model, room.Workspace));
        Assert.Equal(room.Id, (await NewAsync()).Id);
        Assert.NotEqual(room.Id, (await NewAsync("ToolWithCS")).Id);

        // 말을 보냈거나 권한을 바꾼 것은 다시 쓰지 않는다
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        var second = await NewAsync();
        Assert.NotEqual(room.Id, second.Id);
        app.Store.Update(second.Id, r => r with { LastRunAt = DateTimeOffset.Now });
        Assert.NotEqual(second.Id, (await NewAsync()).Id);
    }

    [Fact]
    public async Task Create_AfterAskingOutside_IsNew()
    {
        OutsideApp.Allow(app, "ws");
        var room = await NewAsync();
        Assert.Null(Hub.AskOutside(room.Id, "q", [], "", null, null, false));
        Assert.NotEqual(room.Id, (await NewAsync()).Id);
    }

    /// <summary>버린 캡처 · 바꾼 연결 · 곧 정리될 방이 새 빠른 질문에 섞이지 않는다.</summary>
    [Fact]
    public async Task Create_ReusesOnlyUntouched()
    {
        var shot = await NewAsync();
        Directory.CreateDirectory(Attachments.Folder(Data, shot.Id));
        var changes = new Func<Room, Room>[]
        {
            r => r with { McpExtra = ["notion"] },
            r => r with { McpOff = ["hb-orchestration", "다른 연결"] },
            r => r with { AskRunMode = true },
            r => r with { Rnd = true },
            r => r with { CreatedAt = DateTimeOffset.Now.AddDays(-29) },
        };
        var seen = new HashSet<string> { shot.Id };
        foreach (var change in changes)
        {
            var room = await NewAsync();
            Assert.True(seen.Add(room.Id));
            app.Store.Update(room.Id, change);
        }
        var last = await NewAsync();
        Assert.DoesNotContain(last.Id, seen);
        Assert.Equal(last.Id, (await NewAsync()).Id);
    }

    [Fact]
    public async Task Create_RefusesUnknownFolder()
    {
        var before = app.Store.All().Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/?handler=Quick", ("workspace", "없는 폴더"))).Code);
        Assert.Equal(before, app.Store.All().Count);
    }

    [Fact]
    public async Task Folders_LastViewedFirst()
    {
        var workspaces = app.Services.GetRequiredService<IOptions<ChatOptions>>().Value.AllWorkspaces.Select(w => w.Name).ToList();
        var room = app.Store.Create(workspaces[^1], PermissionLevel.Read, "opus", "본 방");
        var folders = (await http.GetAsync<QuickFoldersJson>("/?handler=QuickFoldersJson&room=" + room.Id)).Folders;
        Assert.Equal([workspaces[^1], .. workspaces[..^1]], folders);

        // 본 방을 모르면 마지막에 답한 방
        app.Store.Update(app.Store.Create(workspaces[0], PermissionLevel.Read, "opus", "답한 방").Id, r => r with { LastRunAt = DateTimeOffset.Now });
        Assert.Equal(workspaces, (await http.GetAsync<QuickFoldersJson>("/?handler=QuickFoldersJson")).Folders);
    }

    [Fact]
    public async Task Keep_MakesNormalRoom()
    {
        var room = Asked("남길 것");
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=QuickKeep")).Code);
        Assert.Equal(room with { Quick = false }, app.Store.Get(room.Id));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync($"/Room/{room.Id}?handler=QuickDelete")).Code); // 이제 보통 방이다
        Assert.NotNull(app.Store.Get(room.Id));
        app.Store.Update(room.Id, r => r with { LastRunAt = DateTimeOffset.Now.AddDays(-40) });
        Assert.Empty(Remover.Purge(DateTimeOffset.Now));
    }

    /// <summary>지우기가 먼저 표시했으면 방으로 만들었다고 하지 않고, 방으로 만든 것이 먼저면 지우지 않는다.</summary>
    [Fact]
    public async Task KeepAndDelete_OnlyOneWins()
    {
        var room = Asked("겹친 것");
        app.Store.Update(room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync($"/Room/{room.Id}?handler=QuickKeep")).Code);
        Assert.True(app.Store.Get(room.Id)!.Quick);
        app.Store.Update(room.Id, r => r with { DeletedAt = null });

        Assert.NotNull(Remover.DeleteQuick(room.Id, out _, still: _ => false)); // 30일 정리가 고른 뒤 답이 끝났다
        Assert.Null(app.Store.Get(room.Id)!.DeletedAt);
    }

    /// <summary>지운다고 표시하기 직전에 들어온 말은 답한다.</summary>
    [Fact]
    public void Delete_MessageJustBefore_KeepsRoom()
    {
        var room = Asked("막 물은 것");
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        try
        {
            Assert.NotNull(Remover.DeleteQuick(room.Id, out _, still: _ => Hub.Send(room.Id, "approve please") is null));
            Assert.Null(app.Store.Get(room.Id)!.DeletedAt);
            Assert.True(File.Exists(app.TranscriptPath(room.SessionId)));
        }
        finally { Hub.Stop(room.Id); }
    }

    /// <summary>세션 기록 · 서브에이전트 기록 폴더.</summary>
    private string[] Session(string id)
    {
        var folder = Path.ChangeExtension(app.TranscriptPath(id), null);
        Directory.CreateDirectory(Path.Combine(folder, "subagents"));
        File.WriteAllText(Path.Combine(folder, "subagents", "agent-1.jsonl"), "{}");
        return [app.TranscriptPath(id), folder];
    }

    [Fact]
    public async Task Delete_RemovesFilesAndSession()
    {
        var room = Asked("지울 것");
        string[] files = [.. RoomListTests.WriteRoomFiles(Data, room), .. Session(room.SessionId)];
        var past = Guid.NewGuid().ToString("D"); // 답을 되돌리기 전 세션
        File.WriteAllText(app.TranscriptPath(past), "{}");
        app.Store.Update(room.Id, r => r with { PastSessions = [past] });
        var other = Asked("남을 것");

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=QuickDelete")).Code);
        Assert.Null(app.Store.Get(room.Id));
        Assert.All([.. files, app.TranscriptPath(past)], f => Assert.False(Path.Exists(f), f));
        Assert.True(File.Exists(app.TranscriptPath(other.SessionId)));
    }

    /// <summary>다른 프로그램이 잡은 기록은 놓을 때까지 다시 해 보고, 그래도 남으면 알린다. 나머지는 지운다.</summary>
    [Fact]
    public async Task Delete_TellsLeftSessionFiles()
    {
        var (soon, stuck) = (Asked("곧 놓는 것"), Asked("안 놓는 것"));
        var (soonFiles, stuckFiles) = (Session(soon.SessionId), Session(stuck.SessionId));
        var held = File.Open(soonFiles[0], FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(300); held.Dispose(); });
        async Task<string[]> LeftAsync(Room room)
        {
            var (code, text) = await http.PostAsync($"/Room/{room.Id}?handler=QuickDelete");
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Null(app.Store.Get(room.Id));
            return JsonSerializer.Deserialize<QuickDeletedJson>(text, JsonSerializerOptions.Web)!.Left.ToArray();
        }
        Assert.Empty(await LeftAsync(soon));
        await release;
        Assert.All(soonFiles, f => Assert.False(Path.Exists(f), f));

        using (File.Open(stuckFiles[0], FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal([stuckFiles[0]], await LeftAsync(stuck));
        Assert.True(File.Exists(stuckFiles[0]));
        Assert.False(Path.Exists(stuckFiles[1]));
    }

    [Fact]
    public async Task Delete_KeepsSessionAndAttachments_ForkStillNeeds()
    {
        var room = Asked("갈래의 원래");
        var shots = Directory.CreateDirectory(Attachments.Folder(Data, room.Id)).FullName;
        File.WriteAllText(Path.Combine(shots, "shot.png"), "x");
        string[] files = [.. Session(room.SessionId), Path.Combine(shots, "shot.png")];
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=Fork")).Code);
        Assert.False(Assert.Single(app.Store.All(), r => r.ForkOf == room.SessionId).Quick); // 갈래는 보통 방
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=QuickDelete")).Code);
        Assert.Null(app.Store.Get(room.Id));
        Assert.All(files, f => Assert.True(Path.Exists(f), f));
    }

    [Fact]
    public async Task Delete_RefusedWhileAnswering()
    {
        var room = Asked("답하는 중", TimeSpan.FromDays(40));
        app.Store.Update(room.Id, r => r with { Level = PermissionLevel.Command });
        Hub.Send(room.Id, "approve please");
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync($"/Room/{room.Id}?handler=QuickDelete")).Code);
            Assert.Empty(Remover.Purge(DateTimeOffset.Now));
            Assert.Null(app.Store.Get(room.Id)!.DeletedAt);
        }
        finally { Hub.Stop(room.Id); }
    }

    [Fact]
    public void Purge_ThirtyDaysAfterLastAnswer()
    {
        var (kept, old, normal) = (Asked("29일", TimeSpan.FromDays(29)), Asked("30일", TimeSpan.FromDays(30)), Asked("보통 방", TimeSpan.FromDays(400)));
        app.Store.Update(normal.Id, r => r with { Quick = false });
        var now = DateTimeOffset.Now;
        var unsent = app.Store.Create("ws", PermissionLevel.Read, "opus", null, shape: r => r with { Quick = true, CreatedAt = now.AddDays(-31) });
        Assert.Equal([old.Id, unsent.Id], Remover.Purge(now));
        Assert.False(File.Exists(app.TranscriptPath(old.SessionId)));
        Assert.All([kept, normal], r => Assert.NotNull(app.Store.Get(r.Id)));
    }

    /// <summary>밖에만 물은 빠른 질문도 마지막으로 물은 때부터 30일. 밖의 답을 기다리거나 물은 것을 읽지 못하면 다음에.</summary>
    [Fact]
    public async Task Purge_CountsFromLastOutsideAsk()
    {
        var now = DateTimeOffset.Now;
        Room Quick() => app.Store.Create("ws", PermissionLevel.Read, "opus", null, shape: r => r with { Quick = true, CreatedAt = now.AddDays(-80) });
        OutsideApp.Allow(app, "ws");
        var end = new TaskCompletionSource();
        app.CodexTurn = async s => { await end.Task; await s.AgentMessageAsync("m1", "답"); await s.CompleteTurnAsync(); };
        var (room, broken, blank) = (Quick(), Quick(), Quick());
        Assert.Null(Hub.AskOutside(room.Id, "q", [], "", null, null, false));
        var file = Path.Combine(Data, OutsideAsks.Folder, broken.Id + ".json");
        using (File.Open(Touch(file), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal([blank.Id], Remover.Purge(now.AddDays(31))); // 하나는 답을 기다리고 하나는 읽지 못한다
        File.Delete(file);
        end.SetResult();
        for (var until = DateTime.UtcNow.AddSeconds(30); Hub.OutsideAsks.Answering > 0; await Task.Delay(20)) Assert.True(DateTime.UtcNow < until, "답이 끝나지 않음");
        Assert.Equal([broken.Id], Remover.Purge(now.AddDays(29)));
        Assert.Equal([room.Id], Remover.Purge(DateTimeOffset.Now.AddDays(30)));

        static string Touch(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
            return path;
        }
    }

    /// <summary>되살린 목록에는 방금 말한 때 · 갈래가 빠져 있을 수 있다.</summary>
    [Fact]
    public void Purge_NothingWhenRoomListIsNotTrusted()
    {
        var room = Asked("오래된 것", TimeSpan.FromDays(40));
        File.WriteAllText(Path.Combine(Data, "rooms.json.broken-20261227-000000"), "{");
        var store = new RoomStore(Path.Combine(Data, "rooms.json"));
        Assert.NotNull(store.Untrusted);
        var remover = ActivatorUtilities.CreateInstance<RoomRemover>(app.Services, store);
        Assert.Empty(remover.Purge(DateTimeOffset.Now));
        Assert.StartsWith("지금은 지우지 않아요", remover.DeleteQuick(room.Id, out _)); // 기록만 남기고 지웠다고 하지 않는다
        Assert.Null(store.Get(room.Id)!.DeletedAt);
        Assert.True(File.Exists(app.TranscriptPath(room.SessionId)));
    }

    [Fact]
    public async Task Hidden_FromPickersAndTables_ShownInSearch()
    {
        var quick = Asked("숨은 것");
        var normal = app.Room("보통 방", ChatApp.User("찾을 글", 1), ChatApp.Conductor("답", 2));
        foreach (var id in new[] { quick.Id, normal.Id }) app.Store.Update(id, r => r with { ContextTokens = 50_000, ContextWindow = 200_000 });
        var lead = app.Room("총괄", ChatApp.User("총괄 말", 1));

        var picks = await http.GetAsync<List<SubPickJson>>("/?handler=SubPickJson&lead=" + lead.Id);
        Assert.Equal([normal.Id], picks.Select(p => p.Id));
        Assert.Contains("빠른 질문", Hub.WhyNotLink(lead, app.Store.Get(quick.Id)));
        Assert.Null(Hub.FindLink(lead.Id, "숨은 것", add: true));
        Assert.Contains("빠른 질문", RoomHub.WhyNotLead(app.Store.Get(quick.Id)));
        Assert.Equal([normal.Id], (await http.GetAsync<LimitsJson>("/?handler=LimitsJson")).Contexts.Select(c => c.Room));

        var hits = (await http.GetAsync<SearchJson>("/?handler=SearchJson&q=" + Uri.EscapeDataString("찾을 글"))).Hits;
        Assert.Equal([(normal.Id, false), (quick.Id, true)], hits.Select(h => (h.RoomId, h.Quick)).OrderBy(h => h.Quick));

        // 데스크톱은 알림 · 끌 때 확인에 쓰므로 표시와 함께 받는다
        var rows = await http.GetAsync<List<RoomRow>>("/api/rooms");
        Assert.True(rows.Single(r => r.Id == quick.Id).Quick);
        Assert.False(rows.Single(r => r.Id == normal.Id).Quick);
    }

    [Fact]
    public async Task Clear_MakesNormalRoom()
    {
        var room = Asked("비울 것");
        var before = app.Store.All().Select(r => r.Id).ToHashSet();
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=NewSession")).Code);
        Assert.False(Assert.Single(app.Store.All(), r => !before.Contains(r.Id)).Quick);
    }

    [Fact]
    public async Task Attached_ByNameInsideRoomOnly()
    {
        var room = await NewAsync();
        var folder = Attachments.Folder(Data, room.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "shot 1.png"), "x");
        File.WriteAllText(Path.Combine(folder, "..", "out.png"), "x");
        var got = await http.GetAsync<AttachedJson>($"/Room/{room.Id}?handler=AttachedJson&name=" + Uri.EscapeDataString("shot 1.png"));
        Assert.Equal(new AttachedJson("shot 1.png", Path.Combine(folder, "shot 1.png"), $"/Room/{room.Id}?handler=Attachment&name=shot%201.png", true), got);
        foreach (var name in new[] { "none.png", "../out.png", Path.Combine(folder, "..", "out.png") })
            Assert.Equal(HttpStatusCode.NotFound, (await http.Http.GetAsync($"/Room/{room.Id}?handler=AttachedJson&name=" + Uri.EscapeDataString(name))).StatusCode);
    }

    /// <summary>표시가 없는 방의 파일 모양은 그대로다.</summary>
    [Fact]
    public void Saved_OnlyWhenSet()
    {
        app.Room("보통 방");
        Assert.DoesNotContain("quick", File.ReadAllText(Path.Combine(Data, "rooms.json")));
        var quick = Asked("빠른 질문");
        Assert.True(new RoomStore(Path.Combine(Data, "rooms.json")).Get(quick.Id)!.Quick);
    }
}
