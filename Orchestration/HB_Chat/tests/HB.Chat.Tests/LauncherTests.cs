using System.Net;
using HB.Chat;
using HB.Chat.Pages;

namespace HB.Chat.Tests;

/// <summary>우클릭 메뉴의 "열기": 무엇을 어떤 인자로 띄우는지와 거절하는 것. 진짜 창은 띄우지 않는다 (<see cref="ChatApp.Opened"/>).</summary>
public sealed class LauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hbchat-launch-" + Guid.NewGuid().ToString("N")[..12]);
    private static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public void Dispose() => ChatApp.DeleteFolder(_root);

    private string Write(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Theory]
    [InlineData(@"C:\a b\한글, 쉼표;", "\"C:\\a b\\한글, 쉼표;\"", "-d \"C:\\a b\\한글, 쉼표\\;\"")]
    [InlineData(@"D:\", @"""D:\""", @"-d ""D:\\""")] // 드라이브 루트 — 탐색기는 적힌 그대로, 터미널은 끝의 \가 닫는 따옴표를 먹지 않게
    public void Folder_IsQuoted(string folder, string explorer, string terminal)
    {
        Assert.Equal(new Launcher.Call(Explorer, explorer), Launcher.OpenFolder(folder));
        Assert.Equal(new Launcher.Call("wt.exe", terminal), Launcher.OpenTerminal("wt.exe", folder));
    }

    [Fact]
    public void File_IsSelectedByLiteralArgument() =>
        Assert.Equal(new Launcher.Call(Explorer, "/select,\"C:\\a b\\한글, 쉼표;.cs\""), Launcher.ShowFile(@"C:\a b\한글, 쉼표;.cs"));

    [Fact]
    public void Rider_GetsSolutionAndLine()
    {
        var file = Write("ws", "src", "a b.cs");
        var ws = Path.Combine(_root, "ws");
        Assert.Equal($"--line 12 \"{file}\"", Launcher.OpenRider("r.exe", ws, file, 12).Args);
        Assert.Equal($"\"{file}\"", Launcher.OpenRider("r.exe", ws, file, null).Args);
        Assert.Equal($"\"{file}\"", Launcher.OpenRider("r.exe", ws, file, 0).Args);
        var sln = Write("ws", "One.sln");
        Assert.Equal($"\"{sln}\" --line 12 \"{file}\"", Launcher.OpenRider("r.exe", ws, file, 12).Args);
    }

    [Fact]
    public void Solution_NearestInsideWorkspace()
    {
        var file = Write("ws", "game", "src", "a.cs");
        var ws = Path.Combine(_root, "ws");
        string? Found() => Launcher.Solution(ws, file) is { } s ? Path.GetRelativePath(_root, s).Replace('\\', '/') : null;

        Write("Outside.sln");
        Assert.Null(Found()); // 작업 폴더 밖으로는 올라가지 않는다
        Write("ws", "a.slnf");
        Assert.Null(Found());
        Write("ws", "Top.slnx");
        Assert.Equal("ws/Top.slnx", Found());
        Write("ws", "game", "Other.sln");
        Assert.Equal("ws/game/Other.sln", Found()); // 가까운 쪽
        Write("ws", "game", "Third.sln");
        Assert.Null(Found()); // 여럿인데 폴더 이름과 같은 것이 없다 — 아무것이나 고르지 않는다
        Write("ws", "game", "Game.sln");
        Assert.Equal("ws/game/Game.sln", Found());
        Write("ws", "game", "Game.slnx");
        Assert.Equal("ws/game/Game.slnx", Found());
    }

    /// <summary>.slnx로 옮기고 .sln을 남겨 둔 폴더 — 한 솔루션이다. 새 쪽(.slnx)을 연다.</summary>
    [Fact]
    public void Solution_SameNamePairIsOne()
    {
        var file = Write("ws", "a.cs");
        Write("ws", "App.sln");
        var newer = Write("ws", "app.slnx");
        Assert.Equal(newer, Launcher.Solution(Path.Combine(_root, "ws"), file));
    }

    [Fact]
    public void Rider_ToolboxThenNewestInstall()
    {
        var (local, programs) = (Path.Combine(_root, "local"), Path.Combine(_root, "pf"));
        Assert.Null(Launcher.Rider(local, programs));
        Write("pf", "JetBrains", "JetBrains Rider 2026.3", "bin", "other.exe"); // 지우고 남은 폴더
        Write("pf", "JetBrains", "JetBrains Rider 2025.10", "bin", "rider64.exe");
        Write("pf", "JetBrains", "JetBrains Rider 2025.9.1", "bin", "rider64.exe");
        Assert.Equal(Path.Combine(programs, "JetBrains", "JetBrains Rider 2025.10", "bin", "rider64.exe"), Launcher.Rider(local, programs));
        var toolbox = Write("local", "Programs", "Rider", "bin", "rider64.exe");
        Assert.Equal(toolbox, Launcher.Rider(local, programs));
    }

    /// <summary>변경 목록의 경로는 저장소 루트 기준이라, 작업 폴더가 하위 폴더면 화면이 맞출 수 있게 그 자리를 준다.</summary>
    [Fact]
    public void Changes_TellWhereWorkFolderIs()
    {
        static string? Under(string? root, string? folder) => ChangesJson.From(new ChangesView(root, null, [], [], []), folder).Under;
        Assert.Equal("", Under(@"C:\repo", @"C:\repo"));
        Assert.Equal("src/game", Under(@"C:\repo", @"C:\repo\src\game"));
        Assert.Equal("src/game", Under(@"C:\repo", @"C:\repo\src\game\")); // 설정에 적은 그대로 온다
        Assert.Equal("src/game", Under(@"C:\repo", "C:/repo/src/game/"));
        Assert.Equal("", Under(@"C:\repo", @"C:\repo\"));
        Assert.Equal("..a", Under(@"C:\repo", @"C:\repo\..a"));
        Assert.Null(Under(@"C:\repo", @"C:\other"));
        Assert.Null(Under(@"C:\repo", @"D:\repo"));
        Assert.Null(Under(null, @"C:\repo"));
        Assert.Null(Under(@"C:\repo", null));
    }

    [Fact]
    public async Task Launch_OpensRoomFolderAndFiles()
    {
        using var app = new ChatApp();
        using var client = new AppClient(app);
        var ws = Path.Combine(app.Dir, "ws");
        var tree = Path.Combine(app.Dir, "tree");
        Directory.CreateDirectory(Path.Combine(ws, "src"));
        Directory.CreateDirectory(tree);
        var file = Path.Combine(ws, "src", "a.cs");
        File.WriteAllText(file, "x");
        var room = app.Room("열기");
        var worktree = app.Room("워크트리");
        app.Store.Update(worktree.Id, r => r with { Worktree = new WorktreeRef("w", tree, null, "hbchat/w", "c", ws, Path.Combine(ws, ".git")) });

        async Task<Launcher.Call> Open(Room r, string what, string? path = null, int? line = null)
        {
            var (code, text) = await client.PostAsync($"/Room/{r.Id}?handler=Launch", ("what", what), ("path", path ?? ""), ("line", line?.ToString() ?? ""));
            Assert.True(code == HttpStatusCode.OK, text);
            Assert.True(app.Opened.TryDequeue(out var call));
            Assert.Empty(app.Opened);
            return call;
        }
        Assert.Equal(Launcher.OpenFolder(ws), await Open(room, "work"));
        Assert.Equal(Launcher.OpenFolder(tree), await Open(worktree, "work"));
        Assert.Equal(Launcher.OpenFolder(ws), await Open(worktree, "root"));
        Assert.Equal(Launcher.OpenTerminal(app.Terminal!, tree), await Open(worktree, "terminal"));
        Assert.Equal(Launcher.ShowFile(file), await Open(room, "file", "src/a.cs"));
        Assert.Equal(new Launcher.Call(app.Rider!, $"--line 3 \"{file}\""), await Open(room, "rider", "src/a.cs", 3));
        var secret = Path.Combine(ws, ".env"); // 화면에는 보이지 않는 파일도 이 PC의 프로그램으로는 연다
        File.WriteAllText(secret, "KEY=1");
        Assert.Equal(Launcher.ShowFile(secret), await Open(room, "file", ".env"));

        Assert.Equal(new WorkFoldersJson(tree, ws), await client.GetAsync<WorkFoldersJson>($"/Room/{worktree.Id}?handler=WorkFoldersJson"));
        var side = await client.GetAsync<SideJson>("/?handler=SideJson");
        Assert.True(side is { Terminal: true, Rider: true });
        (app.Terminal, app.Rider) = (null, null);
        side = await client.GetAsync<SideJson>("/?handler=SideJson");
        Assert.True(side is { Terminal: false, Rider: false });
    }

    [Fact]
    public async Task Launch_Refuses()
    {
        using var app = new ChatApp();
        using var client = new AppClient(app);
        var ws = Path.Combine(app.Dir, "ws");
        File.WriteAllText(Path.Combine(app.Dir, "outside.txt"), "x");
        File.WriteAllText(Path.Combine(ws, "a.cs"), "x");
        var room = app.Room("거절");
        async Task Refused(string id, HttpStatusCode want, string why, string what, string? path = null)
        {
            var (code, text) = await client.PostAsync($"/Room/{id}?handler=Launch", ("what", what), ("path", path ?? ""));
            Assert.True(code == want && text.Contains(why), $"{what} {path}: {code} {text}");
            Assert.Empty(app.Opened);
        }
        foreach (var what in new[] { "file", "rider" })
            foreach (var path in new[] { "../outside.txt", Path.Combine(app.Dir, "outside.txt"), "none.cs", "", "C:/Windows/win.ini" })
                await Refused(room.Id, HttpStatusCode.BadRequest, "작업 폴더에 없는 파일", what, path);
        await Refused(room.Id, HttpStatusCode.BadRequest, "무엇을 열지", "cmd");
        await Refused(room.Id, HttpStatusCode.BadRequest, "무엇을 열지", "");
        await Refused("000000000000", HttpStatusCode.NotFound, "", "work");
        foreach (var why in new Exception[] { new System.Runtime.InteropServices.COMException("서버 실행 실패"), new Microsoft.CSharp.RuntimeBinder.RuntimeBinderException("null 참조"), new InvalidCastException("캐스트") })
        {
            app.OpenFails = why; // 셸 COM은 실패 모양이 여럿이다
            await Refused(room.Id, HttpStatusCode.BadRequest, "Windows가 열지 못했어요: " + why.Message, "work");
        }
        app.OpenFails = new TimeoutException();
        await Refused(room.Id, HttpStatusCode.BadRequest, "늦게 열릴 수 있으니", "work");
        app.OpenFails = null;
        (app.Terminal, app.Rider) = (null, null);
        await Refused(room.Id, HttpStatusCode.BadRequest, "터미널을 찾지 못했어요", "terminal");
        await Refused(room.Id, HttpStatusCode.BadRequest, "Rider를 찾지 못했어요", "rider", "a.cs");

        var gone = app.Room("등록이 지워진 폴더");
        app.Store.Update(gone.Id, r => r with { Workspace = "gone" });
        foreach (var what in new[] { "work", "root", "terminal", "file" }) await Refused(gone.Id, HttpStatusCode.BadRequest, "작업 폴더를 찾지 못했어요", what, "a.cs");
        Assert.Equal(new WorkFoldersJson(null, null), await client.GetAsync<WorkFoldersJson>($"/Room/{gone.Id}?handler=WorkFoldersJson"));

        app.Store.Update(room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        await Refused(room.Id, HttpStatusCode.BadRequest, "휴지통", "work");
    }
}
