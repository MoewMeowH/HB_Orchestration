using HB.Chat;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HB.Chat.Tests;

/// <summary>밖의 AI가 쓰는 읽기 도구: 무엇이 보이고 무엇이 막히는지, 나눠 주기, 진짜로 띄웠을 때.</summary>
public sealed class OutsideFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-outside-files-" + Guid.NewGuid().ToString("N"));
    private readonly string _ws;

    public OutsideFilesTests()
    {
        _ws = Directory.CreateDirectory(Path.Combine(_dir, "ws")).FullName;
        Put("src/Player.cs", "class Player\n{\n    public int Hp = 137;\n}\n");
        Put(".env", "KEY=SECRET");
        Put("appsettings.Local.json", "SECRET");
        Put("src/id_rsa", "SECRET");
        File.WriteAllText(Path.Combine(_dir, "outside.txt"), "SECRET");
    }

    public void Dispose() => ChatApp.DeleteFolder(_dir);

    private void Put(string rel, string text)
    {
        var path = Path.Combine(_ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void InGit(string ignore)
    {
        TestGit.Init(_ws);
        Put(".gitignore", ignore);
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task Reads_FindsAndLists_ByRelativePath()
    {
        var folder = new OutsideFolder(_ws);
        Assert.Equal(["src/Player.cs"], Lines(await folder.ListAsync()));
        Assert.Equal("1\tclass Player\n2\t{\n3\t    public int Hp = 137;\n4\t}\n", await folder.ReadAsync("src/Player.cs"));
        Assert.Equal(await folder.ReadAsync("src/Player.cs"), await folder.ReadAsync(@".\SRC\player.cs"));
        Assert.Equal("src/Player.cs:3: public int Hp = 137;\n", await folder.SearchAsync("hp = "));
        Assert.Equal("찾지 못했어요.", await folder.SearchAsync("hp = ", "docs/"));
        Assert.Equal("그런 파일이 없어요.", await folder.ListAsync("없는"));
        Assert.DoesNotContain(_dir, await folder.ListAsync() + await folder.SearchAsync("class"));
    }

    [Fact]
    public async Task Outside_Links_AndSecrets_AreRefused()
    {
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", Path.Combine(_ws, "link"), _dir]) { CreateNoWindow = true, UseShellExecute = false })!) p.WaitForExit();
        var folder = new OutsideFolder(_ws);
        foreach (var bad in new[] { "../outside.txt", "src/../../outside.txt", Path.Combine(_dir, "outside.txt"), "link/outside.txt", ".env", "appsettings.Local.json", "src/id_rsa", ".env.", ".env::$DATA", "APPSET~1.JSO", "없는.txt", "" })
            Assert.Equal(OutsideFolder.NotHere, await folder.ReadAsync(bad));
        Assert.Equal(["src/Player.cs"], Lines(await folder.ListAsync()));
        Assert.Equal("찾지 못했어요.", await folder.SearchAsync("SECRET"));
        Directory.Delete(Path.Combine(_ws, "link"));
    }

    [Fact]
    public async Task IgnoredFiles_AreHidden_ExceptDocs()
    {
        InGit("docs/\nlogs/\npackages/\n");
        Put("docs/plans/a.md", "계획");
        Put("docs/.env", "SECRET");
        Put("src/docs/b.md", "안쪽 문서");
        Put("logs/run.log", "SECRET");
        Put("logs/docs/c.md", "SECRET");
        Put("packages/x/docs/d.md", "SECRET");
        var folder = new OutsideFolder(_ws);
        Assert.Equal([".gitignore", "docs/plans/a.md", "src/docs/b.md", "src/Player.cs"], Lines(await folder.ListAsync()));
        Assert.Equal("1\t계획\n", await folder.ReadAsync("docs/plans/a.md"));
        foreach (var bad in new[] { "docs/.env", "logs/run.log", "logs/docs/c.md", "packages/x/docs/d.md", ".git/config" }) Assert.Equal(OutsideFolder.NotHere, await folder.ReadAsync(bad));
        Assert.Equal("찾지 못했어요.", await folder.SearchAsync("SECRET"));
    }

    [Fact]
    public async Task LongResults_ComeInParts()
    {
        Put("long.txt", string.Concat(Enumerable.Range(1, 3000).Select(i => $"줄 {i} 같은 글\n")));
        Put("wide.txt", new string('x', OutsideFolder.MaxChars * 2) + "\n끝");
        for (var i = 0; i < 900; i++) Put($"many/아주_긴_이름의_파일_{i:0000}.txt", "");
        var folder = new OutsideFolder(_ws);

        var read = "";
        var (parts, start) = (0, 1);
        for (; start > 0; parts++)
        {
            var part = await folder.ReadAsync("long.txt", start);
            Assert.True(part.Length < OutsideFolder.MaxChars + 100);
            read += part;
            start = part.Split("start=") is [_, var next] ? int.Parse(next) : 0;
        }
        Assert.InRange(parts, 2, 10);
        foreach (var i in new[] { 1, 1500, 3000 }) Assert.Contains($"{i}\t줄 {i} 같은 글\n", read);
        Assert.Equal("모두 3000줄이에요.", await folder.ReadAsync("long.txt", 3001));
        Assert.EndsWith("이어 읽기: start=2", await folder.ReadAsync("wide.txt"));
        Assert.Equal("2\t끝\n", await folder.ReadAsync("wide.txt", 2));
        Assert.Contains("filter로 좁히세요", await folder.ListAsync("many/"));
        var hits = await folder.SearchAsync("같은 글");
        Assert.Equal(OutsideFolder.MaxHits + 1, Lines(hits).Length);
        Assert.Contains("더 있어요", hits);
    }

    /// <summary>진짜 실행 파일을 stdio로 띄운다 — 앱이 켜지지 않고, 폴더는 환경 변수로만 받는다.</summary>
    [Fact]
    public async Task Program_ServesReadOnlyTools_OnlyWithAFolder()
    {
        InGit("logs/\n"); // git이 도구의 stdin을 물려받으면 답하지 않는다
        async Task<McpClient> OpenAsync(string? folder) => await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Name = "t", Command = OutsideFiles.Exe, Arguments = [OutsideFiles.Command], EnvironmentVariables = new Dictionary<string, string?> { [OutsideFiles.FolderVariable] = folder },
        }));
        await using (var client = await OpenAsync(_ws))
        {
            var tools = await client.ListToolsAsync();
            Assert.Equal(["list_files", "read_file", "search_text"], tools.Select(t => t.Name).Order());
            Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
            async Task<string> CallAsync(string tool, string name, string value) =>
                ((TextContentBlock)(await client.CallToolAsync(tool, new Dictionary<string, object?> { [name] = value })).Content.Single()).Text;
            Assert.Contains("Hp = 137", await CallAsync("read_file", "path", "src/Player.cs"));
            Assert.Equal(OutsideFolder.NotHere, await CallAsync("read_file", "path", ".env"));
        }
        await using (var none = await OpenAsync(null)) Assert.Empty(await none.ListToolsAsync());
    }
}
