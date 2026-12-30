using System.Text.RegularExpressions;
using HB.Orchestration.Agents;
using HB.Orchestration.Agents.Providers;
using Microsoft.Extensions.AI;

namespace HB.Orchestration.Tests;

/// <summary>agy -p 공급자: 샌드박스 환경 · 판 대조 · 인자 · 요청 파일 · 자식 환경 · json 결과 · 실패 · 시간 초과 · 남은 요청 파일.</summary>
public sealed class AgyCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agycli_").FullName;
    private readonly string _settings, _exe, _home, _state;

    public AgyCliTests()
    {
        _settings = Path.Combine(_dir, "relay-settings.json");
        File.WriteAllText(_settings, "{}");
        _exe = Path.Combine(_dir, "agy.exe");
        File.WriteAllText(_exe, "");
        _home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        _state = Path.Combine(_dir, "agy.json");
        Passed("1.5.21");
    }

    /// <summary>앱이 적는 카나리 결과 파일 — null이면 통과한 기록을 지운다.</summary>
    private void Passed(string? version) => File.WriteAllText(_state, System.Text.Json.JsonSerializer.Serialize(
        new { enabled = true, telemetryOffAt = DateTimeOffset.Now, verifiedVersion = version, verifiedScheme = version is null ? null : "s", verifiedExe = version is null ? null : _exe }));

    private AgySandbox Box => new(_settings, _dir, _home, _exe, _state, "s");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly ChatMessage[] Ask = [new(ChatRole.User, "첨부\n\n코드를 봐줘")];
    private static readonly ChatOptions Options = new() { Instructions = "너는 리뷰어다." };

    /// <summary>가짜 agy: --version이면 판을, 아니면 그때의 요청 파일을 남기고 answer로 답한다.</summary>
    private sealed class Runner(Func<CliInvocation, CliProcessResult> answer, string version = "1.5.21")
    {
        public readonly List<(CliInvocation Inv, string Request)> Seen = [];
        public int VersionCalls;

        public Task<CliProcessResult> Run(CliInvocation inv, TimeSpan timeout, CancellationToken ct)
        {
            if (inv.Arguments is ["--version"])
            {
                VersionCalls++;
                return Task.FromResult(new CliProcessResult(0, version + "\n", ""));
            }
            var file = Regex.Match(inv.Arguments[2], "request-[0-9a-f]+\\.md").Value;
            Seen.Add((inv, File.ReadAllText(Path.Combine(inv.WorkingDirectory, file))));
            return Task.FromResult(answer(inv));
        }
    }

    private AgyCliChatClient Client(Runner runner, string model = "gemini-4-carbon-high", AgySandbox? box = null) =>
        new(new AgyCliSettings(model, TimeSpan.FromMinutes(1)), () => box ?? Box, runner.Run);

    private static CliProcessResult Ok(string response) =>
        new(0, $$"""{"conversation_id":"c","status":"SUCCESS","response":{{System.Text.Json.JsonSerializer.Serialize(response)}},"num_turns":1}""" + "\n", "");

    [Fact]
    public async Task NoSandboxEnvironment_FailsAtOnce_WithoutRunning()
    {
        var runner = new Runner(_ => Ok("x"));
        var ex = await Assert.ThrowsAsync<CliException>(() => Client(runner, box: Box with { Settings = null }).GetResponseAsync(Ask, Options));
        Assert.False(ex.Retryable);
        Assert.Contains("카나리를 통과했을 때만", ex.Message);
        await Assert.ThrowsAsync<CliException>(() => Client(runner, box: Box with { WorkDir = Path.Combine(_dir, "none") }).GetResponseAsync(Ask, Options));
        await Assert.ThrowsAsync<CliException>(() => Client(runner, box: Box with { Executable = "agy.exe" }).GetResponseAsync(Ask, Options)); // 상대 경로
        Assert.Empty(runner.Seen);
        Assert.Equal(0, runner.VersionCalls);
    }

    /// <summary>전용 폴더를 모르는 옛 앱은 설정 파일을 옛 이름으로 넘겨 여기서는 비어 보이고, 그다음 판은 카나리 결과 파일 자리를 주지 않는다 — 카나리가 아니라 앱을 올리라고 알린다.</summary>
    [Fact]
    public async Task OldAppValues_TellsToUpdateApp()
    {
        var runner = new Runner(_ => Ok("x"));
        Assert.Contains("새 판으로 올리고", await AgyCliChatClient.WhyNotNowAsync(Box with { Settings = null, Home = null, State = null, Scheme = null }, runner.Run, default));
        Assert.Contains("새 판으로 올리세요", await AgyCliChatClient.WhyNotNowAsync(Box with { State = null, Scheme = null }, runner.Run, default));
        Assert.Contains("카나리를 통과했을 때만", await AgyCliChatClient.WhyNotNowAsync(new AgySandbox(null, null, null, null, null, null), runner.Run, default));
        Assert.Equal(0, runner.VersionCalls);
    }

    /// <summary>agy는 --gemini_dir가 절대 경로가 아니면 말없이 ~/.gemini를 쓴다 — 전용 폴더 값이 확실할 때만 띄운다.</summary>
    [Theory]
    [InlineData(null, "전용 폴더를 받지 못했습니다")]
    [InlineData(" ", "전용 폴더를 받지 못했습니다")]
    [InlineData("home", "전용 폴더가 없습니다")]
    [InlineData(@"\home", "전용 폴더가 없습니다")]
    [InlineData("C:home", "전용 폴더가 없습니다")]
    [InlineData("<없는 폴더>", "전용 폴더가 없습니다")]
    public async Task OwnHomeMissingRelativeOrGone_FailsWithReason_WithoutRunning(string? home, string says)
    {
        var runner = new Runner(_ => Ok("x"));
        var box = Box with { Home = home == "<없는 폴더>" ? Path.Combine(_dir, "none") : home };
        Assert.Contains(says, await AgyCliChatClient.WhyNotNowAsync(box, runner.Run, default));
        var ex = await Assert.ThrowsAsync<CliException>(() => Client(runner, box: box).GetResponseAsync(Ask, Options));
        Assert.Contains(says, ex.Message);
        Assert.False(ex.Retryable);
        Assert.Empty(runner.Seen);
        Assert.Equal(0, runner.VersionCalls);
        Assert.Empty(Directory.GetFiles(_dir, "request-*.md"));
    }

    [Fact]
    public async Task VersionDiffersFromCanaryVersion_Refuses()
    {
        var runner = new Runner(_ => Ok("x"), version: "1.5.22");
        var ex = await Assert.ThrowsAsync<CliException>(() => Client(runner).GetResponseAsync(Ask, Options));
        Assert.Contains("1.5.22", ex.Message);
        Assert.Contains("카나리", ex.Message);
        Assert.Empty(runner.Seen);
        // 접두만 같은 판도 다르다
        await Assert.ThrowsAsync<CliException>(() => Client(new Runner(_ => Ok("x"), version: "1.5.2")).GetResponseAsync(Ask, Options));
    }

    [Fact]
    public async Task WhyNotNow_SameReasonsAsCall_WithoutSendingRequest()
    {
        var runner = new Runner(_ => Ok("x"));
        var box = Box;
        Assert.Null(await AgyCliChatClient.WhyNotNowAsync(box, runner.Run, default));
        Assert.Contains("카나리를 통과했을 때만", await AgyCliChatClient.WhyNotNowAsync(box with { Settings = null }, runner.Run, default));
        Assert.Contains("실행 파일이 없습니다", await AgyCliChatClient.WhyNotNowAsync(box with { WorkDir = Path.Combine(_dir, "none") }, runner.Run, default));
        Passed("1.5.20");
        Assert.Contains("1.5.20과 다릅니다", await AgyCliChatClient.WhyNotNowAsync(box, runner.Run, default));
        Assert.Empty(runner.Seen);
    }

    /// <summary>서버가 떠 있는 사이 카나리를 새로 통과하면 같은 값으로도 다음 부름부터 돈다 — 떨어지면 다음 부름부터 막는다.</summary>
    [Fact]
    public async Task CanaryResultChangesWhileRunning_NextCallFollows()
    {
        var runner = new Runner(_ => Ok("x"), version: "1.5.22");
        var client = Client(runner);
        await Assert.ThrowsAsync<CliException>(() => client.GetResponseAsync(Ask, Options));
        Passed("1.5.22");
        Assert.Equal("x", (await client.GetResponseAsync(Ask, Options)).Text);
        Passed(null);
        Assert.Contains("통과한 기록이 없습니다", (await Assert.ThrowsAsync<CliException>(() => client.GetResponseAsync(Ask, Options))).Message);
        Assert.Single(runner.Seen);
    }

    [Theory]
    [InlineData("Sequential")]
    [InlineData("Concurrent")]
    public async Task Mode_LaterStepNotUsableNow_RefusedBeforeFirstStep(string flow)
    {
        var modes = """
            { "Roles": { "R": { "Prompt": "역할 R" } },
              "Modes": { "mix": { "Flow": "FLOW", "Steps": [ { "Role": "R", "Agent": "a1" }, { "Role": "R", "Agent": "a2" } ] } } }
            """.Replace("FLOW", flow);
        using var h = new Fakes.ModeRunnerHarness(modes, withFallbackAgent: true) { FallbackNotNow = "[agy-cli] 꺼져 있음" };

        var result = await h.Run("mix");

        Assert.Contains("[모드 'mix'] R@a2", result);
        Assert.Contains("[agy-cli] 꺼져 있음", result);
        Assert.Equal(0, h.Client.Calls); // 앞 단계도 부르지 않는다
        Assert.Empty(h.Records());

        h.FallbackNotNow = null;
        await h.Run("mix");
        Assert.Equal(1, h.Client.Calls);
        Assert.Equal(1, h.FallbackClient.Calls);
    }

    [Fact]
    public async Task Runs_GivenExeWithSandbox_PromptInFile_ReturnsResponse_DeletesFile()
    {
        var runner = new Runner(_ => Ok("## 지적\n없음"));
        var response = await Client(runner).GetResponseAsync(Ask, Options);

        Assert.Equal("## 지적\n없음", response.Text);
        Assert.Equal(1, runner.VersionCalls);
        var (inv, request) = Assert.Single(runner.Seen);
        Assert.Equal(_exe, inv.Executable); // HB_Chat이 카나리로 확인한 실행 파일
        Assert.Equal(_dir, inv.WorkingDirectory);
        Assert.Equal([$"--gemini_dir={_home}", "-p"], inv.Arguments.Take(2)); // 사용자의 ~/.gemini가 아니라 전용 폴더
        Assert.Matches("^파일 읽기 도구로 request-[0-9a-f]{32}\\.md부터 읽고, 거기 적힌 대로 해줘\\. 그 파일을 읽기 전에는 다른 도구를 쓰지 마\\.$", inv.Arguments[2]);
        Assert.Contains("--sandbox", inv.Arguments);
        Assert.Equal(_settings, inv.Arguments[inv.Arguments.ToList().IndexOf("--settings") + 1]);
        Assert.Equal("json", inv.Arguments[inv.Arguments.ToList().IndexOf("--output-format") + 1]);
        Assert.DoesNotContain("--dangerously-skip-permissions", inv.Arguments);
        Assert.Equal("gemini-4-carbon-high", inv.Arguments[inv.Arguments.ToList().IndexOf("--model") + 1]); // 모델은 늘 고정 (agy 기본값을 따르지 않음)
        Assert.StartsWith("# 지시\n\n너는 리뷰어다.\n\n# 요청\n\n첨부\n\n코드를 봐줘", request);
        Assert.Contains("셸 · 터미널 명령은 쓰지 않는다", request);
        Assert.Empty(Directory.GetFiles(_dir, "request-*.md"));
    }

    [Fact]
    public void ChildEnvironment_RemovesKeysTokensAndSandboxVariables()
    {
        var env = AgyCliChatClient.ChildEnvironment(["GEMINI_API_KEY", "OPENAI_API_KEY", "HB_REVIEWER_API_KEY", "GITHUB_TOKEN", "MY_SECRET", "HB_AGY_SETTINGS", "PATH", "USERPROFILE"]);
        foreach (var removed in new[] { "GEMINI_API_KEY", "OPENAI_API_KEY", "HB_REVIEWER_API_KEY", "GITHUB_TOKEN", "MY_SECRET", "HB_AGY_SETTINGS", "GOOGLE_APPLICATION_CREDENTIALS" })
            Assert.True(env.ContainsKey(removed) && env[removed] is null, removed);
        Assert.False(env.ContainsKey("PATH"));
        Assert.False(env.ContainsKey("USERPROFILE"));
    }

    [Fact]
    public async Task ChildEnvironment_IsPassedToAgy()
    {
        var runner = new Runner(_ => Ok("x"));
        await Client(runner).GetResponseAsync(Ask, Options);
        Assert.True(runner.Seen.Single().Inv.Environment.ContainsKey("GOOGLE_APPLICATION_CREDENTIALS"));
    }

    [Fact]
    public void RemoveStale_DeletesOnlyOldRequestFiles()
    {
        var old = Path.Combine(_dir, "request-old.md");
        var fresh = Path.Combine(_dir, "request-new.md");
        var other = Path.Combine(_dir, "keep.md");
        foreach (var f in new[] { old, fresh, other }) File.WriteAllText(f, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddHours(-1));
        AgyCliChatClient.RemoveStale(_dir, TimeSpan.FromMinutes(15));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Model_IsAgentModel()
    {
        var runner = new Runner(_ => Ok("x"));
        await Client(runner, model: "gemini-4-neon-high").GetResponseAsync(Ask, Options);
        var args = runner.Seen.Single().Inv.Arguments.ToList();
        Assert.Equal("gemini-4-neon-high", args[args.IndexOf("--model") + 1]);
    }

    [Fact]
    public async Task EmptyResponse_ReportsDeniedTools()
    {
        var runner = new Runner(_ => new(0, """
            jetski: no output produced
            {"status":"SUCCESS","response":"","denied_actions":[{"action":"command","display_name":"Bash"}]}
            """, ""));
        var ex = await Assert.ThrowsAsync<CliException>(() => Client(runner).GetResponseAsync(Ask, Options));
        Assert.Contains("거부된 도구: Bash", ex.Message);
        Assert.Empty(Directory.GetFiles(_dir, "request-*.md"));
    }

    [Fact]
    public async Task NotJson_OrFailedStatus_Fails()
    {
        var bad = await Assert.ThrowsAsync<CliException>(() => Client(new Runner(_ => new(2, "", "flag needs an argument: -p"))).GetResponseAsync(Ask, Options));
        Assert.Contains("flag needs an argument", bad.Message);
        var failed = await Assert.ThrowsAsync<CliException>(() =>
            Client(new Runner(_ => new(1, """{"status":"ERROR","response":""}""", "quota"))).GetResponseAsync(Ask, Options));
        Assert.Contains("ERROR", failed.Message);
    }

    [Fact]
    public async Task Timeout_IsNotRetried_StartFailure_SaysAgy()
    {
        Task<CliProcessResult> Throwing(CliInvocation inv, Exception ex) =>
            inv.Arguments is ["--version"] ? Task.FromResult(new CliProcessResult(0, "1.5.21", "")) : throw ex;
        var timeout = new AgyCliChatClient(new AgyCliSettings("antigravity", TimeSpan.FromMinutes(1)), () => Box,
            (inv, _, _) => Throwing(inv, new TimeoutException()));
        var ex = await Assert.ThrowsAsync<CliException>(() => timeout.GetResponseAsync(Ask, Options));
        Assert.Equal(ErrorKind.Timeout, ex.Kind);
        Assert.False(ex.Retryable);
        Assert.Empty(Directory.GetFiles(_dir, "request-*.md"));

        var start = new AgyCliChatClient(new AgyCliSettings("antigravity", TimeSpan.FromMinutes(1)), () => Box,
            (inv, _, _) => Throwing(inv, new CliException("'x'를 실행하지 못했습니다 (없음). CLI 설치 · 제공사 ExecutablePath를 확인하세요.", null, false)));
        var failed = await Assert.ThrowsAsync<CliException>(() => start.GetResponseAsync(Ask, Options));
        Assert.StartsWith("[agy-cli]", failed.Message);
    }

    [Fact]
    public async Task ImagesAndAssistantMessages_Refused()
    {
        var runner = new Runner(_ => Ok("x"));
        await Assert.ThrowsAsync<CliException>(() => Client(runner).GetResponseAsync(
            [new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1 }, "image/png")])], Options));
        await Assert.ThrowsAsync<CliException>(() => Client(runner).GetResponseAsync(
            [new ChatMessage(ChatRole.User, "a"), new ChatMessage(ChatRole.Assistant, "b")], Options));
        Assert.Empty(runner.Seen);
    }
}
