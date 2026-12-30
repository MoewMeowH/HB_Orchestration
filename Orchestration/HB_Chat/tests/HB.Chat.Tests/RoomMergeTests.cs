using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>작업방 합치기: 진짜 git 저장소와 워크트리에서 조건 · 시험 결과 · 도중에 바뀐 것. 시험 스크립트는 결과 한 줄만 찍는 가짜.</summary>
public sealed class RoomMergeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-merge-").FullName;
    private readonly string _repo;
    private readonly string _gate;
    private readonly ChatOptions _options;
    private readonly RoomStore _store;
    private readonly RoomHub _hub;
    private readonly WorktreeService _worktrees;
    private readonly WorktreeOverlay _overlay;
    private readonly Room _lead;
    private Func<Task>? _whileTesting;

    public RoomMergeTests()
    {
        _repo = TestGit.Init(Path.Combine(_dir, "ws"));
        TestGit.Run(_repo, "symbolic-ref", "HEAD", "refs/heads/main");
        TestGit.Run(_repo, "config", "user.name", "t");
        TestGit.Run(_repo, "config", "user.email", "t@t");
        Write(_repo, "a.txt", "a\n");
        Write(_repo, "b.txt", "b\n");
        Write(_repo, ".claude/scripts/commit_gate.py", "");
        Write(_repo, ".mcp.json", """{"mcpServers":{"hb-orchestration":{"type":"http","url":"http://localhost:1/mcp"}}}""");
        Commit(_repo, "first");
        _gate = Path.Combine(_dir, "gate.py");
        Gate("""{"state": "passed", "detail": "", "suites": ["묶음"]}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"), WorktreeRoot = Path.Combine(_dir, "trees"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = _repo },
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _overlay = new WorktreeOverlay(_options.DataFolder);
        _worktrees = new WorktreeService(_store, Options.Create(_options), new WorktreeStateStore(_options.DataFolder), _overlay, new WorktreeGit(), new GitChanges());
        _hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Queues = Queues,
            ProcessFactory = (_, spec, workspace) => new ProcessSpec("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude.ps1"), spec.SessionId, Path.Combine(_dir, "tasks"), Path.Combine(_dir, "projects", "p", spec.SessionId + ".jsonl")], workspace),
        };
        _lead = _store.Create("ws", PermissionLevel.App, "opus", "총괄");
        Assert.Null(_hub.SetProject(_lead.Id, true));
        _store.Update(_lead.Id, r => r with { WakeOff = true }); // 결과는 하위 방의 보고로 본다 (전하기는 RoomRelayTests)
    }

    public void Dispose()
    {
        _hub.Dispose();
        TestGit.Delete(_dir);
    }

    private static void Write(string root, string file, string text)
    {
        var path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Commit(string root, string message)
    {
        TestGit.Run(root, "add", "-A");
        TestGit.Run(root, "commit", "-q", "-m", message);
    }

    private static string Git(string root, params string[] args) => TestGit.Output(root, args).Trim();

    private RoomQueues Queues => new(() => _options.DataFolder);

    /// <summary>그 방에 말을 보내고 답이 끝나 쉴 때까지.</summary>
    private async Task Say(Room room, string text)
    {
        Assert.Null(_hub.Send(room.Id, text));
        for (var i = 0; i < 600 && _hub.IsBusy(room.Id); i++) await Task.Delay(50);
        Assert.False(_hub.IsBusy(room.Id));
        Assert.True(_store.Get(room.Id)!.LastError is null, _store.Get(room.Id)!.LastError);
    }

    private void Gate(string line) => File.WriteAllText(_gate, $"print({System.Text.Json.JsonSerializer.Serialize(line)})\n");

    private RoomMerge Merge() => new(_store, _hub, Options.Create(_options), _worktrees, _overlay, new WorktreeGit(), _gate);

    /// <summary>시험 대신 도중에 끼어드는 것만 하고 통과시킨다.</summary>
    private RoomMerge MergeWhile() => new(_store, _hub, Options.Create(_options), _worktrees, _overlay, new WorktreeGit(), _gate)
    {
        Test = async (_, _, _, _) => { if (_whileTesting is { } act) await act(); return (null, "묶음 통과"); },
    };

    /// <summary>파일 하나를 고쳐 커밋하고 '끝'을 보고한 작업방.</summary>
    private async Task<Room> Worker(string file = "b.txt", string text = "b2\n")
    {
        var (room, error) = await _worktrees.CreateRoomAsync("ws", PermissionLevel.App, "opus", "일", "medium", codex: false, r => r with { IsSub = true, Lead = _lead.Id });
        Assert.True(room is not null, error);
        Write(room!.Worktree!.Root, file, text);
        Commit(room.Worktree.Root, "work");
        Assert.Null(_hub.SaveReport(room.Id, RoomReportKind.Done, "다 함"));
        return _store.Get(room.Id)!;
    }

    private async Task<RoomReport> Result(RoomMerge merge, Room room)
    {
        Assert.StartsWith("시작함", await merge.StartAsync(_lead.Id, room.Id));
        for (var i = 0; i < 600 && _store.Get(room.Id)!.Merging; i++) await Task.Delay(50);
        for (var i = 0; i < 100 && _store.Get(room.Id)!.Report!.Id == room.Report!.Id; i++) await Task.Delay(50);
        return _store.Get(room.Id)!.Report!;
    }

    [Fact]
    public async Task Passed_MovesMain_KeepsOtherWork()
    {
        var room = await Worker();
        Write(_repo, "a.txt", "main\n");
        Commit(_repo, "main work");
        var before = Git(_repo, "rev-parse", "HEAD");
        Write(_repo, "a.txt", "커밋 안 한 것\n"); // 겹치지 않는 변경은 그대로 남는다
        var report = await Result(Merge(), room);
        Assert.Equal((RoomReportKind.Merged, null), (report.Kind, report.DeliveredAt));
        Assert.Contains("묶음 통과", report.Text);
        Assert.Equal($"{before} {Git(room.Worktree!.Root, "rev-parse", "HEAD")}", Git(_repo, "log", "-1", "--format=%P"));
        Assert.Equal(("b2\n", "커밋 안 한 것\n", "main"), (File.ReadAllText(Path.Combine(_repo, "b.txt")).ReplaceLineEndings("\n"), File.ReadAllText(Path.Combine(_repo, "a.txt")), Git(_repo, "show", "HEAD:a.txt")));

        // 새 보고 없이는 다시 부르지 못하고, 다시 '끝'을 보고해도 더 합칠 것이 없다
        Assert.Contains("'끝'이 아닙니다", await Merge().StartAsync(_lead.Id, room.Id));
        Assert.Null(_hub.SaveReport(room.Id, RoomReportKind.Done, "또"));
        Assert.Contains("합칠 커밋이 없습니다", await Merge().StartAsync(_lead.Id, room.Id));
    }

    [Theory]
    [InlineData("""{"state": "failed", "detail": "묶음: 떨어진 줄", "suites": ["묶음"]}""", "떨어진 줄")]
    [InlineData("""{"state": "refused", "detail": "시험 설정이 없는 저장소", "suites": []}""", "시험 설정이 없는 저장소")]
    [InlineData("망가진 출력", "망가진 출력")]
    public async Task NotPassed_LeavesMain(string line, string why)
    {
        Gate(line);
        var room = await Worker();
        var before = Git(_repo, "rev-parse", "HEAD");
        var report = await Result(Merge(), room);
        Assert.Equal((RoomReportKind.NotMerged, before), (report.Kind, Git(_repo, "rev-parse", "HEAD")));
        Assert.Contains(why, report.Text);
        // 고친 뒤 새 보고 없이도 다시 부를 수 있다
        Gate("""{"state": "passed", "detail": "", "suites": []}""");
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), _store.Get(room.Id)!)).Kind);
    }

    /// <summary>한 가지씩 어긋나게 하면 시작하지 않는다.</summary>
    [Fact]
    public async Task Mismatch_DoesNotStart()
    {
        var room = await Worker();
        var tree = room.Worktree!.Root;
        void Set(Func<Room, Room> change) => _store.Update(room.Id, change);
        (string Name, Action Break, Action Fix, string Why)[] table =
        [
            ("막힘 보고", () => Set(r => r with { Report = r.Report! with { Kind = RoomReportKind.Blocked } }), () => Set(r => r with { Report = room.Report }), "'끝'이 아닙니다"),
            ("보고 없음", () => Set(r => r with { Report = null }), () => Set(r => r with { Report = room.Report }), "'끝'이 아닙니다"),
            ("보고 뒤 온 말이 실패", () => Set(r => r with { LastError = "한도" }), () => Set(r => r with { LastError = null }), "끝까지 가지 못했습니다: 한도"),
            ("앱이 꺼져 끊김", () => Set(r => r with { Cut = new("c", CutReason.App, DateTimeOffset.Now) }), () => Set(r => r with { Cut = null }), "끝까지 가지 못했습니다"),
            ("사용자가 중지함", () => Set(r => r with { Stopped = true }), () => Set(r => r with { Stopped = false }), "중지했습니다"),
            ("제 브랜치가 아님", () => TestGit.Run(tree, "checkout", "-q", "--detach"), () => TestGit.Run(tree, "checkout", "-q", room.Worktree.Branch), "제 브랜치"),
            ("다른 총괄", () => Set(r => r with { Lead = "000000000000" }), () => Set(r => r with { Lead = _lead.Id }), "딸린 워크트리 하위 방이 아닙니다"),
            ("다른 폴더", () => Set(r => r with { Workspace = "ws2" }), () => Set(r => r with { Workspace = "ws" }), "다른 작업 폴더"),
            ("커밋 안 함", () => Write(tree, "new.txt", "x"), () => File.Delete(Path.Combine(tree, "new.txt")), "커밋 안 한 변경"),
            ("인덱스", () => { Write(_repo, "c.txt", "c"); TestGit.Run(_repo, "add", "c.txt"); }, () => TestGit.Run(_repo, "rm", "-q", "-f", "c.txt"), "올려 둔 변경"),
            ("딴 브랜치", () => TestGit.Run(_repo, "checkout", "-q", "-b", "other"), () => TestGit.Run(_repo, "checkout", "-q", "main"), "기본 브랜치에 있지 않습니다"),
            ("원격의 기본 브랜치가 다름", () => TestGit.Run(_repo, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/develop"), () => TestGit.Run(_repo, "symbolic-ref", "-d", "refs/remotes/origin/HEAD"), "기본 브랜치에 있지 않습니다"),
            ("프로젝트 끔", () => _hub.SetProject(_lead.Id, false), () => _hub.SetProject(_lead.Id, true), "프로젝트를 켠"),
            ("시험 설정을 고침", () => { Write(tree, "commit-gate.json", "{}"); Commit(tree, "gate"); }, () => TestGit.Run(tree, "reset", "-q", "--hard", "HEAD~1"), "시험 설정"),
            ("같은 파일", () => { Write(_repo, "b.txt", "main\n"); Commit(_repo, "same"); }, () => TestGit.Run(_repo, "reset", "-q", "--hard", "HEAD~1"), "같은 파일을 고쳤습니다: b.txt"),
        ];
        var before = Git(_repo, "rev-parse", "HEAD");
        foreach (var (name, broken, fix, why) in table)
        {
            broken();
            var said = await Merge().StartAsync(_lead.Id, room.Id);
            Assert.True(said.StartsWith('[') && said.Contains(why), $"{name}: {said}");
            fix();
            Assert.Equal(before, Git(_repo, "rev-parse", "HEAD"));
        }
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), room)).Kind); // 다 되돌리면 된다
    }

    /// <summary>'끝'을 보고한 뒤 일을 더 받고 보고 없이 멈췄으면 합치지 않는다 — 그 뒤에 온 합치기 결과(앱의 보고)로 풀리지도 않는다. 요약은 일이 아니다.</summary>
    [Fact]
    public async Task MoreWorkWithoutReport_DoesNotStart()
    {
        var room = await Worker();
        await Say(room, "하나 더 해 줘");
        Assert.Contains("새로 보고하지 않았습니다", await Merge().StartAsync(_lead.Id, room.Id));
        _hub.EndMerge(room.Id, room.Worktree!.Id, room.Report!.Id, merged: false, "작업방이 아직 일하는 중입니다.");
        Assert.Contains("새로 보고하지 않았습니다", await Merge().StartAsync(_lead.Id, room.Id));
        Assert.Null(_hub.SaveReport(room.Id, RoomReportKind.Done, "그것도 끝"));
        await Say(room, "/compact");
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), _store.Get(room.Id)!)).Kind);
    }

    /// <summary>앱이 꺼져 보내지 못한 말은 대화 기록에 없다 — 남아 있으면 합치지 않고, 지우면 된다.</summary>
    [Fact]
    public async Task UnsentMessage_DoesNotStart()
    {
        var room = await Worker();
        Assert.Null(Queues.Save(room.Id, [new QueuedMessage("q1", "아직 합치지 마")]));
        Assert.Contains("보내지 못한 말", await Merge().StartAsync(_lead.Id, room.Id));
        Assert.Null(_hub.DropUnsent(room.Id, "q1"));
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), room)).Kind);
    }

    /// <summary>작업방을 /clear하면 새 방에는 옛 방의 대화도 실패한 자취도 없다 — 마지막 일이 끝까지 간 보고만 이어진다.</summary>
    [Fact]
    public async Task ClearedWorker_KeepsReportOnlyIfLastWorkFinished()
    {
        var room = await Worker();
        async Task<string> AfterClear(Func<Room, Room> last)
        {
            var old = _store.Create("ws", PermissionLevel.App, "opus", "옛 방");
            _store.Update(old.Id, r => last(r with { IsSub = true, Lead = _lead.Id, Worktree = room.Worktree, Report = room.Report }));
            var fresh = _store.Create("ws", PermissionLevel.App, "opus", "새 방", shape: r => r with { Worktree = room.Worktree });
            _hub.MoveRelation(old.Id, fresh.Id);
            return await Merge().StartAsync(_lead.Id, fresh.Id);
        }
        const string Refused = "새로 보고하지 않았습니다";
        Assert.Contains(Refused, await AfterClear(r => r with { AskedAt = DateTimeOffset.Now })); // 일을 더 받고 보고하지 않음
        Assert.Contains(Refused, await AfterClear(r => r with { LastError = "한도" }));
        Assert.Contains(Refused, await AfterClear(r => r with { Cut = new("c", CutReason.App, DateTimeOffset.Now) }));
        Assert.Contains(Refused, await AfterClear(r => r with { Stopped = true }));
        Assert.Contains(Refused, await AfterClear(r => { Queues.Save(r.Id, [new QueuedMessage("q1", "아직 합치지 마")]); return r; }));
        Assert.StartsWith("시작함", await AfterClear(r => r with { AskedAt = room.CreatedAt }));
        for (var i = 0; i < 600 && _store.All().Any(r => r.Merging); i++) await Task.Delay(50);
    }

    /// <summary>이름을 바꾼 파일을 다른 쪽이 고친 것도 겹침이다.</summary>
    [Fact]
    public async Task Renamed_CountsAsSameFile()
    {
        var room = await Worker("c.txt", "c\n");
        TestGit.Run(room.Worktree!.Root, "mv", "a.txt", "z.txt");
        Commit(room.Worktree.Root, "rename");
        Write(_repo, "a.txt", "main\n");
        Commit(_repo, "edit old name");
        Assert.Contains("같은 파일을 고쳤습니다: a.txt", await Merge().StartAsync(_lead.Id, room.Id));
    }

    /// <summary>시험하는 사이 main이 움직이면 그 위에서 한 번 다시 한다. 또 움직이면 그만둔다.</summary>
    [Fact]
    public async Task MainMoves_RetriesOnce()
    {
        var room = await Worker();
        var tests = 0;
        _whileTesting = () => { if (++tests == 1) { Write(_repo, "a.txt", "moved\n"); Commit(_repo, "moved"); } return Task.CompletedTask; };
        Assert.Equal(RoomReportKind.Merged, (await Result(MergeWhile(), room)).Kind);
        Assert.Equal((2, "moved"), (tests, Git(_repo, "show", "HEAD:a.txt")));

        var again = await Worker("d.txt", "d\n");
        _whileTesting = () => { Write(_repo, "a.txt", $"움직임 {++tests}\n"); Commit(_repo, "moved"); return Task.CompletedTask; };
        var report = await Result(MergeWhile(), again);
        Assert.Equal(RoomReportKind.NotMerged, report.Kind);
        Assert.Contains("두 번 움직였습니다", report.Text);
        Assert.False(File.Exists(Path.Combine(_repo, "d.txt")));
    }

    /// <summary>시험하는 사이 작업방 · 프로젝트가 바뀌면 옮기지 않는다. 새 보고는 덮지 않고 뒤에 붙인다.</summary>
    [Fact]
    public async Task ChangedWhileTesting_DoesNotMove()
    {
        var room = await Worker();
        var tree = room.Worktree!.Root;
        (string Name, Action Change, Action Fix, RoomReportKind Kind, string Why)[] table =
        [
            ("새 커밋", () => { Write(tree, "e.txt", "e"); Commit(tree, "more"); }, () => { }, RoomReportKind.NotMerged, "새 커밋"),
            ("프로젝트 끔", () => _hub.SetProject(_lead.Id, false), () => _hub.SetProject(_lead.Id, true), RoomReportKind.NotMerged, "프로젝트가 꺼졌습니다"),
            ("작업 폴더와 겹침", () => Write(_repo, "e.txt", "다른 것"), () => File.Delete(Path.Combine(_repo, "e.txt")), RoomReportKind.NotMerged, "옮기지 못했습니다"),
            ("막혔다고 보고", () => _hub.SaveReport(room.Id, RoomReportKind.Blocked, "막혔어요"), () => { }, RoomReportKind.Blocked, "막혔어요\n\n[앱] 앞서 부른 합치기: 합치지 않음"),
        ];
        var before = Git(_repo, "rev-parse", "HEAD");
        foreach (var (name, change, fix, kind, why) in table)
        {
            _whileTesting = () => { change(); return Task.CompletedTask; };
            var report = await Result(MergeWhile(), _store.Get(room.Id)!);
            Assert.True(report.Kind == kind && report.Text.Contains(why), $"{name}: {report}");
            Assert.Equal(before, Git(_repo, "rev-parse", "HEAD"));
            fix();
        }
    }

    /// <summary>합치는 중에는 또 부르지 못하고, 앱이 꺼졌다 켜지면 끝나지 않았다고 보고한다.</summary>
    [Fact]
    public async Task AppRestart_ReportsUnfinished()
    {
        var room = await Worker();
        _store.Update(room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        Assert.Contains("지워졌습니다", _hub.BeginMerge(room.Id)); // 조건을 보는 사이 휴지통에 들어감
        _store.Update(room.Id, r => r with { DeletedAt = null });
        Assert.Null(_hub.BeginMerge(room.Id));
        Assert.Contains("이미 합치는 중", await Merge().StartAsync(_lead.Id, room.Id));
        Assert.True(new RoomStore(Path.Combine(_dir, "data", "rooms.json")).Get(room.Id)!.Merging);
        Merge().Recover();
        var after = _store.Get(room.Id)!;
        Assert.Equal((false, RoomReportKind.NotMerged), (after.Merging, after.Report!.Kind));
        Assert.Contains("앱이 꺼져", after.Report.Text);
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), after)).Kind);
    }

    /// <summary>갈래처럼 같은 워크트리를 쓰는 다른 방이 일하는 중이면 기다린다 — 도중의 파일 · 커밋이 섞이지 않게.</summary>
    [Fact]
    public async Task OtherRoomOnSameWorktree_Working_DoesNotStart()
    {
        var room = await Worker();
        var fork = _store.Create("ws", PermissionLevel.App, "opus", "갈래 방");
        _store.Update(fork.Id, r => r with { Worktree = room.Worktree });
        _hub.Send(fork.Id, "sleep now");
        Assert.True(_hub.IsBusy(fork.Id));
        var said = await Merge().StartAsync(_lead.Id, room.Id);
        Assert.Contains("같은 워크트리를 쓰는 다른 방('갈래 방')", said);
        _hub.Stop(fork.Id);
        for (var i = 0; i < 600 && _hub.IsBusy(fork.Id); i++) await Task.Delay(50);
        Assert.Equal(RoomReportKind.Merged, (await Result(Merge(), room)).Kind);
    }

    /// <summary>합치는 중에는 빼지 못한다 — 결과를 전할 데가 없어진다. 끝나면 된다.</summary>
    [Fact]
    public async Task Merging_CannotBeUnlinked()
    {
        var room = await Worker();
        string? not = null;
        _whileTesting = () => { not = _hub.Unlink(_lead.Id, room.Id); return Task.CompletedTask; };
        Assert.Equal(RoomReportKind.Merged, (await Result(MergeWhile(), room)).Kind);
        Assert.Equal(RoomHub.MergingNow, not);
        Assert.Null(_hub.Unlink(_lead.Id, room.Id));
    }

    /// <summary>시험하는 사이 작업방을 /clear해도 총괄 방은 결과를 받는다.</summary>
    [Fact]
    public async Task ClearedWorker_ReportGoesToTheNewRoom()
    {
        var room = await Worker();
        var fresh = _store.Create("ws", PermissionLevel.App, "opus", "새 방", shape: r => r with { Worktree = room.Worktree });
        string? not = null;
        _whileTesting = () => { _hub.MoveRelation(room.Id, fresh.Id); not = _hub.Unlink(_lead.Id, fresh.Id); return Task.CompletedTask; };
        Assert.StartsWith("시작함", await MergeWhile().StartAsync(_lead.Id, room.Id));
        for (var i = 0; i < 600 && _store.Get(fresh.Id)!.Report?.Kind != RoomReportKind.NotMerged; i++) await Task.Delay(50);
        Assert.Equal(RoomHub.MergingNow, not); // 새 방도 끝날 때까지 빼지 못한다
        Assert.Equal((false, RoomReportKind.NotMerged, null), (_store.Get(room.Id)!.Merging || _store.Get(fresh.Id)!.Merging, _store.Get(fresh.Id)!.Report!.Kind, _store.Get(room.Id)!.Report));
    }
}
