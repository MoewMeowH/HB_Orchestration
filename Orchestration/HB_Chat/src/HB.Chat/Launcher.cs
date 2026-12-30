using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace HB.Chat;

/// <summary>
/// 방의 폴더 · 파일을 이 PC의 프로그램으로 연다 (우클릭 메뉴). 여는 것은 탐색기 · Windows 터미널 · Rider 셋뿐이고, 무엇을 어떻게 띄울지는 여기서만 정한다.
/// 앱이 직접 띄우지 않고 바탕 화면 탐색기에게 부탁한다 — 앱이 띄운 것은 앱의 Job에 들어 앱을 끌 때 같이 꺼지고, 앱의 환경 변수(CONFIGURATION 등)도 물려받는다.
/// </summary>
public sealed class Launcher
{
    /// <summary>띄울 프로그램과 인자 (적힌 글자 그대로).</summary>
    public sealed record Call(string Exe, string Args);

    /// <summary>실제로 여는 부품 — 시험은 진짜 창을 띄우지 않게 바꿔 끼운다.</summary>
    internal Func<Call, Task> Run { get; init; } = RunAsync;
    internal Func<string?> FindTerminal { get; init; } = Terminal;
    internal Func<string?> FindRider { get; init; } = () => Rider(LocalAppData, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    /// <summary>연다. 열지 못했으면 그 까닭.</summary>
    internal async Task<string?> TryRunAsync(Func<Call> call)
    {
        try { await Run(call()); return null; }
        catch (TimeoutException) { return "탐색기가 답하지 않아요. 늦게 열릴 수 있으니 조금 기다려 보세요."; }
        catch (Exception ex) { return "Windows가 열지 못했어요: " + ex.Message; } // 셸 COM(dynamic)은 실패 모양이 여럿이다 — COM · 바인더 · 캐스트 · 인자 예외
    }

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>폴더. 경로를 바로 "열기" 하면 옆에 있는 같은 이름의 .bat이 실행된다(실측) — 늘 탐색기에 넘긴다.
    /// 탐색기는 인자를 스스로 풀어 '\\'로 늘린 드라이브 루트("D:\\")를 모르고 '문서'를 연다(실측) — 적힌 그대로 준다.</summary>
    public static Call OpenFolder(string folder) => new(Explorer, $"\"{folder}\"");

    /// <summary>파일을 고른 채로 그 폴더. 따옴표는 이 자리에 있어야 한다 — 인자 전체를 감싸면 '문서' 폴더가 열린다(실측).</summary>
    public static Call ShowFile(string file) => new(Explorer, $"/select,\"{file}\"");

    /// <summary>Windows 터미널. ';'은 따옴표 안에서도 명령을 나누는 글자라 '\;'로 쓴다(실측).</summary>
    public static Call OpenTerminal(string exe, string folder) => new(exe, "-d " + Quote(folder).Replace(";", @"\;"));

    /// <summary>Rider의 그 줄. 솔루션을 같이 주지 않으면 꺼져 있던 Rider가 파일의 폴더를 새 프로젝트로 연다(실측).</summary>
    public static Call OpenRider(string exe, string folder, string file, int? line) =>
        new(exe, string.Join(' ', new[] { Solution(folder, file) is { } sln ? Quote(sln) : null, line is > 0 ? $"--line {line}" : null, Quote(file) }.OfType<string>()));

    /// <summary>끝의 '\'는 닫는 따옴표를 글자로 만든다 (드라이브 루트) — 하나 더 붙인다.</summary>
    private static string Quote(string path) => $"\"{path}{(path.EndsWith('\\') ? "\\" : "")}\"";

    /// <summary>파일의 폴더에서 작업 폴더까지 올라가며 처음 만나는 솔루션. 한 폴더에 여럿이면 폴더와 이름이 같은 것, 그것도 없으면 null.
    /// 이름이 같은 .sln과 .slnx는 옮기고 남은 한 솔루션이다 — 새 쪽(.slnx).</summary>
    internal static string? Solution(string folder, string file)
    {
        for (var dir = Path.GetDirectoryName(file); dir is not null && WorkspaceStore.SameOrInside(dir, folder); dir = Path.GetDirectoryName(dir))
        {
            var found = Directory.EnumerateFiles(dir, "*.sln*").Where(f => Path.GetExtension(f).ToLowerInvariant() is ".sln" or ".slnx")
                .OrderByDescending(f => Path.GetExtension(f).Length).DistinctBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase).ToList();
            if (found.Count > 0)
                return found.Count == 1 ? found[0] : found.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static string? Terminal() => Path.Combine(LocalAppData, "Microsoft", "WindowsApps", "wt.exe") is var wt && File.Exists(wt) ? wt : null;

    /// <summary>Toolbox의 자리, 없으면 설치 파일의 자리 (판마다 폴더가 따로라 새 판).</summary>
    internal static string? Rider(string localAppData, string programFiles)
    {
        var exe = Path.Combine("bin", "rider64.exe");
        var toolbox = Path.Combine(localAppData, "Programs", "Rider", exe);
        if (File.Exists(toolbox)) return toolbox;
        const string name = "JetBrains Rider";
        var installs = Path.Combine(programFiles, "JetBrains");
        if (!Directory.Exists(installs)) return null;
        return Directory.EnumerateDirectories(installs, name + "*")
            .OrderByDescending(d => Version.TryParse(Path.GetFileName(d)[name.Length..].Trim(), out var v) ? v : new Version())
            .Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
    }

    private static Task RunAsync(Call call)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("탐색기로 여는 것은 Windows에서만 된다.");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { ViaExplorer(call); done.SetResult(); } catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "launcher" };
        thread.SetApartmentState(ApartmentState.STA); // 셸 COM
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(10)); // 탐색기가 멈춰 있을 때
    }

    /// <summary>바탕 화면을 그리는 탐색기를 찾아 그 프로세스가 띄우게 한다.</summary>
    [SupportedOSPlatform("windows")]
    private static void ViaExplorer(Call call)
    {
        const int desktop = 8, needDispatch = 1; // SWC_DESKTOP · SWFO_NEEDDISPATCH
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!; // ShellWindows
        object none = 0, root = 0;
        var handle = 0;
        var shell = windows.FindWindowSW(ref none, ref root, desktop, ref handle, needDispatch) ?? throw new COMException("바탕 화면 탐색기를 찾지 못했어요.");
        shell.Document.Application.ShellExecute(call.Exe, call.Args, "", "open", 1);
    }
}
