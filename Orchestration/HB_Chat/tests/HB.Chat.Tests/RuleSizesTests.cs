using System.Diagnostics;
using System.Text;
using HB.Chat;
using HB.Chat.Pages;

namespace HB.Chat.Tests;

/// <summary>늘 실리는 글의 크기: 어떤 파일을 세는지 (이름과 크기만).</summary>
public sealed class RuleSizesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-rules-" + Guid.NewGuid().ToString("N")[..12]);
    private string Home => Path.Combine(_dir, "home");
    private string Repo => Path.Combine(_dir, "up", "repo");

    public RuleSizesTests()
    {
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static void Put(string dir, string name, string text)
    {
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// <summary>시험 폴더 안의 것만 (임시 폴더 위쪽에 진짜 CLAUDE.md가 있을 수 있다).</summary>
    private RuleSizesJson Claude(string? dir = null) => RuleSizes.Claude(dir ?? Repo, Home, "방 규칙");

    private static List<string> Names(RuleSizesJson sizes) => [.. sizes.Files.Select(f => f.Name).Where(n => !n.StartsWith("../../../"))];

    [Fact]
    public void Claude_CountsParentsImportsAndRules()
    {
        Put(Home, "CLAUDE.md", "개인");
        Put(Path.GetDirectoryName(Repo)!, "CLAUDE.md", "위");
        Put(Repo, "CLAUDE.md", "본문 @PROJECT.md 와 @MISSING.md\n<!-- @COMMENT.md -->\n`@CODE.md`\n```\n@BLOCK.md\n```\n");
        Put(Repo, "PROJECT.md", "@docs/DEEP.md\n@CLAUDE.md");
        Put(Repo, "docs/DEEP.md", "깊은 글");
        foreach (var name in new[] { "COMMENT.md", "CODE.md", "BLOCK.md", "AGENTS.md", "sub/CLAUDE.md" }) Put(Repo, name, "안 실림");
        Put(Repo, "CLAUDE.local.md", "로컬");
        Put(Repo, ".claude/CLAUDE.md", "점");
        Put(Repo, ".claude/rules/a.md", "늘");
        Put(Repo, ".claude/rules/b.md", "---\npaths:\n  - src/**\n---\n가끔");

        var sizes = Claude();

        Assert.Equal(["내 지침 (~/.claude/CLAUDE.md)", "../CLAUDE.md", "CLAUDE.md", "PROJECT.md", "docs/DEEP.md", ".claude/CLAUDE.md", "CLAUDE.local.md",
            ".claude/rules/a.md", "방 규칙 (어림)"], Names(sizes));
        Assert.Equal(Encoding.UTF8.GetByteCount("깊은 글"), sizes.Files.Single(f => f.Name == "docs/DEEP.md").Bytes);
        Assert.Equal(sizes.Files.Sum(f => f.Bytes), sizes.Bytes);
        Assert.Equal((long)(sizes.Bytes / 2.1), sizes.Tokens);
    }

    [Fact]
    public void Claude_DoesNotCountImportsOutsideTheFolder_OrFollowHugeFiles()
    {
        Put(_dir, "secret.md", "밖의 글");
        Put(Repo, "CLAUDE.md", $"@../../secret.md @{Path.Combine(_dir, "secret.md")} @//server/share/x.md @HUGE.md");
        Put(Repo, "HUGE.md", "@NEXT.md " + new string('a', 1024 * 1024));
        Put(Repo, "NEXT.md", "다음");

        var sizes = Claude();

        Assert.Equal(["CLAUDE.md", "../../secret.md", "HUGE.md", "방 규칙 (어림)"], Names(sizes));
        var outside = sizes.Files.Single(f => f.Name == "../../secret.md");
        Assert.Equal(0, outside.Bytes);
        Assert.NotNull(outside.Note);
        Assert.NotNull(sizes.Files.Single(f => f.Name == "HUGE.md").Note);
    }

    /// <summary>위쪽 폴더의 지침이 불러온 것도 작업 폴더 밖이면 세지 않는다. 밖이라 뺀 파일이 뒤에 제 차례로 나오면 센다.</summary>
    [Fact]
    public void Claude_JudgesImportsByTheWorkFolder()
    {
        Put(Home, "CLAUDE.md", $"@{Path.Combine(Repo, "CLAUDE.md")}");
        Put(Path.GetDirectoryName(Repo)!, "CLAUDE.md", "@shared/guide.md @repo/PROJECT.md");
        Put(Path.GetDirectoryName(Repo)!, "shared/guide.md", "밖");
        Put(Repo, "PROJECT.md", "안");
        Put(Repo, "CLAUDE.md", "본문");

        var sizes = Claude();

        Assert.Equal(["내 지침 (~/.claude/CLAUDE.md)", "../CLAUDE.md", "../shared/guide.md", "PROJECT.md", "CLAUDE.md", "방 규칙 (어림)"], Names(sizes));
        Assert.Equal(["../shared/guide.md"], sizes.Files.Where(f => f.Note is not null).Select(f => f.Name));
    }

    [Fact]
    public void Claude_DoesNotCountComments()
    {
        Put(Repo, "CLAUDE.md", "앞<!-- 사람용\n설명 -->뒤 `<!-- 글자 -->`");
        Assert.Equal(Encoding.UTF8.GetByteCount("앞뒤 `<!-- 글자 -->`"), Claude().Files.Single(f => f.Name == "CLAUDE.md").Bytes);
    }

    [Fact]
    public void Claude_DoesNotLookIntoALinkedRulesFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        Put(_dir, "out/a.md", "밖");
        Directory.CreateDirectory(Path.Combine(Repo, ".claude"));
        var link = Path.Combine(Repo, ".claude", "rules");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, Path.Combine(_dir, "out")]) { CreateNoWindow = true, UseShellExecute = false })!) p.WaitForExit();

        var sizes = Claude();
        Directory.Delete(link); // 링크만 — 남으면 시험 폴더를 지우지 못한다

        Assert.Equal([".claude/rules", "방 규칙 (어림)"], Names(sizes));
        Assert.Equal(0, sizes.Files[^2].Bytes);
    }

    /// <summary>설정의 작업 폴더는 "F:/AI/…"처럼 /로 적히거나 끝에 구분자가 붙을 수 있다.</summary>
    [Fact]
    public void Folder_MayBeWrittenWithSlashes()
    {
        Put(Repo, "CLAUDE.md", "@PROJECT.md");
        Put(Repo, "PROJECT.md", "본문");
        Put(Repo, ".git", "gitdir: x");
        Put(Repo, "AGENTS.md", "지침");
        var slashes = Repo.Replace('\\', '/') + "/";
        Assert.Equal(["CLAUDE.md", "PROJECT.md", "방 규칙 (어림)"], Names(Claude(slashes)));
        Assert.All(Claude(slashes).Files, f => Assert.Null(f.Note));
        Assert.Equal(["AGENTS.md", "방 규칙 (어림)"], RuleSizes.Codex(slashes, Home, "규칙").Files.Select(f => f.Name));
    }

    [Fact]
    public void Claude_WithoutFolder_CountsOnlyMineAndRoomRules() =>
        Assert.Equal(["방 규칙 (어림)"], RuleSizes.Claude(null, Home, "규칙").Files.Select(f => f.Name));

    /// <summary>세션 기록 폴더가 드라이브 루트면 개인 지침 자리를 모른다 — 그것만 빠진다.</summary>
    [Fact]
    public void Claude_WithoutAPersonalFolder_CountsTheRest()
    {
        Put(Repo, "CLAUDE.md", "본문");
        var home = Path.GetDirectoryName(new ChatOptions { ClaudeProjectsDir = @"Q:\" }.TasksRoot);
        Assert.Null(home);
        Assert.Equal(["CLAUDE.md", "방 규칙 (어림)"], Names(RuleSizes.Claude(Repo, home, "규칙")));
    }

    [Fact]
    public void Codex_CountsFromRepoRoot_AndStopsAt32KB()
    {
        Put(Home, "AGENTS.md", "개인");
        Put(Path.GetDirectoryName(Repo)!, "AGENTS.md", "저장소 밖");
        Put(Repo, ".git", "gitdir: x"); // 워크트리는 .git이 파일
        Put(Repo, "AGENTS.md", new string('a', 32 * 1024 - 10));
        Put(Repo, "sub/AGENTS.md", "안 실림");
        Put(Repo, "sub/AGENTS.override.md", new string('b', 100));

        var sizes = RuleSizes.Codex(Path.Combine(Repo, "sub"), Home, "규칙");

        Assert.Equal(["내 지침 (~/.codex/AGENTS.md)", "../AGENTS.md", "AGENTS.override.md", "방 규칙 (어림)"], sizes.Files.Select(f => f.Name));
        Assert.Equal((10, true), (sizes.Files[2].Bytes, sizes.Files[2].Note is not null));
        Assert.Null(sizes.Tokens);
    }

    [Fact]
    public void Codex_OutsideARepo_CountsOnlyTheWorkFolder()
    {
        Put(Path.GetDirectoryName(Repo)!, "AGENTS.md", "위");
        Put(Repo, "AGENTS.md", "여기");
        Assert.Equal(["AGENTS.md", "방 규칙 (어림)"], RuleSizes.Codex(Repo, Home, "규칙").Files.Select(f => f.Name));
    }
}

/// <summary>방 정보 JSON의 크기 — 방 종류마다 그 방이 읽는 파일로.</summary>
public sealed class RoomRuleSizesTests(ChatApp app) : IClassFixture<ChatApp>
{
    [Fact]
    public async Task InfoJson_ShowsSizesPerConductor()
    {
        File.WriteAllText(Path.Combine(app.Dir, "ws", "CLAUDE.md"), "클로드 지침");
        File.WriteAllText(Path.Combine(app.Dir, "ws", "AGENTS.md"), "코덱스 지침");
        using var client = new AppClient(app);
        async Task<RuleSizesJson> Rules(Room r) => (await client.GetAsync<RoomInfoJson>($"/Room/{r.Id}?handler=InfoJson")).Rules;

        var claude = await Rules(app.Store.Create("ws", PermissionLevel.App, "opus", "앱 방"));
        Assert.Contains(claude.Files, f => f.Name == "CLAUDE.md" && f.Bytes == Encoding.UTF8.GetByteCount("클로드 지침"));
        Assert.DoesNotContain(claude.Files, f => f.Name == "AGENTS.md");
        Assert.True(claude.Files[^1].Bytes > 1000); // 방 규칙
        Assert.NotNull(claude.Tokens);

        var codex = await Rules(app.Store.Create("ws", PermissionLevel.Read, "gpt-test", "코덱스 방", shape: r => r with { Engine = RoomEngines.Codex }));
        Assert.Contains(codex.Files, f => f.Name == "AGENTS.md");
        Assert.DoesNotContain(codex.Files, f => f.Name == "CLAUDE.md");
        Assert.Null(codex.Tokens);
    }
}
