using System.Threading.Channels;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>Unity 컴파일 확인: 연결한 프로젝트의 .cs를 고친 답 뒤에 방이 쉬면 확인해 줄로 보인다. 진짜 claude 대신 TestData/fake-claude.ps1, Unity CLI는 가짜 답.</summary>
public sealed class RoomUnityTests : IDisposable
{
    private const string Code = @"edit game\Assets\A.cs=1";
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-unity-").FullName;
    private readonly ChatOptions _options;
    private readonly RoomStore _store;
    private readonly RoomHub _hub;
    private readonly Room _room;

    private string _editor = UnityCheckTests.Stopped, _status = UnityCheckTests.Ready, _compiled = UnityCheckTests.Broken(3);
    /// <summary>있으면 컴파일이 이것을 기다린다.</summary>
    private volatile TaskCompletionSource? _hold;
    private int _looks, _compiles;
    private volatile bool _stopped;

    public RoomUnityTests()
    {
        foreach (var folder in new[] { @"ws\game\Assets", @"ws\game2\Assets", @"projects\F--ws", "data" }) Directory.CreateDirectory(Path.Combine(_dir, folder));
        File.WriteAllText(Path.Combine(_dir, "ws", ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        File.WriteAllText(Path.Combine(_dir, "unity.exe"), "");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"), ClaudeProjectsDir = Path.Combine(_dir, "projects"), UnityCliPath = Path.Combine(_dir, "unity.exe"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws") },
            UnityProjects = new(StringComparer.OrdinalIgnoreCase) { ["game"] = Path.Combine(_dir, "ws", "game"), ["other"] = Path.Combine(_dir, "ws", "game2") },
            UnityCheck = new UnityCheckStore(Path.Combine(_dir, "data", "unity-check.json")),
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _room = _store.Create("ws", PermissionLevel.Command, "opus", null);
        _store.Update(_room.Id, r => r with { UnityProject = "game" });
        string Script(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);
        ProcessSpec Fake(string script, string cwd, params string[] args) => new("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script(script), .. args], cwd);
        string Transcript(string session) => Path.Combine(_dir, "projects", "F--ws", session + ".jsonl");
        _hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Queues = new RoomQueues(() => Path.Combine(_dir, "data")),
            ProcessFactory = (_, spec, workspace) => Fake("fake-claude.ps1", workspace, spec.SessionId, Path.Combine(_dir, "tasks"), Transcript(spec.SessionId)),
            RewindFactory = (room, workspace) => Fake("fake-rewind.ps1", workspace, room.SessionId, _dir, Transcript(room.SessionId)),
            Unity = new UnityCheck { Run = RunAsync, Poll = TimeSpan.FromMilliseconds(5), StartLimit = TimeSpan.FromMilliseconds(100) },
        };
    }

    public void Dispose()
    {
        _hub.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task<AgyProcessResult> RunAsync(AgyCall call, TimeSpan limit, CancellationToken ct)
    {
        Assert.Contains(_options.UnityProjects["game"], call.Arguments);
        if (call.Arguments[0] == "status") Interlocked.Increment(ref _looks);
        if (call.Arguments[0] != "recompile") return new(0, call.Arguments[0] == "status" ? _status : _editor, "");
        Interlocked.Increment(ref _compiles);
        try { if (_hold is { } hold) await hold.Task.WaitAsync(ct); }
        catch (OperationCanceledException) { _stopped = true; throw; }
        return new(0, _compiled, "");
    }

    private Room Now => _store.Get(_room.Id)!;
    private UnityLine? Line => _hub.UnityLineOf(Now);

    private static async Task Until(Func<bool> ready, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!ready())
        {
            Assert.True(DateTime.UtcNow < until, what);
            await Task.Delay(20);
        }
    }

    private static async Task<LiveEvent> Next(Channel<LiveEvent> ch, string kind)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
            if (ev.Kind == kind) return ev;
        throw new InvalidOperationException("알림이 끝남");
    }

    /// <summary>말을 보내고 방이 쉴 때까지.</summary>
    private async Task<LiveEvent> Say(string text)
    {
        var ch = _hub.Subscribe(_room.Id);
        Assert.Null(_hub.Send(_room.Id, text));
        var end = await Next(ch, "end");
        await Next(ch, "idle");
        _hub.Unsubscribe(_room.Id, ch);
        return end;
    }

    private Task Settled(UnityState state) => Until(() => Line?.Result.State == state, $"{state} 줄이 나오지 않음 (지금 {Line?.Result.State})");

    /// <summary>확인을 시작했다면 벌써 불렸을 만큼 기다려도 부르지 않는다.</summary>
    private async Task NoLook(int looks = 0)
    {
        await Task.Delay(200);
        Assert.Equal((looks, null), (_looks, Line));
    }

    private async Task<UnityLine> Broken()
    {
        await Say(Code);
        await Settled(UnityState.Errors);
        return Line!;
    }

    // ---- 언제 ----

    /// <summary>설정 파일에는 경로를 어떻게 적어도 된다. 고친 파일은 늘 '\\'로 온다.</summary>
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "\\")]
    public async Task ProjectPath_InAnyForm_Checks(bool slashes, string tail)
    {
        var path = _options.UnityProjects["game"];
        _options.UnityProjects["game"] = (slashes ? path.Replace('\\', '/') : path) + tail;

        await Say(Code);

        await Until(() => _looks > 0, "확인하지 않음");
    }

    [Fact]
    public async Task CodeEdit_ChecksOnce_AfterTheAnswer()
    {
        _hold = new();
        await Say(Code);
        await Settled(UnityState.Checking);
        Assert.False(_hub.IsBusy(_room.Id)); // 확인이 방을 붙잡지 않는다
        _hold.SetResult();
        await Settled(UnityState.Errors);
        Assert.Equal(("game", 3, 1), (Line!.Project, Line.Result.Total, _compiles));
        Assert.Equal("Unity 컴파일 오류 3개", RoomHub.UnityText(Line));

        // 새 말을 보내면 줄이 없어지고, 코드를 안 고친 답이면 다시 보지 않는다
        await Say("say 1");
        await NoLook(looks: 1);

        _compiled = UnityCheckTests.Fixed;
        await Say(Code);
        await Settled(UnityState.Clean);
    }

    [Theory]
    [InlineData("say 1")]
    [InlineData("edit")]
    [InlineData(@"edit game\Assets\A.txt=1 game\Assets\A.cs.meta=1")]
    [InlineData(@"edit Outside.cs=1")]
    [InlineData(@"edit game2\Assets\A.cs=1")]
    public async Task OtherAnswers_DoNotCheck(string text)
    {
        await Say(text);
        await NoLook();
    }

    [Theory]
    [InlineData("off")]
    [InlineData("none")]
    [InlineData("gone")]
    [InlineData("read")]
    [InlineData("cli")]
    public async Task NotSetUp_DoesNotCheck(string how)
    {
        if (how == "off") Assert.Null(_options.UnityCheck!.Set(false));
        if (how == "none") _store.Update(_room.Id, r => r with { UnityProject = null });
        if (how == "gone") _store.Update(_room.Id, r => r with { UnityProject = "지운 것" });
        if (how == "read") _store.Update(_room.Id, r => r with { Level = PermissionLevel.Read });
        if (how == "cli") File.Delete(_options.UnityCliPath!);
        await Say(Code);
        await NoLook();
        if (how != "off") return;
        Assert.Null(_options.UnityCheck!.Set(true));
        await Say("say 1"); // 꺼 두었을 때 고친 것은 나중에 보지 않는다
        await NoLook();
        await Say(Code);
        await Settled(UnityState.Errors);
    }

    /// <summary>중지한 답의 코드는 다음에 잘 끝난 답 뒤에 본다.</summary>
    [Fact]
    public async Task Stopped_WaitsForTheNextGoodAnswer()
    {
        var ch = _hub.Subscribe(_room.Id);
        Assert.Null(_hub.Send(_room.Id, @"edit game\Assets\A.cs=1 sleep"));
        await Next(ch, "tool");
        _hub.Stop(_room.Id);
        Assert.False((await Next(ch, "end")).Ok);
        await Until(() => !_hub.IsBusy(_room.Id), "방이 풀리지 않음");
        await NoLook();
        await Say("say 1");
        await Settled(UnityState.Errors);
    }

    /// <summary>기다리는 말이 있으면 그 답까지 끝난 뒤 한 번.</summary>
    [Fact]
    public async Task QueuedMessages_FinishFirst()
    {
        var ch = _hub.Subscribe(_room.Id);
        Assert.Null(_hub.Send(_room.Id, Code));
        Assert.Null(_hub.Send(_room.Id, "say 1"));
        await Next(ch, "end");
        Assert.Equal(0, _looks);
        await Next(ch, "end");
        await Settled(UnityState.Errors);
        Assert.Equal(1, _compiles);
    }

    // ---- 버리기 ----

    /// <summary>확인하는 사이 새 말이 가면 앞 결과는 버리고, 그 답 뒤에 다시 본다.</summary>
    [Fact]
    public async Task NewMessage_DropsTheOldResult()
    {
        var first = _hold = new();
        await Say(Code);
        await Settled(UnityState.Checking);
        _hold = new();
        await Say("say 1");
        await Until(() => _compiles == 2, "다시 확인하지 않음");
        first.SetResult();
        await Task.Delay(200);
        Assert.Equal(UnityState.Checking, Line?.Result.State);
        _hold!.SetResult();
        await Settled(UnityState.Errors);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("trash")]
    [InlineData("connect")]
    [InlineData("undo")]
    public async Task Changed_DropsTheResult(string how)
    {
        _hold = new();
        await Say(Code);
        await Settled(UnityState.Checking);
        if (how == "stop") _hub.Stop(_room.Id);
        if (how == "trash") _store.Update(_room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        if (how == "connect") _store.Update(_room.Id, r => r with { UnityProject = "other" });
        if (how == "undo")
        {
            var plan = (await _hub.PreviewUndoAsync(_room.Id)).Value!;
            await Until(() => !_hub.IsBusy(_room.Id), "방이 풀리지 않음");
            Assert.Equal(UnityState.Checking, Line?.Result.State); // 미리보기만으로는 그대로
            Assert.Null((await _hub.UndoAsync(_room.Id, plan.Ask, files: true)).Error);
            await Until(() => !_hub.IsBusy(_room.Id), "방이 풀리지 않음");
        }
        _hold.SetResult();
        await Task.Delay(200);
        Assert.Equal(1, _compiles);
        if (how == "trash") _store.Update(_room.Id, r => r with { DeletedAt = null });
        if (how == "connect") _store.Update(_room.Id, r => r with { UnityProject = "game" });
        Assert.Null(Line);
    }

    [Fact]
    public async Task AppExit_StopsTheCheck()
    {
        _hold = new();
        await Say(Code);
        await Settled(UnityState.Checking);
        _hub.Dispose();
        await Until(() => _stopped, "확인이 끝나지 않음");
    }

    // ---- 줄 ----

    /// <summary>꺼져 있으면 저절로 볼 때는 말하지 않고, 다시 확인을 눌렀을 때는 말한다.</summary>
    [Fact]
    public async Task ClosedEditor_IsQuietUnlessAsked()
    {
        var line = await Broken();
        _status = UnityCheckTests.None;
        Assert.Null(_hub.RecheckUnity(_room.Id, line.Id));
        await Settled(UnityState.Off);
        Assert.Equal("Unity 에디터가 꺼져 있거나 Pipeline 패키지가 없어요", RoomHub.UnityText(Line!));

        var looks = _looks;
        await Say(Code);
        await Until(() => _looks > looks, "확인하지 않음");
        await NoLook(looks: looks + 1);
    }

    [Fact]
    public async Task Playing_IsSaid_AndCanBeCheckedAgain()
    {
        _editor = UnityCheckTests.Playing;
        await Say(Code);
        await Settled(UnityState.Playing);
        Assert.Equal(0, _compiles);
        var line = Line!;
        Assert.False(RoomHub.CanFixUnity(line));
        Assert.NotNull(_hub.FixUnity(_room.Id, line.Id));

        (_editor, _compiled) = (UnityCheckTests.Stopped, UnityCheckTests.Fixed);
        Assert.Null(_hub.RecheckUnity(_room.Id, line.Id));
        await Settled(UnityState.Clean);
        Assert.NotNull(_hub.RecheckUnity(_room.Id, line.Id)); // 낡은 줄
    }

    [Fact]
    public async Task Fix_SendsTheErrorsOnce()
    {
        _compiled = UnityCheckTests.Broken(25);
        var line = await Broken();
        Assert.NotNull(_hub.FixUnity(_room.Id, "0000000000"));
        var ch = _hub.Subscribe(_room.Id);
        Assert.Null(_hub.FixUnity(_room.Id, line.Id));
        Assert.NotNull(_hub.FixUnity(_room.Id, line.Id));
        Assert.Null(Line);
        var sent = (await Next(ch, "start")).Prompt!;
        await Next(ch, "idle");
        Assert.StartsWith("[Unity 컴파일 오류]\n\n열려 있는 Unity 에디터에서 컴파일 오류가 25개 나왔어요. 원인을 찾아 고쳐 주세요. 아래는 컴파일러가 낸 글이에요 (앞 20개).\n\n> Assets\\HbProbe\\HbProbe.cs:1 CS0029: ", sent);
        Assert.Equal(20, sent.Split('\n').Count(l => l.StartsWith("> ")));
        Assert.Equal("Unity 컴파일 오류", RoomRelay.Speaker(sent));
        await NoLook(looks: 1);
    }

    [Fact]
    public async Task Dismiss_And_BusyRoom()
    {
        var line = await Broken();
        Assert.Null(_hub.DismissUnity(_room.Id, line.Id));
        Assert.Null(Line);
        Assert.NotNull(_hub.DismissUnity(_room.Id, line.Id));

        _hold = new();
        await Say(Code);
        await Settled(UnityState.Checking);
        Assert.NotNull(_hub.DismissUnity(_room.Id, Line!.Id)); // 확인하는 중에는 단추가 없다
        _hold.SetResult();
        await Settled(UnityState.Errors);
        line = Line!;
        var ch = _hub.Subscribe(_room.Id);
        Assert.Null(_hub.Send(_room.Id, "say 1"));
        Assert.NotNull(_hub.FixUnity(_room.Id, line.Id));
        Assert.NotNull(_hub.RecheckUnity(_room.Id, line.Id));
        await Next(ch, "idle");
    }
}
