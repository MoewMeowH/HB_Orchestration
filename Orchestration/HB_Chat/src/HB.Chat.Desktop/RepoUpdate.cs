using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace HB.Chat.Desktop;

/// <summary>
/// 앱과 함께 맞출 것 가운데 지금 코드보다 옛 판인 것. 배치가 이 수를 더한 종료 코드로 받는다.
/// KeptModes는 맞출 것이 아니다 — 모드의 원본이 바뀌었지만 이 PC에서 고친 모드라 그대로 둔다고 알릴 것 (<see cref="RepoUpdate.PrepareAsync"/>만 낸다).
/// </summary>
[Flags]
public enum Outdated { None = 0, Server = 1, Modes = 2, Settings = 4, KeptModes = 8 }

/// <summary>
/// "새 판 받고 다시 켜기"의 git 쪽: 새 커밋이 있는지 보고, 받고, 무엇이 옛 판인지 가리고, 다시 켜진 뒤 남은 일을 찾는다. git CLI를 인자 목록으로(셸 없이) 부른다.
/// 받기는 배치(<see cref="RebuildCommand"/>)를 띄우기 전에 앱이 한다 — 도는 배치 파일이 바뀌면 cmd가 새 파일의 중간 줄부터 이어 돌린다 (실측).
/// 받는 곳은 지금 브랜치가 따라가는 원격 브랜치이고, 앞으로 감기(--ff-only)만 한다 — 내 PC에서 고친 파일과 겹치면 git이 아무것도 바꾸지 않고 멈춘다.
/// </summary>
/// <param name="git">시험용 git 실행 파일.</param>
public sealed class RepoUpdate(RepoLayout layout, string? git = null)
{
    /// <summary>배치가 빌드한 앱에 무엇이 옛 판인지 묻는 인자.</summary>
    public const string OutdatedFlag = "--outdated";

    private const int MaxTitles = 8;
    private const string Modes = "src/HB.Orchestration.Mcp/modes.json", Settings = "src/HB.Orchestration.Mcp/appsettings.json";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(15);

    /// <summary>원격을 기다리는 시간 (시험에서 줄인다).</summary>
    internal TimeSpan FetchTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 게시되는 서버의 소스 (HB_Orchestration 폴더 기준). 설정 둘은 게시가 덮지 않으므로 뺀다 — 그것만 바뀌면 게시할 것이 없다.
    /// </summary>
    private static readonly string[] ServerSource =
    [
        "src/HB.Orchestration.Mcp", "src/HB.Orchestration.Agents", "src/HB.Orchestration.Shared", "Directory.Build.props",
        ":(exclude)" + Modes, ":(exclude)" + Settings,
    ];

    /// <summary>배치가 빌드하는 앱 · 서버 둘의 소스 (HB_Orchestration 폴더 기준). 게시만 하는 MCP 서버 프로젝트는 뺀다.</summary>
    private static readonly string[] AppSource =
        ["../HB_Chat/src", "../HB_Chat/Directory.Build.props", "src", "Directory.Build.props", ":(exclude)src/HB.Orchestration.Mcp"];

    /// <summary>
    /// 새 판이 있는지 (원격을 읽는다). 받을 수 없으면 Error에 까닭 — 그때도 지금 코드로 다시 빌드할 수는 있다.
    /// builtCommit은 지금 도는 앱을 빌드한 커밋 — 받아 두고 빌드가 끊겼거나 손으로 받았으면 새 커밋이 없어도 옛 판이다.
    /// </summary>
    public async Task<UpdateCheck> CheckAsync(string? builtCommit, CancellationToken ct)
    {
        var head = await RunAsync(["rev-parse", "--verify", "HEAD"], ReadTimeout, ct);
        if (!head.Ok) return new("저장소를 읽지 못했어요.\n\n" + head.Error, builtCommit, 0, [], Outdated.None, false);
        var (error, commits) = await FetchAsync(ct);
        var titles = commits == 0 ? [] : (await RunAsync(["log", "--format=%s", $"--max-count={MaxTitles}", "HEAD..@{u}"], ReadTimeout, ct)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return new(error, builtCommit ?? head.Output, commits, titles, await OutdatedAsync(commits > 0 ? "@{u}" : "HEAD", ct),
            Stale: await MovedAsync(builtCommit, "HEAD", AppSource, ct));
    }

    /// <summary>원격을 읽고 받을 커밋 수를 센다. 받을 수 없으면 까닭과 0.</summary>
    private async Task<(string? Error, int Commits)> FetchAsync(CancellationToken ct)
    {
        var upstream = await RunAsync(["rev-parse", "--abbrev-ref", "@{u}"], ReadTimeout, ct);
        if (!upstream.Ok) return ("지금 브랜치가 따라가는 원격 브랜치가 없어서 새 판을 받을 수 없어요.\n\n" + upstream.Error, 0);
        var fetch = await RunAsync(["fetch", "--quiet"], FetchTimeout, ct);
        if (!fetch.Ok) return ("새 판이 있는지 보지 못했어요. 인터넷 연결을 확인해 주세요.\n\n" + fetch.Error, 0);
        var count = await RunAsync(["rev-list", "--left-right", "--count", "HEAD...@{u}"], ReadTimeout, ct);
        if (!count.Ok || count.Output.Split('\t') is not [var a, var b] || !int.TryParse(a, out var mine) || !int.TryParse(b, out var commits))
            return ("새 판이 몇 개인지 읽지 못했어요.\n\n" + count.Error, 0);
        return mine > 0 && commits > 0 ? ($"이 PC에만 있는 커밋이 {mine}개 있어서 새 판을 그대로 받을 수 없어요. 새 커밋 {commits}개와 직접 합쳐 주세요.", 0) : (null, commits);
    }

    /// <summary>
    /// 받아 둔 새 판으로 옮긴다. 못 옮기면 보여 줄 글 (그때는 아무것도 바뀌지 않는다), 옮겼으면 null.
    /// 시간 제한 · 취소가 없다 — 파일을 바꾸는 중에 끊으면 반만 새 판이 된다. 앱을 꺼도 git은 끝까지 간다.
    /// --no-autostash: 사용자 git 설정(merge.autoStash)이 켜져 있으면 겹쳐도 멈추지 않고 고친 파일에 충돌 표시를 써 넣는다 (실측).
    /// </summary>
    public async Task<string?> MergeAsync()
    {
        var merge = await RunAsync(["merge", "--ff-only", "--no-autostash", "--quiet", "@{u}"], Timeout.InfiniteTimeSpan, CancellationToken.None);
        if (merge.Ok) return null;
        // git은 겹친 파일을 탭으로 들여 적는다
        var files = merge.Error.Split('\n').Where(l => l.StartsWith('\t')).Select(l => "· " + l.Trim()).ToList();
        return files.Count == 0 ? "새 판을 받지 못했어요.\n\n" + merge.Error
            : "이 PC에서 고친 파일과 겹쳐서 받지 않았어요. 바뀐 것은 없어요.\n\n" + string.Join('\n', files)
              + "\n\n파일을 되돌리거나 다른 곳으로 옮긴 뒤 다시 눌러 주세요.";
    }

    /// <summary>받지 못했을 때 (<see cref="MergeAsync"/>의 글) 지금 코드로 다시 빌드할지 물을 것.</summary>
    public async Task<UpdateCheck> WithoutNewAsync(UpdateCheck found, string error, CancellationToken ct) =>
        found with { Error = error, Commits = 0, Titles = [], Outdated = await OutdatedAsync("HEAD", ct) };

    /// <summary>
    /// 다시 켜진 뒤 알릴 것. from은 앞 앱을 빌드한 커밋(모르면 null), builtCommit은 지금 도는 앱을 빌드한 커밋 —
    /// 지금 커밋과 다르면 빌드가 실패해 전에 빌드한 앱으로 켜진 것이다. 새 커밋이 없었으면 같으므로 배치가 알린 것(buildFailed)도 본다.
    /// attached · screenFailed: 새로 빌드하지 못한 서버 · 화면. matched: 배치가 맞춘 것.
    /// </summary>
    public async Task<UpdateResult> ResultAsync(string? from, string? builtCommit, IReadOnlyList<string> attached, bool buildFailed, bool screenFailed, Matched matched, CancellationToken ct)
    {
        from ??= "HEAD";
        var head = (await RunAsync(["rev-parse", "HEAD"], ReadTimeout, ct)).Output;
        int.TryParse((await RunAsync(["rev-list", "--count", from + "..HEAD"], ReadTimeout, ct)).Output, out var commits);
        var rules = (await RunAsync(["diff", "--name-only", from, "HEAD", "--", "project-files"], ReadTimeout, ct)).Output;
        var left = await OutdatedAsync("HEAD", ct);
        var batch = Quote(Path.Combine(layout.OrchestrationDir, "HB_Orchestration.bat"));

        var done = new List<string>();
        var matchedNow = matched.Before & ~left;
        if (matchedNow.HasFlag(Outdated.Server)) done.Add("오케스트레이션 서버를 새로 배포했어요. 열려 있는 다른 Claude 세션은 /mcp에서 다시 이어 주세요.");
        if (matchedNow.HasFlag(Outdated.Modes)) done.Add("모드를 새 판으로 바꿨어요.");
        if (matched.Followed.Count > 0) done.Add("에이전트 설정을 새 판에 맞췄어요.\n" + List(matched.Followed));

        var todo = new List<string>();
        if (attached.Count > 0) todo.Add($"{string.Join(" · ", attached)}는 따로 켠 것이라 아직 옛 판이에요. 그쪽을 껐다 켜 주세요.");
        if (screenFailed) todo.Add("화면을 빌드하지 못해서 전에 빌드한 화면을 써요. \"새 판 받고 다시 켜기\"를 한 번 더 누르면 열리는 창에서 까닭을 볼 수 있어요.");
        // 서버가 옛 판이면 배치가 나머지도 그대로 둔다
        if (left.HasFlag(Outdated.Server))
            todo.Add($"{Names(left)}{(left.HasFlag(Outdated.Settings) ? "이" : "가")} 아직 옛 판이에요. 외부 에이전트가 답하는 중이었으면 끝난 뒤 \"새 판 받고 다시 켜기\"를 다시 눌러 주세요. 서버만 하려면:\n{batch} publish");
        else
        {
            if (left.HasFlag(Outdated.Modes)) todo.Add($"모드를 새 판으로 바꾸지 못했어요.\n{batch} modes");
            if (left.HasFlag(Outdated.Settings)) todo.Add($"에이전트 설정을 다 맞추지 못했어요.\n{batch} settings");
        }
        if (matched.Kept.Count > 0) todo.Add("에이전트 설정 가운데 이 PC에서 고친 것은 원본과 달라도 그대로 뒀어요. 필요하면 대시보드에서 고쳐 주세요.\n" + List(matched.Kept));
        if (matched.Before.HasFlag(Outdated.KeptModes)) todo.Add($"이 PC에서 고친 모드가 있어서 모드는 원본과 달라도 그대로 뒀어요. 원본으로 바꾸려면 (지금 것은 백업돼요):\n{batch} modes");
        if (rules.Length > 0)
            todo.Add("규칙 · 훅의 원본이 바뀌었어요. 다른 프로젝트와 비교하려면:\npowershell -ExecutionPolicy Bypass -File "
                + Quote(Path.Combine(layout.OrchestrationDir, "tools", "Sync-ProjectFiles.ps1")) + " -All");
        return new(commits, !buildFailed && builtCommit == head, left, done, todo);

        static string List(IEnumerable<string> lines) => string.Join('\n', lines.Select(l => "· " + l));
    }

    /// <summary>앱과 함께 맞출 것의 이름.</summary>
    internal static string Names(Outdated what) => string.Join(" · ", new[]
    {
        (Outdated.Server, "오케스트레이션 서버"), (Outdated.Modes, "모드"), (Outdated.Settings, "에이전트 설정"),
    }.Where(x => what.HasFlag(x.Item1)).Select(x => x.Item2));

    /// <summary>
    /// 배치가 맞추기 전에 묻는 것: 무엇이 옛 판인지. git이 안 되면 모두 옛 판으로 보이므로 없음.
    /// 에이전트 설정의 기준이 없는 PC면 만들어 둔다 — 게시된 서버를 빌드한 커밋의 원본이고, 배치가 서버를 새로 게시하면 그 커밋을 알 수 없게 된다.
    /// </summary>
    public async Task<Outdated> PrepareAsync(CancellationToken ct)
    {
        if (!(await RunAsync(["rev-parse", "--verify", "HEAD"], ReadTimeout, ct)).Ok) return Outdated.None;
        var found = await OutdatedAsync("HEAD", ct, prepare: true);
        if (found.HasFlag(Outdated.Settings) && !File.Exists(Followed(Settings)) && !File.Exists(SettingsBaseline) && BuiltCommit(ServerDll) is { } built
            && await RunAsync(["show", $"{built}:./{Settings}"], ReadTimeout, ct) is { Ok: true } source)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsBaseline)!);
            await File.WriteAllTextAsync(SettingsBaseline, source.Output, ct);
        }
        return found;
    }

    /// <summary>target의 원본보다 옛 판인 것. 게시한 적이 없으면(아직 안 쓰는 PC) 없음. prepare: 배치가 맞추기 직전이다 (<see cref="ModesAsync"/>).</summary>
    private async Task<Outdated> OutdatedAsync(string target, CancellationToken ct, bool prepare = false)
    {
        if (!File.Exists(ServerDll)) return Outdated.None;
        var settings = !File.Exists(Followed(Settings)) || await BlobAsync(Settings, Followed(Settings), ct) != await SourceBlobAsync(Settings, target, ct);
        var modes = await ModesAsync(target, prepare, ct);
        return (await PublishNeededAsync(target, ct) ? Outdated.Server : 0) | (prepare ? modes : modes & Outdated.Modes) | (settings ? Outdated.Settings : 0);
    }

    /// <summary>
    /// 쓰고 있는 modes.json을 바꿀지. 마지막으로 맞춘 때의 원본에서 바뀐 것이 없으면 다르더라도 없음 — 이 PC에서 고쳤거나 일부러 되돌린 것이다.
    /// 바뀌었으면, 맞춘 그대로거나 원본의 옛 판 그대로일 때(git 이력의 판들과 비교 — 바꿔도 잃을 것이 없다) Modes, 이 PC에서 고친 것이면 KeptModes.
    /// record: 바꿀 것이 없으면 지금 원본을 맞춘 것으로 적어 둔다 — KeptModes도 한 번만 알린다. 바꾸는 것은 배치가 바꾼 뒤 적는다.
    /// </summary>
    private async Task<Outdated> ModesAsync(string target, bool record, CancellationToken ct)
    {
        var live = await BlobAsync(Modes, Path.Combine(layout.PublishDir(), "modes.json"), ct);
        var source = await SourceBlobAsync(Modes, target, ct);
        var followed = await BlobAsync(Modes, Followed(Modes), ct);
        if (live.Length == 0 || source.Length == 0 || source == followed) return Outdated.None;
        if (live != source && (live == followed
            || (await RunAsync(["log", "--raw", "--no-abbrev", "--format=", target, "--", Modes], ReadTimeout, ct)).Output.Contains(live, StringComparison.Ordinal))) return Outdated.Modes;
        if (record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Followed(Modes))!);
            File.Copy(Path.Combine(layout.OrchestrationDir, Modes), Followed(Modes), overwrite: true);
        }
        return live == source ? Outdated.None : Outdated.KeptModes;
    }

    /// <summary>원본 파일의 판. 받아 둔 코드면 배치가 복사하는 작업 폴더의 파일로 본다 — 커밋하지 않은 수정도 옮겨진다.</summary>
    private async Task<string> SourceBlobAsync(string source, string target, CancellationToken ct) => target == "HEAD"
        ? await BlobAsync(source, Path.Combine(layout.OrchestrationDir, source), ct)
        : (await RunAsync(["rev-parse", $"{target}:./{source}"], ReadTimeout, ct)).Output;

    /// <summary>그 파일을 원본 자리에 둔 것처럼 센 git blob id (줄바꿈 설정이 원본과 같게 든다). 읽지 못하면 빈 글.</summary>
    private async Task<string> BlobAsync(string source, string file, CancellationToken ct) =>
        (await RunAsync(["hash-object", "--path=" + source, file], ReadTimeout, ct)).Output;

    private string ServerDll => Path.Combine(layout.PublishDir(), "HB.Orchestration.Mcp.dll");

    /// <summary>마지막으로 맞춘 때의 원본 (HB_Orchestration.bat의 modes · settings가 쓴다).</summary>
    private string Followed(string source) => Path.Combine(layout.PublishDir(), ".config-baseline", "followed", Path.GetFileName(source));

    /// <summary>사용자가 확인한 때의 원본 — 아직 맞춘 적이 없으면 settings가 이것을 기준으로 한다 (HB_Orchestration.bat의 publish가 쓴다).</summary>
    private string SettingsBaseline => Path.Combine(layout.PublishDir(), ".config-baseline", "appsettings.json");

    /// <summary>
    /// 게시된 MCP 서버가 target보다 옛 소스인지. 받은 것만 보지 않고 게시된 dll에 적힌 커밋과 비교한다 — 게시가 한 번 실패했거나 손으로 받았어도 잡힌다.
    /// 적힌 커밋을 모르면 true. 폴더는 배치가 게시하는 곳 — desktop.json의 PublishDir(대시보드용)이 아니다.
    /// </summary>
    private Task<bool> PublishNeededAsync(string target, CancellationToken ct) => MovedAsync(BuiltCommit(ServerDll), target, ServerSource, ct);

    /// <summary>빌드한 커밋과 target 사이에 그 소스가 바뀌었는지. 커밋을 모르거나 저장소에 없으면 true, git이 답하지 못했으면(-1) false.</summary>
    private async Task<bool> MovedAsync(string? built, string target, string[] source, CancellationToken ct) =>
        built is null || (await RunAsync(["diff", "--quiet", built, target, "--", .. source], ReadTimeout, ct)).Exit is not (0 or -1);

    /// <summary>빌드한 파일에 .NET SDK가 적어 둔 커밋 (제품 버전 "1.0.0+커밋"). 없으면 null.</summary>
    public static string? BuiltCommit(string path) =>
        FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+') is [_, var commit] && IsCommit(commit) ? commit : null;

    public static bool IsCommit(string text) => Regex.IsMatch(text, "^[0-9a-f]{40}$");

    private static string Quote(string path) => path.Contains(' ') ? $"\"{path}\"" : path;

    private sealed record Result(int Exit, string Output, string Error)
    {
        public bool Ok => Exit == 0;
    }

    /// <summary>git 한 번 (HB_Orchestration 폴더에서). ct가 취소되면 OperationCanceledException, 시간 넘김 · git 없음은 Exit -1.</summary>
    private async Task<Result> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(git ?? "git")
        {
            WorkingDirectory = layout.OrchestrationDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in (string[])["-c", "core.quotepath=false", "-c", "advice.diverging=false", .. args]) psi.ArgumentList.Add(a);
        // 로그인 창 · 물음에 붙잡히지 않게, 답 없는 서버는 20초에 끊게 (실측)
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        psi.Environment["GIT_HTTP_LOW_SPEED_LIMIT"] = "1";
        psi.Environment["GIT_HTTP_LOW_SPEED_TIME"] = "20";
        Process process;
        try { process = Process.Start(psi)!; }
        catch (Win32Exception ex) { return new(-1, "", "git을 띄우지 못했어요: " + ex.Message); }
        using (process)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var error = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return new(process.ExitCode, (await output).Trim(), (await error).TrimEnd());
            }
            catch (OperationCanceledException)
            {
                // AggregateException: 그 사이 스스로 끝나는 자식(git-remote-https)이 있으면 난다
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
                ct.ThrowIfCancellationRequested();
                return new(-1, "", "git이 시간 안에 끝나지 않았어요.");
            }
        }
    }
}

/// <summary>
/// 새 판 확인 결과. Error: 새 판을 받을 수 없는 까닭, From: 지금 도는 앱을 빌드한 커밋(모르면 받기 전 커밋), Titles: 새 커밋 제목 (새것부터, 몇 개만),
/// Outdated: 새 판을 받은 뒤 함께 맞출 것, Stale: 지금 도는 앱이 받아 둔 코드보다 옛 판.
/// </summary>
public sealed record UpdateCheck(string? Error, string? From, int Commits, IReadOnlyList<string> Titles, Outdated Outdated, bool Stale)
{
    /// <summary>할지 물을 글. running: 끄면 멈출 일 (모르면 null), attached: 이 앱이 켜지 않아 새로 빌드하지 못하는 서버.</summary>
    public string Question(RunningWork? running, IReadOnlyList<string> attached)
    {
        var text = new StringBuilder();
        if (Commits > 0)
        {
            text.Append($"새 판이 있어요 (커밋 {Commits}개).\n\n");
            foreach (var title in Titles) text.Append("· ").Append(title).Append('\n');
            if (Commits > Titles.Count) text.Append($"외 {Commits - Titles.Count}개\n");
            text.Append("\n받아서 빌드한 뒤 앱을 다시 켜요.\n");
        }
        else if (Error is not null) text.Append(Error).Append("\n\n새 판을 받지 않고 지금 코드로 다시 빌드한 뒤 켤 수는 있어요.\n");
        else if (Stale || Outdated != Outdated.None)
            text.Append($"새 커밋은 없지만 {(Stale ? "지금 켜진 앱이" : "앱과 함께 쓰는 것 가운데 일부가")} 받아 둔 코드보다 옛 판이에요.\n\n앱을 끄고 다시 빌드한 뒤 켜요.\n");
        else text.Append("이미 최신이에요. 그래도 다시 빌드한 뒤 켤 수 있어요.\n");
        if (Outdated != Outdated.None) text.Append($"함께 맞춰요: {RepoUpdate.Names(Outdated)}.\n");
        if (Outdated.HasFlag(Outdated.Server)) text.Append("서버를 새로 배포하면 열려 있는 다른 Claude 세션은 /mcp에서 다시 이어야 해요.\n");
        if (attached.Count > 0) text.Append($"{string.Join(" · ", attached)}는 따로 켠 것이라 새로 빌드하지 못해요. 나중에 껐다 켜 주세요.\n");
        if (running is not { } work) text.Append("도는 턴이 있는지 확인하지 못했어요. 있으면 멈춰요.\n");
        else if (work.Describe() is { } what) text.Append($"지금 {what}가 있어요. 앱을 끄면 멈춰요.\n");
        return text.Append("\n지금 할까요?").ToString();
    }
}

/// <summary>배치가 앱과 함께 맞춘 것. Before: 맞추기 전에 옛 판이던 것, Followed · Kept: 원본을 따라간 에이전트 설정과 이 PC에서 고쳐서 그대로 둔 것.</summary>
public sealed record Matched(Outdated Before, IReadOnlyList<string> Followed, IReadOnlyList<string> Kept)
{
    public static Matched None { get; } = new(Outdated.None, [], []);

    /// <param name="outdated">배치의 HB_OUTDATED (맞출 것이 있을 때만).</param>
    /// <param name="settings">배치의 HB_SETTINGS_UPDATE 파일의 글 (에이전트 설정을 맞췄을 때만).</param>
    public static Matched Read(string? outdated, string settings)
    {
        var lines = settings.Split('\n').Select(l => l.Trim()).ToList();
        return new(int.TryParse(outdated, out var before) ? (Outdated)before : Outdated.None, Marked("[맞춤] "), Marked("[남김] "));

        List<string> Marked(string mark) => [.. lines.Where(l => l.StartsWith(mark, StringComparison.Ordinal)).Select(l => l[mark.Length..])];
    }
}

/// <summary>다시 켜진 뒤 알릴 것. Built: 새 판으로 빌드됐는지, Left: 아직 옛 판인 것, Done: 앱과 함께 맞춘 것, Todo: 사람이 할 일(까닭과 명령).</summary>
public sealed record UpdateResult(int Commits, bool Built, Outdated Left, IReadOnlyList<string> Done, IReadOnlyList<string> Todo)
{
    public string Text => string.Join("\n\n", new[]
    {
        Built ? Commits > 0 ? $"새 판으로 바꿨어요 (커밋 {Commits}개)." : "다시 빌드하고 켰어요."
            : "빌드하지 못해서 전에 빌드한 앱으로 켰어요. \"새 판 받고 다시 켜기\"를 한 번 더 누르면 열리는 창에서 까닭을 볼 수 있어요.",
    }.Concat(Done).Concat(Todo));

    /// <summary>사람이 볼 것이 있으면 창으로, 아니면 풍선으로 알린다.</summary>
    public bool NeedsAttention => !Built || Todo.Count > 0;
}
