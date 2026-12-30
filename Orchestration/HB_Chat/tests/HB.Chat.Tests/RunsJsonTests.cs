using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HB.Orchestration.Shared;

namespace HB.Chat.Tests;

/// <summary>"기록" 화면이 받는 것: 실행 목록 · 호출 상세 · 판정.</summary>
public sealed class RunsJsonTests(ChatApp app) : IClassFixture<ChatApp>, IDisposable
{
    private readonly HttpClient _client = new() { BaseAddress = app.BaseAddress };
    private string Log => Path.Combine(app.Dir, "calls.jsonl");
    private string Ws => Path.Combine(app.Dir, "ws");

    public void Dispose() => _client.Dispose();

    private static CallRecord Call(string id, string mode, string run, TimeSpan ago) => new()
    {
        Id = id, Timestamp = DateTimeOffset.Now - ago, Tool = mode, Model = "m", Agent = "codex_cli_sol", Provider = "codex", Prompt = "보낸 글", RunId = run, Step = 1,
        Success = true, Response = "답 " + id, Reason = "까닭 " + id, ElapsedMs = 2000, InputTokens = 100, CachedInputTokens = 40, OutputTokens = 10,
    };

    private async Task AddAsync(params CallRecord[] calls)
    {
        foreach (var c in calls) await CallLog.AppendAsync(c, Log);
    }

    private async Task<JsonNode> GetAsync(string url)
    {
        using var got = await _client.GetAsync(url);
        var text = await got.Content.ReadAsStringAsync();
        Assert.True(got.IsSuccessStatusCode, $"{url}: {got.StatusCode} {text}");
        Assert.Equal("no-store", got.Headers.CacheControl?.ToString());
        return JsonNode.Parse(text)!;
    }

    private async Task AssertMissing(string url)
    {
        using var got = await _client.GetAsync(url);
        Assert.True(got.StatusCode == HttpStatusCode.NotFound, $"{url}: {got.StatusCode}");
    }

    private Task<JsonNode> ListAsync(string query) => GetAsync("/Runs?handler=ListJson&" + query);
    private static IEnumerable<string> Runs(JsonNode list) => list["runs"]!.AsArray().Select(r => (string)r!["runId"]!);

    [Fact]
    public async Task List_FiltersAndCounts()
    {
        var day = TimeSpan.FromDays(1);
        await AddAsync(
            Call("lm-old", "list_main", "bb00000003", 20 * day),
            Call("lm-mid", "list_main", "bb00000002", 3 * day) with { Provider = "agy", Response = "여기에만 있는 낱말" },
            Call("lm-new-1", "list_main", "bb00000001", TimeSpan.FromMinutes(9)),
            Call("lm-new-2a", "list_main", "bb00000001", TimeSpan.FromMinutes(8)) with { Step = 2, Attempt = 1, Success = false, ErrorKind = "Refused", Error = "안 됨", InputTokens = null, CachedInputTokens = null, OutputTokens = null },
            Call("lm-new-2b", "list_main", "bb00000001", TimeSpan.FromMinutes(7)) with { Step = 2, Attempt = 2, Warnings = ["조심"] });
        File.AppendAllText(Log, "{깨진 줄\n");

        var week = await ListAsync("mode=list_main");
        Assert.Equal(["bb00000001", "bb00000002"], Runs(week));
        Assert.Equal(2, (int)week["count"]!);
        var run = week["runs"]![0]!;
        Assert.Equal(("list_main", "까닭 lm-new-1"), ((string)run["mode"]!, (string)run["text"]!));
        Assert.Equal([("lm-new-1", true, null, 0), ("lm-new-2a", false, 2, 0), ("lm-new-2b", true, 2, 1)],
            run["steps"]!.AsArray().Select(s => ((string)s!["id"]!, (bool)s["ok"]!, (int?)s["attempts"], (int)s["warnings"]!)));
        Assert.Equal("Refused: 안 됨", (string)run["steps"]![1]!["problem"]!);
        var totals = week["totals"]!;
        Assert.Equal((4, 1, 300L, 30L, 0.4), ((int)totals["calls"]!, (int)totals["failures"]!, (long)totals["in"]!, (long)totals["out"]!, (double)totals["cacheRate"]!));
        var days = week["days"]!.AsArray();
        Assert.InRange(days.Count, 4, 5); // 기록이 없는 날도 빈 칸으로 (자정 무렵이면 하루 더)
        Assert.Equal([110, 0], days.Take(2).Select(d => (long)d!["tokens"]!));

        Assert.Equal(["bb00000001"], Runs(await ListAsync("mode=list_main&days=1")));
        Assert.Empty((await ListAsync("mode=list_main&days=1&provider=agy"))["runs"]!.AsArray());
        Assert.Equal(["bb00000002"], Runs(await ListAsync("mode=list_main&provider=agy")));
        Assert.Equal(["bb00000002"], Runs(await ListAsync("days=0&q=" + Uri.EscapeDataString(" 여기에만 있는 "))));
        Assert.Equal(["bb00000003"], Runs(await ListAsync("days=0&run=BB00000003")));
        var one = await ListAsync("mode=list_main&days=0&take=1");
        Assert.Equal((3, 1), ((int)one["count"]!, one["runs"]!.AsArray().Count));
        var failed = await ListAsync("mode=list_main&fail=true");
        Assert.Equal(("lm-new-2a", 2), ((string)failed["runs"]![0]!["steps"]![0]!["id"]!, (int)failed["runs"]![0]!["steps"]![0]!["attempts"]!)); // 거른 뒤에도 몇 번째 시도인지
        Assert.Contains("list_main", failed["modes"]!.AsArray().Select(m => (string)m!)); // 고를 것은 거르기 전 전체에서
        Assert.Empty((await ListAsync("mode=" + Uri.EscapeDataString("없는 모드")))["runs"]!.AsArray());

        await AddAsync(Call("lm-now", "list_main", "bb00000004", TimeSpan.Zero));
        Assert.Equal("bb00000004", Runs(await ListAsync("mode=list_main")).First());
    }

    [Fact]
    public async Task Call_ShowsRecordAndOpensOnlyWhatItNames()
    {
        Directory.CreateDirectory(Path.Combine(Ws, "src"));
        File.WriteAllText(Path.Combine(Ws, "src", "a.cs"), "하나\r\n둘\r\n셋\r\n");
        File.WriteAllText(Path.Combine(Ws, "src", "옆.cs"), "안 보낸 파일");
        app.McpContext("""{"DenyPatterns":["*.house"]}""");
        foreach (var secret in new[] { ".env", "appsettings.local.json", "key.house" }) File.WriteAllText(Path.Combine(Ws, secret), "KEY=SECRET"); // .mcp.json은 시험 앱이 이미 둔다
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        File.WriteAllBytes(Path.Combine(Ws, "shot.png"), png);
        var folder = Path.Combine(app.Dir, "blobs");
        Directory.CreateDirectory(folder);
        var (rules, other) = (Encoding.UTF8.GetBytes("지침 원문"), Encoding.UTF8.GetBytes("다른 기록의 원문"));
        Assert.Null(BlobStore.TryStore(folder, BlobStore.Sha256Hex(rules), rules));
        Assert.Null(BlobStore.TryStore(folder, BlobStore.Sha256Hex(other), other));
        var prompt = string.Concat(Enumerable.Repeat("아주 긴 요청 ", 600));
        await AddAsync(CallLog.WithPromptBlob(Call("cd-1", "call_main", "cc00000001", TimeSpan.FromMinutes(5)) with
        {
            Role = "Reviewer", Prompt = prompt, ProjectDir = Ws, Response = "**굵게** <script>x</script>", OwnReview = "먼저 본 것",
            Context = ["src/a.cs:2-3", ".env", "src/없음.cs"], Files = ["src/a.cs", ".mcp.json", "appsettings.local.json", "key.house", @"\\pc.invalid\share\a.cs", "a\0b.cs"], Images = [$"shot.png (1x1, {png.Length}B, sha256:{Convert.ToHexStringLower(SHA256.HashData(png))[..12]})", "none.png"],
            Provenance = new CallProvenance { InstructionsSha256 = BlobStore.Sha256Hex(rules), InstructionsBytes = rules.Length, BlobFolder = folder },
        }, folder, out _), Call("cd-2", "call_main", "cc00000001", TimeSpan.FromMinutes(4)) with { Step = 2, Success = false, ErrorKind = "Timeout", Error = "답 없음", InputTokens = null, OutputTokens = null });
        VerdictLog.Append([new VerdictRecord { Id = "v1", Timestamp = DateTimeOffset.Now, RunId = "cc00000001", FindingKey = "k", Steps = [1], Summary = "요약", Verdict = Verdicts.Adopted }], VerdictLog.PathFor(Log));

        var c = await GetAsync("/Runs/cd-1?handler=CallJson");
        Assert.Equal(("call_main", "Reviewer", "ws", "까닭 cd-1"), ((string)c["mode"]!, (string)c["role"]!, (string)c["project"]!, (string)c["reason"]!));
        Assert.Contains("<strong>굵게</strong>", (string)c["html"]!);
        Assert.DoesNotContain("<script", (string)c["html"]!);
        Assert.Contains("먼저 본 것", (string)c["ownReviewHtml"]!);
        Assert.Equal(["cd-1", "cd-2"], c["steps"]!.AsArray().Select(s => (string)s!["id"]!));
        Assert.Equal(["요약"], c["verdicts"]!.AsArray().Select(v => (string)v!["summary"]!));
        Assert.Equal([("context", 0, true), ("context", 1, false), ("context", 2, false), ("files", 0, true), ("files", 1, false), ("files", 2, false), ("files", 3, false), ("files", 4, false), ("files", 5, false)],
            c["files"]!.AsArray().Select(f => ((string)f!["kind"]!, (int)f["index"]!, f["why"] is null)));
        Assert.Equal([(true, true), (false, false)], c["images"]!.AsArray().Select(i => ((bool)i!["same"]!, (bool)i["shown"]!)));
        Assert.DoesNotContain("아주 긴 요청", c.ToJsonString()); // 큰 글은 펼칠 때만

        Assert.Equal(prompt, (string)(await GetAsync("/Runs/cd-1?handler=Prompt"))!);
        Assert.Equal("**굵게** <script>x</script>", (string)(await GetAsync("/Runs/cd-1?handler=Answer"))!);
        Assert.Equal("지침 원문", (string)(await GetAsync("/Runs/cd-1?handler=Source&sha=" + BlobStore.Sha256Hex(rules)))!);
        var file = await GetAsync("/Runs/cd-1?handler=FileJson&kind=context&i=0");
        Assert.Equal(("하나\n둘\n셋\n", 2, 3, false), ((string)file["text"]!, (int)file["start"]!, (int)file["end"]!, (bool)file["cut"]!));
        using (var image = await _client.GetAsync("/Runs/cd-1?handler=Image&i=0"))
        {
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
            Assert.Equal(png, await image.Content.ReadAsByteArrayAsync());
        }
        foreach (var bad in new[]
        {
            "cd-1?handler=FileJson&kind=files&i=1", "cd-1?handler=FileJson&kind=files&i=2", "cd-1?handler=FileJson&kind=files&i=3", "cd-1?handler=FileJson&kind=files&i=4", "cd-1?handler=FileJson&kind=files&i=5",
            "cd-1?handler=FileJson&kind=context&i=1", "cd-1?handler=FileJson&kind=context&i=2", "cd-1?handler=FileJson&kind=context&i=9", "cd-1?handler=FileJson&kind=images&i=0", "cd-1?handler=FileJson&kind=../src&i=0",
            "cd-1?handler=Image&i=1", "cd-1?handler=Image&i=-1", "cd-1?handler=Source&sha=" + BlobStore.Sha256Hex(other), "cd-1?handler=Source&sha=../../calls.jsonl", "cd-2?handler=Source&sha=" + BlobStore.Sha256Hex(rules),
            "none?handler=CallJson", "none?handler=Prompt", "none?handler=Answer", "none?handler=Image&i=0", "none?handler=FileJson&kind=context&i=0",
        })
            await AssertMissing("/Runs/" + bad);

        var cut = await GetAsync("/Runs/cd-2?handler=CallJson");
        Assert.Equal((false, "Timeout", "답 없음"), ((bool)cut["ok"]!, (string)cut["errorKind"]!, (string)cut["error"]!));
        Assert.NotNull(cut["estimate"]); // 끊긴 호출은 어림한 수라고 밝힌다

        // Rider로 열기도 화면에 보이는 파일만
        using var client = new AppClient(app);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/Runs/cd-1?handler=Launch", ("kind", "context"), ("i", "0"))).Code);
        Assert.True(app.Opened.TryDequeue(out var opened));
        Assert.Equal(new Launcher.Call(app.Rider!, $"--line 2 \"{Path.Combine(Ws, "src", "a.cs")}\""), opened);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/Runs/cd-1?handler=Launch", ("kind", "files"), ("i", "1"))).Code);
        Assert.Empty(app.Opened);

        // 막을 이름을 더 적어 둔 설정을 읽지 못하면 아무 파일도 열지 않는다
        foreach (var broken in new[] { null, "{깨진" })
        {
            app.McpContext(broken);
            Assert.All((await GetAsync("/Runs/cd-1?handler=CallJson"))["files"]!.AsArray(), f => Assert.Contains("MCP 서버 설정", (string)f!["why"]!));
            await AssertMissing("/Runs/cd-1?handler=FileJson&kind=context&i=0");
            await AssertMissing("/Runs/cd-1?handler=Image&i=0");
        }
    }

    /// <summary>다른 프로그램이 판정 파일을 잡고 있으면 까닭을 준다 — 판정이 없다고 하지 않는다.</summary>
    [Fact]
    public async Task VerdictsLocked_SaysSo()
    {
        await AddAsync(Call("lk-1", "locked_main", "ab00000001", TimeSpan.FromMinutes(1)));
        var file = VerdictLog.PathFor(Log);
        VerdictLog.Append([new VerdictRecord { Id = "lk", Timestamp = DateTimeOffset.Now, RunId = "ab00000001", FindingKey = "k", Steps = [1], Summary = "요약", Verdict = Verdicts.Adopted }], file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            foreach (var url in new[] { "/Runs?handler=ListJson", "/Runs/lk-1?handler=CallJson", "/Verdicts?handler=VerdictsJson" })
            {
                using var got = await _client.GetAsync(url);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, got.StatusCode);
                Assert.Contains("읽지 못했어요", await got.Content.ReadAsStringAsync());
            }
        Assert.Single((await GetAsync("/Runs/lk-1?handler=CallJson"))["verdicts"]!.AsArray());
    }

    [Fact]
    public async Task Verdicts_CountRatesAndUnjudged()
    {
        await AddAsync(Call("vd-1", "verdict_main", "dd00000001", TimeSpan.FromDays(400)), Call("vd-2", "verdict_main", "dd00000002", TimeSpan.FromDays(400)));
        VerdictRecord Verdict(string key, string verdict, int[] steps) => new() { Id = key, Timestamp = DateTimeOffset.Now, RunId = "dd00000001", FindingKey = key, Steps = steps, Summary = key, Verdict = verdict };
        VerdictLog.Append([Verdict("vk1", Verdicts.Adopted, [1]), Verdict("vk2", Verdicts.Rejected, [1]), Verdict("vk3", Verdicts.Partial, [])], VerdictLog.PathFor(Log));

        var all = await GetAsync("/Verdicts?handler=VerdictsJson&days=0");
        var role = Assert.Single(all["roles"]!.AsArray(), r => ((string)r!["key"]!).StartsWith("verdict_main"))!;
        Assert.Equal((1, 1, 0.5, 1), ((int)role["adopted"]!, (int)role["rejected"]!, (double)role["rate"]!, (int)role["missed"]!));
        var alone = all["recent"]!.AsArray().Single(v => (string)v!["key"]! == "vk3")!;
        Assert.Equal((null, "부분 채택", "vd-1"), ((string?)alone["who"], (string)alone["label"]!, (string)alone["callId"]!));
        Assert.Contains("dd00000002", all["unjudged"]!.AsArray().Select(u => (string)u!["runId"]!));
        Assert.DoesNotContain("vk1", (await GetAsync("/Verdicts?handler=VerdictsJson"))["recent"]!.AsArray().Select(v => (string)v!["key"]!)); // 기본은 30일 안에 시작한 실행만
    }

    /// <summary>기록이 하나도 없는 PC(새로 깐 회사 PC)에서도 빈 화면으로 열린다.</summary>
    [Fact]
    public async Task NoRecordsYet_IsEmpty()
    {
        using var fresh = new ChatApp();
        using var client = new HttpClient { BaseAddress = fresh.BaseAddress };
        var list = JsonNode.Parse(await client.GetStringAsync("/Runs?handler=ListJson"))!;
        Assert.Equal((0, 0, 0L), ((int)list["count"]!, (int)list["totals"]!["calls"]!, (long)list["today"]!["in"]!));
        var verdicts = JsonNode.Parse(await client.GetStringAsync("/Verdicts?handler=VerdictsJson"))!;
        Assert.Equal((null, 0), ((double?)verdicts["rate"], (int)verdicts["judgedRuns"]!));
    }
}
