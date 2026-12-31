using System.Net;
using System.Text.Json.Nodes;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.SessionRecords;
using McpServer = HB.Orchestration.Shared.SessionState;

namespace HB.Chat.Tests;

/// <summary>"기록" 화면의 세션이 받는 것: 목록 · 세션 하나 · 대화 · 실행의 세션 · 서브에이전트 결과 · 방 컨텍스트.</summary>
public sealed class SessionsJsonTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc);
    private readonly ChatApp app = new();
    private readonly HttpClient _client;
    private string Log => Path.Combine(app.Dir, "calls.jsonl");
    private SessionScan Scan => app.Services.GetRequiredService<SessionScan>();

    public SessionsJsonTests() => _client = new() { BaseAddress = app.BaseAddress };

    public void Dispose()
    {
        _client.Dispose();
        app.Dispose();
    }

    private async Task<JsonNode> GetAsync(string url)
    {
        using var got = await _client.GetAsync(url);
        var text = await got.Content.ReadAsStringAsync();
        Assert.True(got.IsSuccessStatusCode, $"{url}: {got.StatusCode} {text}");
        Assert.Equal("no-store", got.Headers.CacheControl?.ToString());
        return JsonNode.Parse(text)!;
    }

    private async Task<HttpStatusCode> CodeAsync(string url)
    {
        using var got = await _client.GetAsync(url);
        return got.StatusCode;
    }

    /// <summary>목록을 화면처럼 되풀이해 받아, 보이는 줄이 다 차고 나머지도 다 읽힌 것.</summary>
    private async Task<JsonNode> ListAsync(string query = "")
    {
        for (var i = 0; i < 400; i++)
        {
            var list = await GetAsync("/Sessions?handler=ListJson" + query);
            if ((int)list["unread"]! == 0 && Rows(list).All(r => r["messages"] is not null)) return list;
            await Task.Delay(25);
        }
        throw new TimeoutException("목록이 차지 않음");
    }

    private static IEnumerable<JsonNode> Rows(JsonNode list) => list["sessions"]!.AsArray().Select(r => r!);
    private static string[] Ids(JsonNode list) => [.. Rows(list).Select(r => (string)r["id"]!)];

    private static CallRecord Call(string run, DateTimeOffset at, string mode = "review_main") => new()
    {
        Id = "c" + run, Timestamp = at, Tool = "run_mode", Mode = mode, Model = "m", Agent = "codex_cli_sol", Prompt = "p", RunId = run, Step = 1, Success = true, Response = "외부 답 " + run, Reason = "까닭", ProjectDir = @"F:\outside",
    };
    private static string RunTool(int second, string mode = "review_main") => ChatApp.Tool("mcp__hb-orchestration__run_mode", new JsonObject { ["mode"] = mode }, second);

    [Fact]
    public async Task List_ReadsOnlyWhenAsked_ThenFillsAPageAtATime()
    {
        for (var i = 1; i <= 55; i++) Write(app, Id(i), i <= 3 ? @"F:\b\pm" : @"F:\a\pm", Day.AddMinutes(i), ChatApp.User($"첫 말 {i}", 0), ChatApp.Conductor("답", 1));
        File.AppendAllText(FileOf(app, Id(55)), "{깨진 줄\n");
        File.SetLastWriteTimeUtc(FileOf(app, Id(55)), Day.AddMinutes(55));
        File.WriteAllText(Path.Combine(app.Dir, "projects", "F--outside", "메모.jsonl"), "세션이 아님");
        var sessions = app.Services.GetRequiredService<ClaudeSessionsService>();
        await GetAsync("/Runs?handler=ListJson");
        Assert.Equal(0, sessions.ReadCount); // 켤 때도 다른 탭을 볼 때도 읽지 않는다

        var first = await GetAsync("/Sessions?handler=ListJson");
        Assert.Equal((55, 55, 55, 2), ((int)first["all"]!, (int)first["count"]!, (int)first["unread"]!, (int)first["pages"]!));
        Assert.Equal(Enumerable.Range(6, 50).Reverse().Select(Id), Ids(first)); // 읽기 전에도 줄과 차례가 있다
        Assert.All(Rows(first), r => Assert.Null(r["folder"]));

        var full = await ListAsync();
        var top = Rows(full).First();
        Assert.Equal(("첫 말 55", "pm", @"F:\a\pm", 2, 0, 1), ((string)top["title"]!, (string)top["folder"]!, (string)top["dir"]!, (int)top["messages"]!, (int)top["runs"]!, (int)top["bad"]!));
        Assert.False((bool)top["app"]!);
        Assert.Equal([(@"F:\a\pm", 52), (@"F:\b\pm", 3)], full["folders"]!.AsArray().Select(f => ((string)f!["dir"]!, (int)f["count"]!)));
        Assert.Equal(55, sessions.ReadCount);

        var last = await ListAsync("&p=99");
        Assert.Equal((2, 5), ((int)last["page"]!, Rows(last).Count()));
        Assert.Equal(1, (int)(await ListAsync("&p=-4"))["page"]!);
        var narrowed = await ListAsync("&folder=" + Uri.EscapeDataString(@"f:\B\pm")); // 이름이 같은 다른 폴더는 섞이지 않고, 대소문자는 가리지 않는다
        Assert.Equal([Id(3), Id(2), Id(1)], Ids(narrowed));
        Assert.Equal(55, sessions.ReadCount); // 바뀌지 않은 기록은 다시 읽지 않는다
    }

    [Fact]
    public async Task List_NoSessions_AndNoFolder()
    {
        var none = await GetAsync("/Sessions?handler=ListJson");
        Assert.Equal((0, 0, 1), ((int)none["all"]!, (int)none["unread"]!, (int)none["pages"]!));
        Assert.NotNull(none["error"]);
        Directory.CreateDirectory(Path.Combine(app.Dir, "projects"));
        Assert.Null((await GetAsync("/Sessions?handler=ListJson"))["error"]);
        Assert.Empty((await GetAsync("/Sessions?handler=AgentsJson"))["results"]!.AsArray());
        Assert.Empty((await GetAsync("/Sessions?handler=ContextsJson")).AsArray());
        Assert.Equal(0, (int)await GetAsync("/Sessions?handler=MissingJson"));
    }

    [Fact]
    public async Task Rooms_LinkToTheRoom_UnlessInTrash()
    {
        var room = app.Room("앱의 방", ChatApp.User("안녕", 1));
        var gone = app.Room(null, ChatApp.User("버린 방의 첫 말", 1));
        app.Store.Update(gone.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        var rows = Rows(await ListAsync()).ToDictionary(r => (string)r["id"]!);
        Assert.Equal(("앱의 방", true, room.Id), ((string)rows[room.SessionId]["title"]!, (bool)rows[room.SessionId]["app"]!, (string?)rows[room.SessionId]["room"]));
        Assert.Equal(("버린 방의 첫 말", true, null), ((string)rows[gone.SessionId]["title"]!, (bool)rows[gone.SessionId]["app"]!, (string?)rows[gone.SessionId]["room"]));
        Assert.Equal(room.Id, (string?)(await GetAsync($"/Sessions/{room.SessionId}?handler=DetailJson"))["room"]);
        Assert.Null((await GetAsync($"/Sessions/{gone.SessionId}?handler=DetailJson"))["room"]);
        Assert.Equal(1, (int)(await GetAsync($"/Sessions/{gone.SessionId}?handler=ChatJson"))["total"]!);
    }

    [Fact]
    public async Task Detail_ShowsRunsGuidesAndOddities()
    {
        var (same, changed) = (Path.Combine(app.Dir, "같은 지침.md"), Path.Combine(app.Dir, "바뀐 지침.md"));
        File.WriteAllText(same, "지침 하나\n");
        File.WriteAllText(changed, "새 내용");
        await CallLog.AppendAsync(Call("aa00000001", ChatApp.Base.AddSeconds(11)), Log);
        await CallLog.AppendAsync(Call("aa00000002", ChatApp.Base.AddSeconds(101), "design_main"), Log);
        var file = Write(app, Id(1), @"F:\outside", Day, ChatApp.User("검토해 줘", 0),
            Guides(1, (same, "지침 하나"), (changed, "옛 내용"), (Path.Combine(app.Dir, "없는 지침.md"), "x"), (@"\\server.invalid\share\CLAUDE.md", "x"), (@"\\?\C:\CLAUDE.md", "x")),
            RunTool(10), ChatLines.Result("t10", "runId: aa00000001\n### 1. 답", 20),
            RunTool(100, "design_main"), RunTool(200), ChatLines.Result("t200", "[reason 필요] 까닭을 적어 주세요", 201));
        // 이어 연 세션: 기록 안의 세션 ID가 앞 세션의 것
        File.WriteAllText(file, File.ReadAllText(file).Replace($"\"sessionId\":\"{Id(1)}\"", $"\"sessionId\":\"{Id(9)}\""));
        await ReadAllAsync(app);

        var s = await GetAsync($"/Sessions/{Id(1).ToUpperInvariant()}?handler=DetailJson");
        Assert.Equal((Id(1), "검토해 줘", "outside", "2.1.400", Id(9), 2, 0), ((string)s["id"]!, (string)s["title"]!, (string)s["folder"]!, (string)s["version"]!, (string)s["otherId"]!, (int)s["runCount"]!, (int)s["unread"]!));
        Assert.Equal([("aa00000001", "caa00000001", "확정", true), ("aa00000002", "caa00000002", "추정", false), (null, null, "실행 전 거절", true)],
            s["runs"]!.AsArray().Select(r => ((string?)r!["runId"], (string?)r["callId"], (string)r["link"]!, (bool)r["sure"]!)));
        Assert.Equal([("끝 줄바꿈만 다름", true), ("다름", false), ("파일 없음", (bool?)null), ("견주지 않음", null), ("견주지 않음", null)], s["guides"]![0]!["files"]!.AsArray().Select(f => ((string)f!["state"]!, (bool?)f["same"])));

        var row = Assert.Single(Rows(await ListAsync()));
        Assert.Equal((2, 1, 0), ((int)row["runs"]!, (int)row["estimated"]!, (int)row["contested"]!));

        var chat = await GetAsync($"/Sessions/{Id(1)}?handler=ChatJson");
        var starts = chat["messages"]!.AsArray().Where(m => m!["run"] is not null).Select(m => ((string)m!["run"]!, (bool)m["estimated"]!));
        Assert.Equal([("aa00000001", false), ("aa00000002", true)], starts);
        Assert.Contains(chat["messages"]!.AsArray(), m => (string?)m!["link"] == "/Runs/caa00000001" && ((string)m["html"]!).Contains("외부 답"));
    }

    /// <summary>안 읽은 기록이 같은 실행을 확정할 수 있으므로, 추정으로 이은 것은 다 읽은 뒤에만 보인다.</summary>
    [Fact]
    public async Task Estimates_WaitUntilEverySessionIsRead()
    {
        await CallLog.AppendAsync(Call("bb00000001", ChatApp.Base.AddSeconds(11)), Log);
        Write(app, Id(2), @"F:\outside", Day.AddDays(1), ChatApp.User("짐작한 쪽", 0), RunTool(10));
        Write(app, Id(1), @"F:\outside", Day, ChatApp.User("진짜 부른 쪽", 0), RunTool(10), ChatLines.Result("t10", "runId: bb00000001\n답", 20));
        var sessions = app.Services.GetRequiredService<ClaudeSessionsService>();
        sessions.ReadOne(sessions.Files().Files.Single(f => f.SessionId == Id(2)));

        var release = new TaskCompletionSource();
        var held = Task.Run(() => Scan.InTurnAsync(() => { release.Task.Wait(); return 0; }, default)); // 뒤에서 읽는 일이 나아가지 못하게
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var list = await GetAsync("/Sessions?handler=ListJson");
                var guess = Rows(list).Single(r => (string)r["id"]! == Id(2));
                Assert.Equal((1, 0, 0), ((int)list["unread"]!, (int)guess["runs"]!, (int)guess["estimated"]!));
                var looking = await GetAsync("/Sessions?handler=RunJson&run=bb00000001");
                Assert.Equal((null, 1), ((string?)looking["session"], (int)looking["unread"]!));
            }
        }
        finally { release.SetResult(); }
        await held;
        await ReadAllAsync(app);
        Assert.Equal(Id(1), (string?)(await GetAsync("/Sessions?handler=RunJson&run=bb00000001"))["session"]);
        Assert.Equal("연결 없음", (string)(await GetAsync($"/Sessions/{Id(2)}?handler=DetailJson"))["runs"]![0]!["link"]!);
        Assert.Null((await GetAsync("/Sessions?handler=RunJson&run=bb0000000f"))["session"]);
    }

    /// <summary>다 읽은 뒤에 부른 실행도 찾는다 — 그 세션을 다시 읽는 동안은 아직 찾는 중이다.</summary>
    [Fact]
    public async Task Run_FoundInASessionThatGrew()
    {
        Write(app, Id(1), @"F:\outside", Day, ChatApp.User("말", 0));
        await ReadAllAsync(app);
        await CallLog.AppendAsync(Call("bc00000001", ChatApp.Base.AddSeconds(11)), Log);
        File.AppendAllText(FileOf(app, Id(1)), RunTool(10) + "\n" + ChatLines.Result("t10", "runId: bc00000001\n답", 20) + "\n");
        Scan.Again = TimeSpan.Zero;
        var first = await GetAsync("/Sessions?handler=RunJson&run=bc00000001");
        Assert.Equal((null, 1), ((string?)first["session"], (int)first["unread"]!));
        for (var i = 0; i < 200 && (string?)first["session"] is null; i++)
        {
            await Task.Delay(25);
            first = await GetAsync("/Sessions?handler=RunJson&run=bc00000001");
        }
        Assert.Equal(Id(1), (string?)first["session"]);
    }

    /// <summary>답을 되돌리기 전의 기록은 읽을 수 있고, 어느 방의 것인지 안다. 같은 세션이 두 폴더에 있으면 최근 것 하나만.</summary>
    [Fact]
    public async Task PastSessions_NameTheirRoom_AndCopiesShowOnce()
    {
        var room = app.Room("되돌린 방", ChatApp.User("말", 1));
        Write(app, Id(5), @"F:\outside", Day, ChatApp.User("되돌리기 전", 0));
        app.Store.Update(room.Id, r => r with { PastSessions = [Id(5)] });
        var copy = Directory.CreateDirectory(Path.Combine(app.Dir, "projects", "F--moved")).FullName;
        File.WriteAllText(Path.Combine(copy, Id(5) + ".jsonl"), ChatApp.User("옛 사본", 0) + "\n");
        File.SetLastWriteTimeUtc(Path.Combine(copy, Id(5) + ".jsonl"), Day.AddDays(-1));
        var row = Assert.Single(Rows(await ListAsync()), r => (string)r["id"]! == Id(5));
        Assert.Equal(("되돌리기 전", false, null, room.Id), ((string)row["title"]!, (bool)row["app"]!, (string?)row["room"], (string?)row["pastRoom"]));
        Assert.Equal(room.Id, (string?)(await GetAsync($"/Sessions/{Id(5)}?handler=DetailJson"))["pastRoom"]);
        Assert.Equal(1, (int)(await GetAsync($"/Sessions/{Id(5)}?handler=ChatJson"))["total"]!);
    }

    /// <summary>옛 본문으로 센 말 수가 새 파일의 것으로 남지 않는다.</summary>
    [Fact]
    public async Task Count_CatchesUpAfterReadingAnOldTalk()
    {
        Write(app, Id(1), @"F:\outside", Day, ChatApp.User("말", 0));
        await ListAsync();
        await GetAsync($"/Sessions/{Id(1)}?handler=ChatJson");
        File.AppendAllText(FileOf(app, Id(1)), ChatApp.Conductor("답", 1) + "\n");
        Assert.Equal(1, (int)(await GetAsync($"/Sessions/{Id(1)}?handler=ChatJson"))["total"]!);
        Scan.Again = TimeSpan.Zero;
        var count = 0;
        for (var i = 0; i < 200 && count != 2; i++)
        {
            count = (int)Rows(await ListAsync()).Single()["messages"]!;
            await Task.Delay(25);
        }
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task Chat_PagesBothWays_AndFollowsTheFile()
    {
        await CallLog.AppendAsync(Call("cc00000001", ChatApp.Base.AddSeconds(151)), Log);
        List<string> lines = [.. Enumerable.Range(0, 250).Select(i => i % 2 == 0 ? ChatApp.User($"물음 {i}", i) : ChatApp.Conductor($"답 {i}", i))];
        lines.Insert(150, RunTool(150));
        lines.Insert(151, ChatLines.Result("t150", "runId: cc00000001\n답", 150));
        lines.Add(ChatApp.Conductor("<script>alert(1)</script> [나쁜 링크](javascript:alert(1)) **굵게**", 300));
        Write(app, Id(1), @"F:\outside", Day, [.. lines]);
        var url = $"/Sessions/{Id(1)}?handler=ChatJson";
        (int, int, int) Span(JsonNode c) => ((int)c["from"]!, (int)c["to"]!, (int)c["total"]!);
        int[] Indexes(JsonNode c) => [.. c["messages"]!.AsArray().Select(m => (int)m!["index"]!)];

        var end = await GetAsync(url);
        Assert.Equal((153, 253, 253), Span(end)); // 말 251개 + 실행 시작과 답
        Assert.Equal(Enumerable.Range(153, 100), Indexes(end));
        var html = (string)end["messages"]!.AsArray()[^1]!["html"]!;
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.Contains("<strong>굵게</strong>", html);

        Assert.Equal((53, 253, 253), Span(await GetAsync(url + "&from=53&take=200")));
        Assert.Equal((0, 253, 253), Span(await GetAsync(url + "&from=0&take=2147483647")));
        Assert.Equal((0, 100, 253), Span(await GetAsync(url + "&from=0")));
        Assert.Equal((200, 253, 253), Span(await GetAsync(url + "&from=200")));
        foreach (var odd in new[] { "&from=99999", "&from=-5", "&take=-1", "&from=-2147483648&take=0", "&from=2147483647&take=2147483647" })
            Assert.InRange((await GetAsync(url + odd))["messages"]!.AsArray().Count, 0, 100);
        var run = await GetAsync(url + "&run=cc00000001");
        var (from, _, _) = Span(run);
        Assert.Equal("cc00000001", (string?)run["messages"]!.AsArray().First(m => m!["run"] is not null)!["run"]);
        Assert.InRange((int)run["messages"]!.AsArray().First(m => m!["run"] is not null)!["index"]! - from, 0, 1);

        File.AppendAllText(FileOf(app, Id(1)), ChatApp.User("새로 한 말", 400) + "\n");
        Assert.Equal(253, (int)(await GetAsync(url))["total"]!); // 방금 읽은 기록은 자랐어도 곧바로 다시 읽지 않는다
        Scan.Again = TimeSpan.Zero;
        var grown = await GetAsync(url);
        Assert.Equal(254, (int)grown["total"]!);
        Assert.Contains("새로 한 말", (string)grown["messages"]!.AsArray()[^1]!["html"]!);
    }

    /// <summary>기록 폴더 안의 세션 기록만 열린다.</summary>
    [Fact]
    public async Task OnlySessionFiles_Open()
    {
        Write(app, Id(1), @"F:\outside", Day, ChatApp.User("말", 0));
        File.WriteAllText(Path.Combine(app.Dir, "projects", "F--outside", "비밀.jsonl"), ChatApp.User("새면 안 되는 말", 0) + "\n");
        File.WriteAllText(Path.Combine(app.Dir, "projects", Id(2) + ".jsonl"), ChatApp.User("새면 안 되는 말", 0) + "\n"); // 프로젝트 폴더 밖
        File.WriteAllText(Path.Combine(app.Dir, Id(3) + ".jsonl"), ChatApp.User("새면 안 되는 말", 0) + "\n");
        foreach (var bad in new[] { "비밀", Id(2), Id(3), Id(4), "..%2F" + Id(2), "..%5C" + Id(2), "F--outside%5C" + Id(1), Id(1) + ".jsonl", "*", "%20" })
            foreach (var handler in new[] { "DetailJson", "ChatJson" })
                Assert.True(await CodeAsync($"/Sessions/{bad}?handler={handler}") == HttpStatusCode.NotFound, bad);
        foreach (var bad in new[] { "/Sessions?handler=DetailJson", "/Sessions?handler=AgentJson&key=..%2Fcalls", "/Sessions?handler=AgentJson&key=", "/Sessions?handler=RunJson", "/Sessions?handler=RunJson&run=", "/Sessions?handler=ContextJson", "/Sessions?handler=ContextJson&room=..", "/Sessions?handler=ContextJson&room=000000000000" })
            Assert.True(await CodeAsync(bad) is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, bad);
    }

    [Fact]
    public async Task Agents_ShowWhetherTheResultWasRecorded()
    {
        var now = DateTimeOffset.Now;
        var kept = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"검토 결과의 {i}번째 줄은 스무 글자가 넘게 적는다"));
        Handback(app, Id(1), "a1", "self-reviewer", "기록된 것", kept, now.AddHours(-30));
        Handback(app, Id(1), "a2", "security-reviewer", "기록 안 된 것", "<b>남지 않은 글</b>", now.AddHours(-3));
        Handback(app, Id(1), "a3", "self-reviewer", "방금 넘긴 것", "방금 글", now.AddMinutes(-5));
        Handback(app, Id(1), "a4", "self-reviewer", "오래된 것", "오래된 글", now.AddDays(-60));
        await CallLog.AppendAsync(Call("dd00000001", now.AddHours(-29)) with { OwnReview = kept }, Log);

        var all = await GetAsync("/Sessions?handler=AgentsJson");
        Assert.Equal([("방금 넘긴 것", "None", true), ("기록 안 된 것", "None", false), ("기록된 것", "Exact", false)],
            all["results"]!.AsArray().Select(r => ((string)r!["about"]!, (string)r["link"]!, (bool)r["pending"]!)));
        Assert.Equal(("dd00000001", @"F:\outside"), ((string)all["results"]![2]!["runId"]!, (string)all["results"]![2]!["dir"]!));
        Assert.Equal(4, (int)all["kept"]!);
        Assert.Equal(4, (await GetAsync("/Sessions?handler=AgentsJson&days=0"))["results"]!.AsArray().Count);
        Assert.Single((await GetAsync("/Sessions?handler=AgentsJson&agent=security-reviewer"))["results"]!.AsArray());
        Assert.Equal(2, (await GetAsync("/Sessions?handler=AgentsJson&missing=true"))["results"]!.AsArray().Count);
        Assert.Equal(1, (int)await GetAsync("/Sessions?handler=MissingJson")); // 방금 넘긴 것은 아직 기록하는 중일 수 있다

        var text = await GetAsync("/Sessions?handler=AgentJson&key=" + (string)all["results"]![1]!["key"]!);
        Assert.Equal(("<b>남지 않은 글</b>", "a2", Id(1)), ((string)text["text"]!, (string)text["agentId"]!, (string)text["result"]!["session"]!));
    }

    [Fact]
    public async Task Contexts_ShowWhatFilledTheRoom()
    {
        var used = JsonNode.Parse(ChatApp.Conductor("답", 3))!;
        used["message"]!["model"] = "claude-opus-5-6";
        used["message"]!["usage"] = new JsonObject { ["input_tokens"] = 350_000, ["cache_read_input_tokens"] = 0, ["cache_creation_input_tokens"] = 0, ["output_tokens"] = 100 };
        var room = app.Room("많이 찬 방", ChatApp.User("파일 읽어 줘", 1), ChatApp.Tool("Read", new JsonObject { ["file_path"] = @"F:\outside\큰 파일.cs" }, 2), ChatLines.Result("t2", new string('가', 4000), 2), used.ToJsonString());
        app.Store.Update(room.Id, r => r with { LastRunAt = DateTimeOffset.Now, ContextWindow = 1_000_000 });
        app.Store.Update(app.Room("오래된 방", ChatApp.User("말", 1)).Id, r => r with { LastRunAt = DateTimeOffset.Now.AddDays(-3) });

        var c = Assert.Single((await GetAsync("/Sessions?handler=ContextsJson")).AsArray())!;
        Assert.Equal((room.Id, room.SessionId, "많이 찬 방", true, 367_000L), ((string)c["room"]!, (string)c["session"]!, (string)c["title"]!, (bool)c["heavy"]!, (long)c["limit"]!));
        Assert.All(c["groups"]!.AsArray(), g => Assert.Empty(g!["items"]!.AsArray()));
        var one = await GetAsync("/Sessions?handler=ContextJson&room=" + room.Id);
        Assert.Contains(one["groups"]!.AsArray(), g => (string)g!["kind"]! == "Files" && ((string)g["items"]![0]!["name"]!).Contains("큰 파일.cs"));
    }

    [Fact]
    public async Task UnreadableCallLog_SaysSo()
    {
        await CallLog.AppendAsync(Call("ee00000001", ChatApp.Base), Log);
        using (new FileStream(Log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await CodeAsync("/Sessions?handler=ListJson"));
        Assert.Equal(HttpStatusCode.OK, await CodeAsync("/Sessions?handler=ListJson"));
    }

    /// <summary>떠 있는 서버만 보이고, 죽은 서버가 남긴 파일은 지우지 않는다.</summary>
    [Fact]
    public async Task Servers_ShowOnlyLiveOnes_AndDeleteNothing()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var folder = SessionFiles.FolderFor(Log);
        SessionFiles.Write(folder, new McpServer { Pid = me.Id, StartedAt = me.StartTime, UpdatedAt = DateTimeOffset.Now, ProjectDir = @"F:\outside", Runs = new() { ["review_main"] = 2 } });
        SessionFiles.Write(folder, new McpServer { Pid = 999_999, StartedAt = DateTimeOffset.Now, UpdatedAt = DateTimeOffset.Now, ProjectDir = @"F:\gone" });
        var server = Assert.Single((await GetAsync("/Sessions?handler=ListJson"))["servers"]!.AsArray())!;
        Assert.Equal(("outside", "review_main 2"), ((string)server["folder"]!, (string)server["runs"]!));
        Assert.True(File.Exists(SessionFiles.StatePath(folder, 999_999)));
    }
}
