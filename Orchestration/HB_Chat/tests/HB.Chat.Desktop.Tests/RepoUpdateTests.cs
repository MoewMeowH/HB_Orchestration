using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HB.Chat.Desktop;

namespace HB.Chat.Desktop.Tests;

/// <summary>"새 판 받고 다시 켜기": 임시 폴더의 진짜 git 저장소 둘(원격 노릇 · 이 PC)로 확인 · 받기 · 옛 판 가리기 · 남은 일을 본다.</summary>
public sealed class RepoUpdateTests : IDisposable
{
    private const string Server = "src/HB.Orchestration.Agents/Run.cs", Modes = "src/HB.Orchestration.Mcp/modes.json", Settings = "src/HB.Orchestration.Mcp/appsettings.json",
        Page = "src/HB.Orchestration.Dashboard/Page.cs", App = "../HB_Chat/src/HB.Chat/App.cs";

    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-update-").FullName;
    private readonly string _remote, _mine, _publish;

    // 앱이 띄우는 git도 이 PC의 git 설정(줄바꿈 · 서명 · 훅)을 읽지 않게
    static RepoUpdateTests()
    {
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", "NUL");
    }

    public RepoUpdateTests()
    {
        (_remote, _mine) = (Path.Combine(_dir, "remote"), Path.Combine(_dir, "mine"));
        _publish = Path.Combine(_mine, "Orchestration", "Publish_Output"); // 설정이 없을 때 배치가 게시하는 곳
        Directory.CreateDirectory(_remote);
        Git(_remote, "init", "-q", "-b", "main");
        Commit("처음", (Server, "1\n"), (Modes, "{}\n"), (Settings, "{}\n"), ("project-files/a.md", "1\n"), (Page, "1\n"), (App, "1\n"));
        Git(_dir, "clone", "-q", "remote", "mine");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal); // git 객체는 읽기 전용
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Check_CountsNewCommits_AndMergeMoves()
    {
        var update = Update();
        var before = Head(_mine);
        var none = await update.CheckAsync(before, default);
        Assert.Equal((null, before, 0, Outdated.None, false), (none.Error, none.From, none.Commits, none.Outdated, none.Stale));
        Assert.StartsWith("이미 최신이에요. 그래도 다시 빌드한 뒤 켤 수 있어요.", none.Question(new RunningWork(0, 0), []));

        for (var i = 1; i <= 9; i++) Commit($"커밋 {i}", (Server, $"새 {i}\n"));
        var found = await update.CheckAsync(before, default);
        Assert.Equal((null, before, 9), (found.Error, found.From, found.Commits));
        Assert.Equal(["커밋 9", "커밋 8", "커밋 7", "커밋 6", "커밋 5", "커밋 4", "커밋 3", "커밋 2"], found.Titles);
        Assert.Contains("외 1개", found.Question(new RunningWork(0, 0), []));
        Assert.Equal(before, Head(_mine)); // 보기만 했다

        Write(_mine, "project-files/a.md", "내가 고침\n"); // 겹치지 않는 변경은 그대로 남는다
        Assert.Null(await update.MergeAsync());
        Assert.Equal(Head(_remote), Head(_mine));
        Assert.Equal(("새 9\n", "내가 고침\n"), (Read(_mine, Server), Read(_mine, "project-files/a.md")));
    }

    [Fact]
    public async Task Merge_StopsOnMyFiles_AndChangesNothing()
    {
        Commit("서버 고침", (Server, "2\n"), ("새 파일.txt", "원격\n"));
        Write(_mine, Server, "내가 고침\n");
        Write(_mine, "새 파일.txt", "내 것\n"); // git에 없는 같은 이름
        var before = Head(_mine);
        var update = Update();
        Assert.Equal(1, (await update.CheckAsync(null, default)).Commits);

        var failed = await update.MergeAsync();
        Assert.Contains("고친 파일과 겹쳐서", failed);
        Assert.Contains("· Orchestration/HB_Orchestration/" + Server, failed);
        Assert.Contains("· Orchestration/HB_Orchestration/새 파일.txt", failed);
        Assert.Equal((before, "내가 고침\n", "내 것\n"), (Head(_mine), Read(_mine, Server), Read(_mine, "새 파일.txt")));

        // 받지 못했으면 지금 코드로 다시 빌드할지 묻는다. 함께 맞출 것도 지금 코드로 본다
        Published(before);
        Assert.Equal(Outdated.Server, (await update.CheckAsync(null, default)).Outdated);
        var now = await update.WithoutNewAsync(await update.CheckAsync(null, default), failed!, default);
        Assert.Equal((0, Outdated.None), (now.Commits, now.Outdated));
        Assert.StartsWith("이 PC에서 고친 파일과 겹쳐서", now.Question(new RunningWork(0, 0), []));
        Assert.Contains("새 판을 받지 않고 지금 코드로 다시 빌드", now.Question(new RunningWork(0, 0), []));

        // 이 설정이면 git이 고친 파일에 충돌 표시를 써 넣고도 성공이라고 한다
        File.Delete(At(_mine, "새 파일.txt"));
        Git(_mine, "config", "merge.autoStash", "true");
        Assert.Contains("· Orchestration/HB_Orchestration/" + Server, await update.MergeAsync());
        Assert.Equal((before, "내가 고침\n"), (Head(_mine), Read(_mine, Server)));
    }

    [Fact]
    public async Task Check_CatchesCodeThatWasPulledButNeverBuilt()
    {
        var update = Update();
        var built = Head(_mine);
        Commit("문서 · 모드만", ("project-files/a.md", "2\n"), (Modes, "{ }\n"));
        Assert.Null(await PullAsync());
        Assert.False((await update.CheckAsync(built, default)).Stale);

        foreach (var path in (string[])[App, Page])
        {
            built = Head(_mine);
            Commit("앱", (path, "2\n"));
            Assert.Null(await PullAsync()); // 받은 뒤 앱이 꺼졌거나 손으로 받았다
            var found = await update.CheckAsync(built, default);
            Assert.Equal((0, true, built), (found.Commits, found.Stale, found.From)); // 앞 앱의 커밋부터 알려야 할 일을 놓치지 않는다
            Assert.Contains("새 커밋은 없지만 지금 켜진 앱이 받아 둔 코드보다 옛 판", found.Question(new RunningWork(0, 0), []));
            Assert.False((await update.CheckAsync(Head(_mine), default)).Stale);
        }
        var unknown = await update.CheckAsync(null, default); // 커밋이 적히지 않은 빌드
        Assert.Equal((true, Head(_mine)), (unknown.Stale, unknown.From));

        async Task<string?> PullAsync()
        {
            await update.CheckAsync(built, default);
            return await update.MergeAsync();
        }
    }

    [Fact]
    public async Task Check_TellsWhyItCannotGet()
    {
        // 이 PC에만 있는 커밋: 원격에 새것이 없으면 최신, 있으면 직접 합치라고 한다
        Write(_mine, "mine.txt", "1\n");
        Git(_mine, "add", "-A");
        Git(_mine, "commit", "-q", "-m", "내 커밋");
        Assert.Equal((null, 0), ((await Update().CheckAsync(null, default)).Error, (await Update().CheckAsync(null, default)).Commits));
        Commit("원격 커밋", (Server, "2\n"));
        var apart = await Update().CheckAsync(null, default);
        Assert.Contains("이 PC에만 있는 커밋이 1개", apart.Error);
        Assert.Equal((0, Head(_mine)), (apart.Commits, apart.From)); // 받지 않고 지금 코드로 다시 빌드할 수는 있다
        Assert.Contains("새 판을 받지 않고 지금 코드로 다시 빌드", apart.Question(new RunningWork(0, 0), []));

        Git(_mine, "checkout", "-q", "-b", "alone");
        Assert.Contains("따라가는 원격 브랜치가 없어서", (await Update().CheckAsync(null, default)).Error);

        Assert.Contains("git을 띄우지 못했어요", (await Update(git: Path.Combine(_dir, "no-git.exe")).CheckAsync(null, default)).Error);
    }

    [Fact]
    public async Task Check_SilentServer_StopsAtTheTimeLimit()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0); // 이어지기만 하고 답이 없다
        silent.Start();
        Git(_mine, "remote", "set-url", "origin", $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/x.git");
        var update = new RepoUpdate(Layout) { FetchTimeout = TimeSpan.FromSeconds(1) };
        Assert.Contains("시간 안에 끝나지 않았어요", (await update.CheckAsync(null, default)).Error);

        using var closing = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)); // 앱을 끄면 기다리지 않는다
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Update().CheckAsync(null, closing.Token));
    }

    [Fact]
    public async Task Server_IsOutdatedOnlyWhenItsSourceMoved()
    {
        var update = Update();
        var first = Head(_mine);
        Assert.Equal(Outdated.None, (await update.CheckAsync(first, default)).Outdated); // 게시한 적이 없는 PC

        Published(first);
        Commit("대시보드만", (Page, "2\n"));
        var found = await update.CheckAsync(first, default);
        Assert.Equal((1, Outdated.None), (found.Commits, found.Outdated));
        Assert.DoesNotContain("함께 맞춰요", found.Question(new RunningWork(0, 0), []));

        Commit("서버", (Server, "2\n"));
        found = await update.CheckAsync(first, default);
        Assert.Equal((2, Outdated.Server), (found.Commits, found.Outdated));
        Assert.Contains("함께 맞춰요: 오케스트레이션 서버.\n서버를 새로 배포하면", found.Question(new RunningWork(0, 0), []));

        // 받았지만 게시는 못 했다: 다음에 눌러도 잡힌다
        Assert.Null(await update.MergeAsync());
        found = await update.CheckAsync(Head(_mine), default);
        Assert.Equal((0, Outdated.Server, false), (found.Commits, found.Outdated, found.Stale));
        Assert.Contains("앱과 함께 쓰는 것 가운데 일부가 받아 둔 코드보다 옛 판", found.Question(new RunningWork(0, 0), []));

        Published(Head(_mine), config: false);
        Assert.Equal(Outdated.None, (await update.CheckAsync(first, default)).Outdated);
        Published(new string('a', 40), config: false); // 이 저장소에 없는 커밋
        Assert.Equal(Outdated.Server, (await update.CheckAsync(first, default)).Outdated);

        // 배치가 읽는 설정의 폴더를 본다 — 거기에 게시한 적이 없으면 할 것이 없다
        File.WriteAllText(At(_mine, "HB_Orchestration.config"), $"PUBLISH_DIR={Path.Combine(_dir, "elsewhere")}\r\n");
        Assert.Equal(Outdated.None, (await update.CheckAsync(first, default)).Outdated);
    }

    /// <summary>쓰고 있는 모드 파일이 원본의 어느 옛 판 그대로일 때만 바꾼다 — 이 PC에서 고친 모드를 덮지 않게.</summary>
    [Fact]
    public async Task Modes_AreOutdatedOnlyWhenNobodyEditedThem()
    {
        var update = Update();
        var followed = Path.Combine(_publish, ".config-baseline", "followed", "modes.json");
        Published(Head(_mine));
        Commit("모드 2", (Modes, "{ \"a\": 1 }\n"));
        Commit("모드 3", (Modes, "{ \"a\": 2 }\n"));
        Assert.Equal(Outdated.Modes, (await update.CheckAsync(null, default)).Outdated); // 받기 전에도 받을 판과 견준다
        Assert.Null(await update.MergeAsync());

        foreach (var (live, expected) in new[]
        {
            ("{}\n", Outdated.Modes), ("{ \"a\": 1 }\n", Outdated.Modes), ("{ \"a\": 2 }\n", Outdated.None),
            ("{ \"a\": 9 }\n", Outdated.KeptModes), // 이 PC에서 고침
        })
        {
            File.Delete(followed); // 아직 맞춘 적이 없는 PC
            File.WriteAllText(Path.Combine(_publish, "modes.json"), live);
            Assert.Equal((live, expected & Outdated.Modes), (live, (await update.CheckAsync(null, default)).Outdated & ~Outdated.Settings)); // 묻는 글에는 맞출 것만
            Assert.False(File.Exists(followed)); // 보기만 할 때는 적지 않는다
            Assert.Equal((live, expected), (live, await update.PrepareAsync(default)));
            Assert.Equal(expected != Outdated.Modes, File.Exists(followed)); // 바꿀 것은 배치가 바꾼 뒤 적는다
        }
        Assert.Equal(Outdated.None, await update.PrepareAsync(default)); // 그대로 뒀다고 한 번만 알린다
        File.Delete(followed);

        // 줄바꿈만 다른 것은 같은 판이다 (Windows에서 받은 원본을 복사한 파일)
        Git(_mine, "config", "core.autocrlf", "true");
        File.WriteAllText(Path.Combine(_publish, "modes.json"), "{ \"a\": 1 }\r\n");
        Assert.Equal(Outdated.Modes, await update.PrepareAsync(default));
        File.WriteAllText(Path.Combine(_publish, "modes.json"), "{ \"a\": 2 }\r\n");
        Assert.Equal(Outdated.None, await update.PrepareAsync(default));

        // 커밋하지 않은 원본 수정도 배치가 복사하므로 옛 판으로 본다
        Write(_mine, Modes, "{ \"a\": 3 }\n");
        Assert.Equal(Outdated.Modes, await update.PrepareAsync(default));
        File.Delete(Path.Combine(_publish, "modes.json"));
        Assert.Equal(Outdated.None, await update.PrepareAsync(default));
    }

    /// <summary>한 번 맞춘 뒤에는 원본이 다시 바뀔 때만 본다.</summary>
    [Fact]
    public async Task Modes_AfterAMatch_ChangeOnlyWithTheSource()
    {
        var update = Update();
        var (live, followed) = (Path.Combine(_publish, "modes.json"), Path.Combine(_publish, ".config-baseline", "followed", "modes.json"));
        Commit("모드 2", (Modes, "{ \"a\": 1 }\n"));
        Git(_mine, "pull", "-q", "--ff-only");
        Published(Head(_mine));

        File.WriteAllText(live, "{}\n"); // 새 모드에 문제가 있어 백업에서 옛 판으로 되돌렸다
        Assert.Equal(Outdated.None, await update.PrepareAsync(default));
        Write(_mine, Modes, "쓰다 만 모드\n"); // 원본이 바뀌었다
        Assert.Equal(Outdated.Modes, await update.PrepareAsync(default));

        // 배치가 커밋하지 않은 원본으로 맞췄다. 그 글은 git 이력에 없지만 이 PC에서 고친 것이 아니다
        File.Copy(At(_mine, Modes), live, overwrite: true);
        File.Copy(At(_mine, Modes), followed, overwrite: true);
        Write(_mine, Modes, "다 쓴 모드\n");
        Assert.Equal(Outdated.Modes, await update.PrepareAsync(default));

        File.WriteAllText(live, "내가 고침");
        Assert.Equal(Outdated.KeptModes, await update.PrepareAsync(default));
        Assert.Equal(Outdated.None, await update.PrepareAsync(default));
    }

    /// <summary>git이 안 되면 무엇이 옛 판인지 모른다 — 켤 때마다 서버를 끄고 다시 게시하지 않게 아무것도 맞추지 않는다.</summary>
    [Fact]
    public async Task Prepare_WithoutGit_MatchesNothing()
    {
        Published(Head(_mine));
        Commit("모두", (Server, "2\n"), (Modes, "{ }\n"), (Settings, "{ }\n"));
        Git(_mine, "pull", "-q", "--ff-only");
        Assert.Equal(Outdated.None, await Update(git: Path.Combine(_dir, "no-git.exe")).PrepareAsync(default));
        Assert.Equal(Outdated.Server | Outdated.Modes | Outdated.Settings, await Update().PrepareAsync(default));
    }

    [Fact]
    public async Task Settings_AreOutdatedUntilTheyFollow_AndAMissingBaselineIsMade()
    {
        var update = Update();
        Published(Head(_mine));
        Commit("설정", (Settings, "{ \"a\": 1 }\n"), (Server, "2\n"));
        Assert.Equal(Outdated.Server | Outdated.Settings, (await update.CheckAsync(null, default)).Outdated);
        Assert.Null(await update.MergeAsync());

        var baseline = Path.Combine(_publish, ".config-baseline", "appsettings.json");
        var followed = Path.Combine(_publish, ".config-baseline", "followed", "appsettings.json");
        File.Delete(baseline);
        Assert.Equal(Outdated.Server | Outdated.Settings, await update.PrepareAsync(default));
        Assert.False(File.Exists(baseline)); // 맞춘 적이 있으면 그때의 원본이 기준이다
        File.Delete(followed); // 기준이 없는 PC: 게시된 서버를 빌드한 커밋의 원본으로 만든다
        Assert.Equal(Outdated.Server | Outdated.Settings, await update.PrepareAsync(default));
        Assert.Equal("{}", File.ReadAllText(baseline));

        File.WriteAllText(baseline, "내 기준"); // 있는 기준은 그대로 둔다
        await update.PrepareAsync(default);
        Assert.Equal("내 기준", File.ReadAllText(baseline));

        File.Copy(At(_mine, Settings), baseline, overwrite: true); // 손으로 게시만 하고 확인했다고 했다 — 맞춘 것은 아니다
        Assert.Equal(Outdated.Server | Outdated.Settings, await update.PrepareAsync(default));
        File.Copy(At(_mine, Settings), followed); // 배치가 맞춘 뒤
        Assert.Equal(Outdated.Server, await update.PrepareAsync(default));

        File.Delete(followed);
        File.Delete(baseline);
        Published(new string('a', 40), config: false); // 커밋을 모르면 만들지 못한다 — 새로 생긴 것만 넣는다
        Assert.Equal(Outdated.Server | Outdated.Settings, await update.PrepareAsync(default));
        Assert.False(File.Exists(baseline));
    }

    [Fact]
    public async Task Result_TellsWhatWasDoneAndWhatIsLeft()
    {
        var update = Update();
        var from = Head(_mine);
        Published(from);
        Commit("대시보드", (Page, "2\n"));
        Git(_mine, "pull", "-q", "--ff-only");
        var result = await update.ResultAsync(from, Head(_mine), [], false, false, Matched.None, default);
        Assert.False(result.NeedsAttention);
        Assert.Equal("새 판으로 바꿨어요 (커밋 1개).", result.Text);

        result = await update.ResultAsync(from, Head(_mine), ["채팅 서버", "대시보드"], false, true, Matched.None, default); // 앱만 새로 빌드됐다
        Assert.True(result.NeedsAttention);
        Assert.Equal(2, result.Todo.Count);
        Assert.StartsWith("채팅 서버 · 대시보드는 따로 켠 것이라", result.Todo[0]);
        Assert.StartsWith("화면을 빌드하지 못해서", result.Todo[1]);

        result = await update.ResultAsync(from, from, [], false, false, Matched.None, default); // 빌드가 실패해 전에 빌드한 앱으로 켜졌다
        Assert.True(result.NeedsAttention);
        Assert.Contains("빌드하지 못해서", result.Text);

        // 새 커밋 없이 다시 빌드하다 실패하면 커밋으로는 모른다 — 배치가 알린다
        result = await update.ResultAsync(Head(_mine), Head(_mine), [], true, false, Matched.None, default);
        Assert.True(result.NeedsAttention);
        Assert.StartsWith("빌드하지 못해서", result.Text);

        // 서버를 게시하지 못했다 — 나머지도 그대로다
        from = Head(_mine);
        Commit("모두", (Server, "2\n"), (Modes, "{ }\n"), (Settings, "{ }\n"), ("project-files/a.md", "2\n"));
        Git(_mine, "pull", "-q", "--ff-only");
        var before = Outdated.Server | Outdated.Modes | Outdated.Settings;
        result = await update.ResultAsync(from, Head(_mine), [], false, false, new(before, [], []), default);
        Assert.Equal((before, 0, 2), (result.Left, result.Done.Count, result.Todo.Count));
        Assert.StartsWith("오케스트레이션 서버 · 모드 · 에이전트 설정이 아직 옛 판이에요.", result.Todo[0]);
        Assert.EndsWith("HB_Orchestration.bat publish", result.Todo[0]);
        Assert.Contains("Sync-ProjectFiles.ps1", result.Todo[1]);

        // 서버만 됐다
        Published(Head(_mine), config: false);
        result = await update.ResultAsync(from, Head(_mine), [], false, false, new(before, [], []), default);
        Assert.Equal(Outdated.Modes | Outdated.Settings, result.Left);
        Assert.StartsWith("오케스트레이션 서버를 새로 배포했어요.", Assert.Single(result.Done));
        Assert.EndsWith("HB_Orchestration.bat modes", result.Todo[0]);
        Assert.EndsWith("HB_Orchestration.bat settings", result.Todo[1]);

        // 다 됐다. 손으로 켰으면 앞 앱의 커밋을 모른다
        Published(Head(_mine));
        result = await update.ResultAsync(null, Head(_mine), [], false, false, new(before, ["a의 Effort (사용 중 medium → 원본 high)"], []), default);
        Assert.False(result.NeedsAttention);
        Assert.Equal("다시 빌드하고 켰어요.\n\n오케스트레이션 서버를 새로 배포했어요. 열려 있는 다른 Claude 세션은 /mcp에서 다시 이어 주세요.\n\n모드를 새 판으로 바꿨어요.\n\n"
            + "에이전트 설정을 새 판에 맞췄어요.\n· a의 Effort (사용 중 medium → 원본 high)", result.Text);
    }

    [Fact]
    public async Task Result_TellsWhatThisPcKept()
    {
        Published(Head(_mine));
        // 탐색기에서 켜서 앞 앱의 커밋을 모른다
        var result = await Update().ResultAsync(null, Head(_mine), [], false, false, new(Outdated.Settings | Outdated.KeptModes, [], ["a의 Model (사용 중 내 것 → 원본 새것)"]), default);
        Assert.Equal((Outdated.None, 0), (result.Left, result.Done.Count));
        Assert.Contains("이 PC에서 고친 것은 원본과 달라도 그대로 뒀어요", result.Todo[0]);
        Assert.EndsWith("\n· a의 Model (사용 중 내 것 → 원본 새것)", result.Todo[0]);
        Assert.Contains("이 PC에서 고친 모드가 있어서", result.Todo[1]);
        Assert.EndsWith("HB_Orchestration.bat modes", result.Todo[1]);
    }

    [Fact]
    public void Matched_ReadsTheBatchMarks()
    {
        const string Log = "\r\n[Settings] C:\\x\\appsettings.json\r\n[맞춤] a의 Effort (사용 중 medium → 원본 high)\r\n[남김] b의 Model (내용 다름)\r\n[OK] Done.\r\n";
        var matched = Matched.Read("5", Log);
        Assert.Equal(Outdated.Server | Outdated.Settings, matched.Before);
        Assert.Equal(["a의 Effort (사용 중 medium → 원본 high)"], matched.Followed);
        Assert.Equal(["b의 Model (내용 다름)"], matched.Kept);
        matched = Matched.Read(null, "");
        Assert.Equal((Outdated.None, 0, 0), (matched.Before, matched.Followed.Count, matched.Kept.Count));
    }

    [Fact]
    public void Question_TellsWhatStops()
    {
        var found = new UpdateCheck(null, "", 1, ["제목"], Outdated.None, false);
        Assert.DoesNotContain("멈춰요", found.Question(new RunningWork(0, 0), []));
        Assert.Contains("지금 도는 턴 1개 · 백그라운드 작업 2개가 있어요. 앱을 끄면 멈춰요.", found.Question(new RunningWork(1, 2), []));
        Assert.Contains("확인하지 못했어요", found.Question(null, []));
        Assert.DoesNotContain("따로 켠", found.Question(null, []));
        Assert.Contains("채팅 서버는 따로 켠 것이라 새로 빌드하지 못해요", found.Question(null, ["채팅 서버"]));
    }

    [Fact]
    public void Grew_OnlyWhenThereIsMoreToStopThanWasAsked()
    {
        var asked = new RunningWork(1, 1);
        Assert.False(RunningWork.Grew(asked, asked));
        Assert.False(RunningWork.Grew(asked, new RunningWork(0, 1)));
        Assert.True(RunningWork.Grew(asked, new RunningWork(2, 0)));
        Assert.True(RunningWork.Grew(asked, new RunningWork(0, 2)));
        Assert.True(RunningWork.Grew(asked, null)); // 이제는 모른다
        Assert.False(RunningWork.Grew(null, null)); // 모르는 채로 하겠다고 했다 — 되풀이해 묻지 않는다
        Assert.False(RunningWork.Grew(null, new RunningWork(3, 0)));
    }

    [Fact]
    public void Batch_GetsOneUpdatedFrom()
    {
        var (old, now) = (new string('1', 40), new string('2', 40));
        var info = RebuildCommand.Create(@"C:\x\HB_Chat_Desktop.bat", ["--updated-from=" + old, "--chat-url=http://localhost:5299"], new DesktopSettings(), now);
        Assert.Contains("--updated-from=" + now, info.Arguments);
        Assert.DoesNotContain(old, info.Arguments);

        info = RebuildCommand.Create(@"C:\x\HB_Chat_Desktop.bat", ["--updated-from=" + old], new DesktopSettings(), null);
        Assert.DoesNotContain("--updated-from", info.Arguments); // 앞 앱의 커밋을 모르면 더 앞의 것을 넘기지 않는다

        Assert.Equal(now, RebuildCommand.UpdatedFrom(["--rebuild", "--updated-from=" + now]));
        Assert.Null(RebuildCommand.UpdatedFrom(["--updated-from=--upload-pack=x"]));
        Assert.Null(RebuildCommand.UpdatedFrom([]));
    }

    /// <summary>폰에서 누른 것이면 배치에 오류를 적을 파일을 주고, 다시 켜진 앱이 결과를 알리게 한다. 그 뒤 트레이에서 누른 것에는 남지 않는다.</summary>
    [Fact]
    public void Batch_GetsPhoneMark_OnlyWhenAskedFromPhone()
    {
        var settings = new DesktopSettings { DataFolder = @"C:\d" };
        var info = RebuildCommand.Create(@"C:\x\HB_Chat_Desktop.bat", ["--data=C:\\d"], settings, null, phone: true);
        Assert.Contains("\"--asked-from-phone\"", info.Arguments);
        Assert.Equal(Path.Combine(settings.LogFolder, "rebuild-errors.log"), info.Environment["HB_REBUILD_ERRORS"]);
        Assert.True(RebuildCommand.FromPhone(["--rebuild", "--asked-from-phone"]));

        info = RebuildCommand.Create(@"C:\x\HB_Chat_Desktop.bat", ["--rebuild", "--asked-from-phone"], settings, null);
        Assert.DoesNotContain("--asked-from-phone", info.Arguments);
        Assert.False(info.Environment.ContainsKey("HB_REBUILD_ERRORS"));
        Assert.False(RebuildCommand.FromPhone([]));
    }

    [Fact]
    public void Outcome_TellsWhyTheBuildFailed()
    {
        Assert.Equal((true, "다시 빌드하고 켰어요", null), RebuildCommand.Outcome(false, false, "", "", null));
        Assert.Equal((false, "다시 켰지만 화면은 빌드하지 못했어요", "전에 빌드한 화면을 써요."), RebuildCommand.Outcome(false, true, "", "", null));
        // 이미 떠 있어 건너뛴 서버 — 폰이 쓰는 채팅 서버면 다시 빌드한 것이 아니다
        Assert.Equal((true, "다시 빌드하고 켰어요", "대시보드는 이미 떠 있어 빌드하지 않았어요."), RebuildCommand.Outcome(false, false, "dashboard;", "", null));
        var (skipped, title, _) = RebuildCommand.Outcome(false, false, "chat server;dashboard;", "", null);
        Assert.Equal((false, "다시 켰지만 채팅 서버는 빌드하지 못했어요"), (skipped, title));
        // 함께 맞춘 것 · 남은 것. 빌드하지 못했으면 맞추지도 않았다
        var left = new UpdateResult(0, true, Outdated.Server, [], ["아직 옛 판이에요."]);
        Assert.Equal((false, "다시 켰지만 옛 판이 남았어요 (오케스트레이션 서버)", "아직 옛 판이에요."), RebuildCommand.Outcome(false, false, "", "", left));
        Assert.Equal((true, "다시 빌드하고 켰어요", "규칙이 바뀌었어요.\n\n모드를 바꿨어요."), RebuildCommand.Outcome(false, false, "", "", new(0, true, Outdated.None, ["모드를 바꿨어요."], ["규칙이 바뀌었어요."])));
        Assert.Equal((false, "다시 켰지만 화면은 빌드하지 못했어요", "전에 빌드한 화면을 써요.\n\n아직 옛 판이에요."), RebuildCommand.Outcome(false, true, "", "", left));
        Assert.Null(RebuildCommand.Outcome(true, false, "", "", left).Text);
        Assert.Equal((false, "빌드하지 못해 전에 빌드한 앱으로 켰어요", null), RebuildCommand.Outcome(true, false, "", "\r\n", null));

        // dotnet build -flp:errorsonly가 적는 모양. 같은 오류가 되풀이되고, 위치 없는 오류도 있다
        const string Errors = """
               2:6>C:\src (a)\lib a\A.cs(1,42): error CS0029: 암시적으로 'string' 형식을 'int' 형식으로 변환할 수 없습니다. [C:\src (a)\lib a\Lib.csproj]
               3>C:\src (a)\lib a\A.cs(1,42): error CS0029: 암시적으로 'string' 형식을 'int' 형식으로 변환할 수 없습니다. [C:\src (a)\lib a\Lib.csproj]
            MSBUILD : error MSB1009: 프로젝트 파일이 없습니다.
                 1>C:\src\B.cs(2,1): error CS1002: ; 필요 [C:\src\B.csproj]
                 1>C:\src\B.cs(3,1): error CS1002: ; 필요 [C:\src\B.csproj]
            """;
        var (ok, _, text) = RebuildCommand.Outcome(true, false, "", Errors, null);
        Assert.False(ok);
        Assert.Equal("A.cs(1,42): error CS0029: 암시적으로 'string' 형식을 'int' 형식으로 변환할 수 없습니다.\nMSBUILD : error MSB1009: 프로젝트 파일이 없습니다.\nB.cs(2,1): error CS1002: ; 필요", text);
        Assert.True(RebuildCommand.Outcome(true, false, "", new string('가', 5000), null).Text!.Length < 1000); // 서버가 받는 길이 안
    }

    /// <summary>폰에서 누르면 PC 앞에 아무도 없다 — 진짜 배치가 키를 기다리지 않고, 빌드에 실패해도 옛 앱을 켠다.</summary>
    [Fact]
    public void RealBatch_AskedFromPhone_NeverWaitsForAKey()
    {
        var text = File.ReadAllText(RebuildCommand.Batch(RepoLayout.Find(AppContext.BaseDirectory))!);
        var lines = text.Split('\n').Select(l => l.Trim()).ToArray();
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].StartsWith("pause", StringComparison.Ordinal)) Assert.Equal("if defined ERRORS goto :start_same", lines[i - 2]); // 옛 앱을 켜기 전의 하나 — 폰이면 그 앞에서 빠진다
            else if (lines[i].Contains("pause", StringComparison.Ordinal) && !lines[i].StartsWith("rem", StringComparison.Ordinal)) Assert.Equal("if not defined ERRORS pause", lines[i]);
        Assert.Contains("if not defined ERRORS pause", lines);
        foreach (var mark in new[] { "set \"HB_REBUILD_ERRORS=\"", "set \"HB_BUILD_FAILED=\"", "set \"HB_NOT_REBUILT=\"" }) // 다시 켠 앱이 물려받지 않게 먼저 비운다
            Assert.InRange(text.IndexOf(mark, StringComparison.Ordinal), 0, text.IndexOf(":build", StringComparison.Ordinal));
        Assert.Single(lines, "set \"HB_NOT_REBUILT=%HB_NOT_REBUILT%%~3;\""); // 건너뛴 서버의 이름은 Outcome이 찾는 글이다
        Assert.All(["\"chat server\"", "\"dashboard\""], name => Assert.Single(lines, l => l.StartsWith("call :build_if_free", StringComparison.Ordinal) && l.Contains(name)));
        Assert.Equal(2, lines.Count(l => l.StartsWith("dotnet build", StringComparison.Ordinal)));
        Assert.All(lines.Where(l => l.StartsWith("dotnet build", StringComparison.Ordinal)), l => Assert.EndsWith("%ERROR_LOG%", l));
    }

    [Fact]
    public void RealBatch_MatchesTheRestAfterTheBuilds()
    {
        var text = RealBatch();
        int[] order =
        [
            text.IndexOf("set \"HB_OUTDATED=\"", StringComparison.Ordinal), // 다시 켠 앱이 물려받지 않게 먼저 비운다
            text.IndexOf("set \"HB_SETTINGS_UPDATE=\"", StringComparison.Ordinal),
            text.IndexOf("dotnet build \"%DESK_PROJ%\"", StringComparison.Ordinal),
            text.IndexOf("call :match_orchestration", StringComparison.Ordinal),
            text.IndexOf("\nstart \"\" \"%DESK_EXE%\"\r\n", StringComparison.Ordinal), // 탐색기에서 켠 것도 맞춘 뒤에
            text.IndexOf("start \"\" \"%DESK_EXE%\" %*", StringComparison.Ordinal),
        ];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);

        // 화면 빌드 실패를 켜지는 앱에 알린다. 앞 실패의 표시는 먼저 비운다. 서버가 먼저 — 서버 빌드가 실패했는데 새 화면만 남지 않게
        int[] screen =
        [
            text.IndexOf("set \"HB_SCREEN_FAILED=\"", StringComparison.Ordinal),
            text.IndexOf("dotnet build \"%~2\"", StringComparison.Ordinal),
            text.IndexOf("call \"%~4\"", StringComparison.Ordinal),
            text.IndexOf("set \"HB_SCREEN_FAILED=1\"", StringComparison.Ordinal),
        ];
        Assert.DoesNotContain(-1, screen);
        Assert.Equal(screen.Order(), screen);
    }

    /// <summary>진짜 배치의 글. 줄 끝은 받은 곳의 git 설정에 따라 달라서 cmd가 읽는 CRLF로 맞춘다.</summary>
    private static string RealBatch() => File.ReadAllText(RebuildCommand.Batch(RepoLayout.Find(AppContext.BaseDirectory))!).ReplaceLineEndings("\r\n");

    /// <summary>진짜 배치의 맞추는 부분을 진짜 앱(--outdated)과 흉내 낸 HB_Orchestration.bat으로 돌린다.</summary>
    [Theory]
    [InlineData(0, 0, 0, "", "")]
    [InlineData(1, 0, 0, "publish --yes|", "1")]
    [InlineData(1, 1, 0, "publish --yes|modes --yes|settings|", "7")]
    [InlineData(0, 1, 0, "modes --yes|settings|", "6")]
    [InlineData(1, 1, 1, "publish --yes|", "7")] // 게시하지 못하면 모드와 설정도 그대로 둔다
    [InlineData(0, 2, 0, "settings|", "12")] // 이 PC에서 고친 모드
    public void RealBatch_CallsOnlyWhatIsBehind(int server, int config, int publishFails, string calls, string outdated)
    {
        Published(Head(_mine));
        if (server == 1) Commit("서버", (Server, "2\n"));
        if (config == 2) File.WriteAllText(Path.Combine(_publish, "modes.json"), "내가 고침");
        if (config > 0) Commit("모드 · 설정", (Modes, "{ }\n"), (Settings, "{ }\n"));
        if (server + config > 0) Git(_mine, "pull", "-q", "--ff-only");

        var chat = Path.Combine(_mine, "Orchestration", "HB_Chat");
        Directory.CreateDirectory(Path.Combine(chat, "src", "HB.Chat"));
        File.WriteAllText(Path.Combine(chat, "src", "HB.Chat", "HB.Chat.csproj"), ""); // RepoLayout이 찾는 파일
        var app = Directory.CreateDirectory(Path.Combine(chat, "app")).FullName;
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "*.*").Where(f => Path.GetExtension(f) is ".dll" or ".exe" or ".json")) File.Copy(file, Path.Combine(app, Path.GetFileName(file)));
        File.WriteAllText(At(_mine, "HB_Orchestration.bat"), $"@echo off\r\n<nul set /p \"=%*|\">>\"%~dp0calls.txt\"\r\necho [맞춤] %1\r\nif \"%1\"==\"publish\" exit /b {publishFails}\r\nexit /b 0\r\n");

        var real = RealBatch();
        var part = real[real.IndexOf("\r\n:match_orchestration", StringComparison.Ordinal)..real.IndexOf("rem %1 = port", StringComparison.Ordinal)];
        var test = Path.Combine(chat, "test.bat");
        File.WriteAllText(test, "@echo off\r\nchcp 65001 >nul\r\nset \"HB_SETTINGS_UPDATE=\"\r\ncall :match_orchestration\r\n"
            + "echo OUTDATED=%HB_OUTDATED%;%HB_SETTINGS_UPDATE%;\r\nexit /b 0\r\n" + part);
        var start = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{test}\"\"") { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        start.Environment["DESK_EXE"] = Path.Combine(app, "HB.Chat.Desktop.exe");
        start.Environment["LOCALAPPDATA"] = Path.Combine(_dir, "local");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        var made = At(_mine, "calls.txt");
        Assert.Equal(calls, File.Exists(made) ? File.ReadAllText(made).Replace(" |", "|") : "");
        var log = calls.Contains("settings", StringComparison.Ordinal) ? Path.Combine(_dir, "local", "HB_Orchestration", "settings-update.log") : "";
        Assert.Contains($"OUTDATED={outdated};{log};", output);
        if (log.Length > 0) Assert.Equal(["settings"], Matched.Read(outdated, File.ReadAllText(log)).Followed);
    }

    private RepoLayout Layout => new("", "", Path.Combine(_mine, "Orchestration", "HB_Orchestration"), "");

    private RepoUpdate Update(string? git = null) => new(Layout, git);

    /// <summary>원격에 커밋 하나 (경로는 HB_Orchestration 폴더 기준).</summary>
    private void Commit(string title, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files) Write(_remote, path, text);
        Git(_remote, "add", "-A");
        Git(_remote, "commit", "-q", "-m", title);
    }

    /// <summary>게시된 서버 흉내: 이 시험 dll의 제품 버전에서 커밋만 바꾼다. config면 모드 · 에이전트 설정도 지금 원본으로 맞춘 것으로.</summary>
    private void Published(string commit, bool config = true)
    {
        var source = typeof(RepoUpdateTests).Assembly.Location;
        var built = RepoUpdate.BuiltCommit(source);
        Assert.NotNull(built);
        var (bytes, from, to) = (File.ReadAllBytes(source), Encoding.Unicode.GetBytes(built), Encoding.Unicode.GetBytes(commit));
        for (var at = bytes.AsSpan().IndexOf(from); at >= 0; at = bytes.AsSpan().IndexOf(from)) to.CopyTo(bytes, at);
        Directory.CreateDirectory(_publish);
        File.WriteAllBytes(Path.Combine(_publish, "HB.Orchestration.Mcp.dll"), bytes);
        Assert.Equal(commit, RepoUpdate.BuiltCommit(Path.Combine(_publish, "HB.Orchestration.Mcp.dll")));
        if (!config) return;
        Directory.CreateDirectory(Path.Combine(_publish, ".config-baseline", "followed"));
        foreach (var name in (string[])["modes.json", @".config-baseline\followed\modes.json"]) File.Copy(At(_mine, Modes), Path.Combine(_publish, name), overwrite: true);
        foreach (var name in (string[])["appsettings.json", @".config-baseline\appsettings.json", @".config-baseline\followed\appsettings.json"]) File.Copy(At(_mine, Settings), Path.Combine(_publish, name), overwrite: true);
    }

    private static string At(string repo, string path) => Path.Combine(repo, "Orchestration", "HB_Orchestration", path);
    private static string Read(string repo, string path) => File.ReadAllText(At(repo, path));

    private static void Write(string repo, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(repo, path))!);
        File.WriteAllText(At(repo, path), text);
    }

    private static string Head(string repo) => Git(repo, "rev-parse", "HEAD");

    private static string Git(string dir, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in (string[])["-c", "user.name=t", "-c", "user.email=t@example.com", .. args]) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return output;
    }
}
