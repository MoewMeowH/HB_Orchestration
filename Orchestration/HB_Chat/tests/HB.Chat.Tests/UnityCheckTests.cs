using System.Diagnostics;
using HB.Chat;

namespace HB.Chat.Tests;

/// <summary>Unity CLI 답 읽기 (<see cref="UnityCheck"/>). JSON은 Unity CLI 1.4.0 · 6000.3.23f1에서 받은 모양 그대로.</summary>
public sealed class UnityCheckTests
{
    private const string Project = @"F:\AI\Unity\ForAI";

    internal const string Ready = """
        {"success":true,"command":"status","data":{"count":1,"instances":[{"port":7800,"projectPath":"F:\\AI\\Unity\\ForAI","version":"6000.3.23f1","pid":54484,"state":"ready","role":"main","instanceName":"Main Editor"}],"total":1},"errors":[],"warnings":[]}
        """;
    internal const string None = """
        {"success":false,"command":"status","data":{"count":0,"instances":[],"items":[],"total":0},"errors":[{"code":"STATUS_NO_INSTANCES","message":"Pipeline 패키지가 설치된 Unity Editor 인스턴스를 찾을 수 없습니다."}],"warnings":[]}
        """;
    private const string Pending = """
        {"success":false,"command":"status","data":{"count":0,"instances":[]},"errors":[{"code":"STATUS_PIPELINE_LOAD_PENDING","message":"아직 Pipeline 서버가 실행되고 있지 않습니다."}],"warnings":[]}
        """;
    private const string Starting = """
        {"success":false,"command":"status","data":{"count":1,"instances":[{"port":7800,"pid":54484,"state":"starting"}]},"errors":[{"code":"STATUS_NOT_READY","message":"메인 스레드가 아직 준비되지 않았습니다"}],"warnings":[]}
        """;
    private const string Safe = """
        {"success":false,"command":"status","data":{"count":1,"instances":[{"pid":46160,"state":"unreachable","safeMode":{"compileErrors":[{"file":"Assets\\HbProbe\\HbProbe.cs","line":6,"column":33,"code":"CS0029","message":"Cannot implicitly convert type 'int' to 'string'"}]}}]},"errors":[{"code":"STATUS_SAFE_MODE","message":"세이프 모드이며"}],"warnings":[]}
        """;
    private const string SafePrompt = """
        {"success":false,"command":"status","data":{"count":1,"instances":[{"pid":46160,"state":"starting","blockedBy":{"reason":"dialog","dialogs":[{"title":"Enter Safe Mode?"}]}}]},"errors":[{"code":"STATUS_BLOCKED_BY_DIALOG_SAFE_MODE","message":"프롬프트에서 멈췄습니다"}],"warnings":[]}
        """;
    private const string OtherDialog = """
        {"success":false,"command":"status","data":{"count":1,"instances":[{"pid":46160,"state":"starting","blockedBy":{"reason":"dialog","dialogs":[{"title":"Save?"}]}}]},"errors":[{"code":"STATUS_BLOCKED_BY_DIALOG","message":"대화상자에서 멈췄습니다"}],"warnings":[]}
        """;
    internal const string Stopped = """{"status":"ready","compiling":false,"domainReloadInProgress":false,"codeLoadCount":4,"autoRefresh":"enabled","playMode":"stopped","runInBackground":false}""";
    internal const string Playing = """{"status":"playing","compiling":false,"domainReloadInProgress":false,"codeLoadCount":3,"autoRefresh":"enabled","playMode":"playing","frameCount":283}""";
    private const string NotRunning = """
        {"success":false,"command":"recompile","data":null,"errors":[{"code":"EDITOR_NOT_RUNNING","message":"Pipeline 인스턴스를 찾을 수 없습니다."}],"warnings":[]}
        """;
    /// <summary>고친 뒤의 답 — compilationFailed는 고치기 전 값이 남는다.</summary>
    internal const string Fixed = """
        {"success":true,"command":"recompile","data":{"status":"completed","compiling":false,"failed":false,"compilationFailed":true,"errors":[],"warnings":[],"summary":{"errors":0,"warnings":0}},"errors":[],"warnings":[]}
        """;
    private const string UpToDate = """
        {"success":true,"command":"recompile","data":{"status":"up_to_date","compiling":false,"failed":false,"compilationFailed":null,"errors":[],"warnings":[]},"errors":[],"warnings":[]}
        """;
    private const string StillBroken = """
        {"success":false,"command":"recompile","data":null,"errors":[{"code":"COMMAND_FAILED","message":"Pipeline server returned 400 Bad Request: Command Execution Failed. Scripts still have compile errors; nothing was recompiled. Read them with the console get command."}],"warnings":[]}
        """;

    internal static string Broken(int count) => $$"""
        {"success":false,"command":"recompile","data":{"status":"completed","compiling":false,"failed":true,"compilationFailed":true,"errors":[{{string.Join(",", Enumerable.Range(1, count).Select(i =>
            $$"""{"type":"compile-error","raw":"Assets\\HbProbe\\HbProbe.cs({{i}},33): error CS0029: Cannot implicitly convert type 'int' to 'string'","file":"Assets\\HbProbe\\HbProbe.cs","line":{{i}},"column":33,"code":"CS0029","message":"Cannot implicitly convert type 'int' to 'string'"}"""))}}],"warnings":[]},"errors":[{"code":"CS0029","message":"x"}],"warnings":[]}
        """;

    private static string ConsoleStatus(int errors, bool failed = true) =>
        $$$"""{"entries":[],"cursor":303,"counts":{"error":303,"warn":0,"log":0},"groundTruth":{"ageMs":36,"compilationFailed":{{{(failed ? "true" : "false")}}},"compiling":false,"consoleErrors":{{{errors}}},"consoleWarnings":0,"consoleLogs":0,"seeded":true}}""";

    /// <summary>console get은 --tail만큼 끝에서 준다 — 앞쪽에 고쳐진 옛 오류가 남아 있다.</summary>
    private static string ConsoleGet(IReadOnlyList<string> messages, int tail)
    {
        var entries = messages.TakeLast(tail).Select((m, i) => $$"""{"seq":{{i}},"level":"error","logType":"Error","message":{{System.Text.Json.JsonSerializer.Serialize(m)}},"stackTrace":"","seeded":false}""");
        return $$$"""{"entries":[{{{string.Join(",", entries)}}}],"cursor":303,"counts":{"error":303},"groundTruth":{"compilationFailed":true,"consoleErrors":1}}""";
    }

    /// <summary>명령마다 정한 답을 차례로 — 마지막 답은 되풀이한다.</summary>
    private sealed class Cli
    {
        private readonly Dictionary<string, Queue<string>> _answers = [];
        public readonly List<string> Calls = [];

        public Cli Answer(string command, params string[] outputs)
        {
            _answers[command] = new(outputs);
            return this;
        }

        public Func<IReadOnlyList<string>, string>? Get;

        public Task<AgyProcessResult> Run(AgyCall call, TimeSpan limit, CancellationToken ct)
        {
            var args = call.Arguments;
            Assert.Equal(Project, args[args.ToList().IndexOf("--project-path") + 1]);
            var command = args[0] != "command" ? args[0] : string.Join(' ', args.SkipWhile(a => a != "json").Skip(1).TakeWhile(a => !a.StartsWith("--")));
            Calls.Add(command);
            if (command == "console get" && Get is not null) return Task.FromResult(new AgyProcessResult(0, Get(args), ""));
            var left = _answers[command];
            return Task.FromResult(new AgyProcessResult(0, left.Count > 1 ? left.Dequeue() : left.Peek(), "경고: 표준 오류는 읽지 않는다"));
        }
    }

    private static UnityCheck Check(Cli cli) => new() { Run = cli.Run, Poll = TimeSpan.FromMilliseconds(5), StartLimit = TimeSpan.FromMilliseconds(400) };

    private static Task<UnityResult> Look(Cli cli, Action? working = null) => Check(cli).LookAsync("unity.exe", Project, Go(working ?? (() => { })), CancellationToken.None);

    private static Func<bool, bool> Go(Action working) => compile =>
    {
        if (compile) working();
        return true;
    };

    [Fact]
    public async Task Clean_IgnoresTheStaleFlag()
    {
        foreach (var answer in new[] { Fixed, UpToDate })
        {
            var cli = new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", answer);
            var working = 0;
            Assert.Equal(UnityState.Clean, (await Look(cli, () => working++)).State);
            Assert.Equal(["status", "editor status", "recompile"], cli.Calls);
            Assert.Equal(1, working);
        }
    }

    [Fact]
    public async Task Errors_AreShortened_AndCounted()
    {
        var result = await Look(new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", Broken(300)));
        Assert.Equal((UnityState.Errors, 300, UnityCheck.MaxErrors), (result.State, result.Total, result.Errors.Count));
        Assert.Equal(@"Assets\HbProbe\HbProbe.cs:1 CS0029: Cannot implicitly convert type 'int' to 'string'", result.Errors[0]);
        Assert.Equal(1, (await Look(new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", Broken(1)))).Total);

        // 긴 글 · 줄바꿈 · 보이지 않는 글자 (#error에 사용자 글이 들어간다)
        var odd = Broken(1).Replace("Cannot implicitly convert type 'int' to 'string'", "a\\nb\\u202e" + new string('x', 900));
        var one = Assert.Single((await Look(new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", odd))).Errors);
        Assert.StartsWith(@"Assets\HbProbe\HbProbe.cs:1 CS0029: a bxxx", one);
        Assert.Equal(UnityCheck.MaxErrorChars + 1, one.Length);
    }

    /// <summary>고치지 않고 다시 확인하면 recompile은 목록 없이 실패한다 — 콘솔에서 지금 오류만 읽는다.</summary>
    [Fact]
    public async Task ErrorsLeft_ReadsOnlyTheNewestFromTheConsole()
    {
        string[] log = [.. Enumerable.Range(1, 302).Select(i => $@"Assets\HbProbe\HbMany.cs({i},28): error CS0029: old"),
            "NullReferenceException: 게임이 낸 오류", @"Assets\HbProbe\HbProbe.cs(6,33): error CS0029: Cannot implicitly convert type 'int' to 'string'"];
        var cli = new Cli { Get = args => ConsoleGet(log, int.Parse(args[args.ToList().IndexOf("--tail") + 1])) }
            .Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", StillBroken).Answer("console status", ConsoleStatus(2));
        var result = await Look(cli);
        Assert.Equal((UnityState.Errors, 1), (result.State, result.Total));
        Assert.Equal(@"Assets\HbProbe\HbProbe.cs:6 CS0029: Cannot implicitly convert type 'int' to 'string'", Assert.Single(result.Errors));

        // 콘솔을 비웠거나 컴파일 오류가 아닌 다른 실패면 오류 없음으로 읽지 않는다
        cli.Answer("console status", ConsoleStatus(0));
        Assert.Equal(UnityState.Failed, (await Look(cli)).State);
        cli.Answer("console status", ConsoleStatus(2, failed: false));
        Assert.Equal(UnityState.Failed, (await Look(cli)).State);
    }

    [Fact]
    public async Task Closed_AndStarting()
    {
        var working = 0;
        Assert.Equal(UnityState.Off, (await Look(new Cli().Answer("status", None), () => working++)).State);

        var cli = new Cli().Answer("status", Pending, Starting, Ready).Answer("editor status", Stopped).Answer("recompile", Fixed);
        Assert.Equal(UnityState.Clean, (await Look(cli)).State);
        Assert.Equal(3, cli.Calls.Count(c => c == "status"));

        foreach (var stuck in new[] { Pending, Starting })
            Assert.Equal(UnityState.Starting, (await Look(new Cli().Answer("status", stuck), () => working++)).State);
        Assert.Equal(0, working);
    }

    /// <summary>다시 올리는 사이에 부르면 "켜져 있지 않다"고 한다 — 처음부터 다시 본다.</summary>
    [Fact]
    public async Task Reloading_LooksAgain()
    {
        var cli = new Cli().Answer("status", Ready, Pending, Ready).Answer("editor status", NotRunning, Stopped).Answer("recompile", NotRunning, Fixed);
        Assert.Equal(UnityState.Clean, (await Look(cli)).State);
        cli = new Cli().Answer("status", Ready, None).Answer("editor status", NotRunning);
        Assert.Equal(UnityState.Off, (await Look(cli)).State);
    }

    /// <summary>컴파일이 기다리는 시간보다 오래 걸려도, 그 뒤 스크립트를 다시 올리는 것을 새로 기다린다.</summary>
    [Fact]
    public async Task SlowCompile_StillWaitsForTheReload()
    {
        var cli = new Cli().Answer("status", Ready, Pending, Ready).Answer("editor status", Stopped).Answer("recompile", NotRunning, UpToDate);
        var check = new UnityCheck { Run = cli.Run, Poll = TimeSpan.FromMilliseconds(5), StartLimit = TimeSpan.FromMilliseconds(300) };
        var result = await check.LookAsync("unity.exe", Project, compile =>
        {
            if (compile && !cli.Calls.Contains("recompile")) Thread.Sleep(400);
            return true;
        }, CancellationToken.None);
        Assert.Equal(UnityState.Clean, result.State);

        // 끝내 다시 붙지 않으면 그만둔다
        cli = new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", NotRunning);
        Assert.Equal(UnityState.Starting, (await Look(cli)).State);
    }

    /// <summary>그만두라고 하면 컴파일을 시키지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToldToStop_DoesNotCompile(bool atCompile)
    {
        var cli = new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", Fixed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(cli).LookAsync("unity.exe", Project, compile => compile != atCompile, CancellationToken.None));
        Assert.DoesNotContain("recompile", cli.Calls);
        Assert.Equal(atCompile, cli.Calls.Count > 0);
    }

    [Fact]
    public async Task SafeMode()
    {
        var result = await Look(new Cli().Answer("status", Safe));
        Assert.Equal((UnityState.SafeMode, 1), (result.State, result.Total));
        Assert.Equal(@"Assets\HbProbe\HbProbe.cs:6 CS0029: Cannot implicitly convert type 'int' to 'string'", Assert.Single(result.Errors));
        Assert.Equal(UnityState.SafeModePrompt, (await Look(new Cli().Answer("status", SafePrompt))).State);
        var other = await Look(new Cli().Answer("status", OtherDialog));
        Assert.Equal((UnityState.Failed, "대화상자에서 멈췄습니다"), (other.State, other.Why));
    }

    /// <summary>플레이 중이거나 플레이 중인지 모르면 다시 컴파일하지 않는다.</summary>
    [Fact]
    public async Task Playing_IsLeftAlone()
    {
        var cli = new Cli().Answer("status", Ready).Answer("editor status", Playing);
        Assert.Equal(UnityState.Playing, (await Look(cli)).State);
        cli.Answer("editor status", """{"status":"ready"}""");
        Assert.Equal(UnityState.Failed, (await Look(cli)).State);
        cli.Answer("editor status", """{"playMode":"paused"}""");
        Assert.Equal(UnityState.Playing, (await Look(cli)).State);
        Assert.DoesNotContain("recompile", cli.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unity: 알 수 없는 명령")]
    [InlineData("{\"success\":")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"success\":true,\"data\":[],\"errors\":{}}")]
    public async Task Unreadable_IsNeverClean(string output)
    {
        Assert.Contains((await Look(new Cli().Answer("status", output))).State, new[] { UnityState.Failed, UnityState.Starting });
        Assert.Equal(UnityState.Failed, (await Look(new Cli().Answer("status", Ready).Answer("editor status", output))).State);
        Assert.Equal(UnityState.Failed, (await Look(new Cli().Answer("status", Ready).Answer("editor status", Stopped).Answer("recompile", output))).State);
    }

    [Fact]
    public async Task NoExecutable_Fails()
    {
        var result = await new UnityCheck().LookAsync(Path.Combine(Path.GetTempPath(), "no-such-unity.exe"), Project, _ => true, CancellationToken.None);
        Assert.Equal(UnityState.Failed, result.State);
    }

    /// <summary>멈춘 CLI는 시간이 지나면 끝내고 프로세스를 남기지 않는다. 앱을 끌 때도.</summary>
    [Fact]
    public async Task Hang_IsKilled()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.GetTempFileName();
        try
        {
            AgyRunner hang = (_, limit, ct) => AgyRelay.RunProcessAsync(
                new("powershell.exe", ["-NoProfile", "-Command", $"[IO.File]::WriteAllText('{file}', $PID); Start-Sleep 120"], Path.GetTempPath()), limit, ct);
            async Task Dead()
            {
                var pid = int.Parse(File.ReadAllText(file));
                for (var i = 0; i < 100 && Process.GetProcesses().Any(p => p.Id == pid); i++) await Task.Delay(50);
                Assert.DoesNotContain(Process.GetProcesses(), p => p.Id == pid);
                File.WriteAllText(file, "");
            }
            for (var limit = 4; limit <= 32 && new FileInfo(file).Length == 0; limit *= 2) // PC가 바쁘면 PowerShell이 늦게 떠서 번호를 못 적는다 — 적을 때까지 늘린다
            {
                var result = await new UnityCheck { Run = hang, AskLimit = TimeSpan.FromSeconds(limit) }.LookAsync("unity.exe", Project, _ => true, CancellationToken.None);
                Assert.Equal((UnityState.Failed, $"Unity CLI가 {limit}초 안에 답하지 않았어요"), (result.State, result.Why));
            }
            await Dead();

            using var stop = new CancellationTokenSource();
            var look = new UnityCheck { Run = hang, AskLimit = TimeSpan.FromSeconds(60) }.LookAsync("unity.exe", Project, _ => true, stop.Token);
            for (var i = 0; i < 1200 && !look.IsCompleted && new FileInfo(file).Length == 0; i++) await Task.Delay(50);
            Assert.False(look.IsCompleted);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => look);
            await Dead();
        }
        finally { File.Delete(file); }
    }
}

/// <summary>확인을 켜고 끄는 설정 (<see cref="UnityCheckStore"/>).</summary>
public sealed class UnityCheckStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "hbchat-unity-" + Guid.NewGuid().ToString("N") + ".json");
    public void Dispose() => File.Delete(_path);

    [Fact]
    public void OnByDefault_AndRemembered()
    {
        Assert.True(new UnityCheckStore(_path).On);
        Assert.False(File.Exists(_path));
        Assert.Null(new UnityCheckStore(_path).Set(false));
        Assert.False(new UnityCheckStore(_path).On);
        Assert.Null(new UnityCheckStore(_path).Set(true));
        Assert.True(new UnityCheckStore(_path).On);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("""{"version":99,"on":true}""")]
    public void Broken_IsOff_AndNotOverwritten(string text)
    {
        File.WriteAllText(_path, text);
        var store = new UnityCheckStore(_path);
        Assert.False(store.On);
        Assert.NotNull(store.LoadError);
        Assert.NotNull(store.Set(true));
        Assert.False(store.On);
        Assert.Equal(text, File.ReadAllText(_path));
    }
}
