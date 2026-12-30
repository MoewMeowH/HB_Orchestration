using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

namespace HB.Chat;

/// <summary>
/// 밖에 물어보기의 읽기 도구 — Codex · agy가 <c>HB.Chat.exe outside-files</c>를 MCP(stdio)로 띄운다. 웹 서버는 켜지 않는다.
/// 읽을 폴더는 환경 변수로 받는다: 그 폴더의 전체 경로에는 Windows 사용자 이름이 들 수 있어 AI에 알리지 않고, agy는 설정 파일 하나를 여러 방이 함께 쓴다.
/// stdio로 둔 까닭: agy는 HTTP 서버의 머리말에 적은 환경 변수를 풀지 않아 어느 방의 물음인지 가릴 수 없다 (1.6.5 실측).
/// </summary>
internal static class OutsideFiles
{
    public const string Command = "outside-files", Server = "files", FolderVariable = "HB_CHAT_OUTSIDE_FOLDER";

    /// <summary>도구를 띄울 실행 파일 — 이 앱.</summary>
    public static string Exe => Path.Combine(AppContext.BaseDirectory, "HB.Chat.exe");

    /// <summary>폴더를 받지 못했으면 도구를 하나도 내놓지 않는다.</summary>
    public static async Task RunAsync(string? folder)
    {
        var options = new McpServerOptions { ServerInfo = new() { Name = Server, Version = "1" }, ToolCollection = [] };
        if (!string.IsNullOrWhiteSpace(folder)) foreach (var tool in Tools(new OutsideFolder(folder))) options.ToolCollection.Add(tool);
        await using var server = McpServer.Create(new StdioServerTransport(Server), options);
        await server.RunAsync();
    }

    private static IEnumerable<McpServerTool> Tools(OutsideFolder folder)
    {
        McpServerTool Tool(string name, Delegate method) => McpServerTool.Create(method, new() { Name = name, ReadOnly = true, Destructive = false, OpenWorld = false });
        yield return Tool("list_files", folder.ListAsync);
        yield return Tool("read_file", folder.ReadAsync);
        yield return Tool("search_text", folder.SearchAsync);
    }

    /// <summary>답하는 동안 보일 말.</summary>
    public static string Doing(string? tool, string? path) => tool switch
    {
        "read_file" when path is { Length: > 0 } => RoomList.Cut(path, 120) + " 읽는 중",
        "search_text" => "작업 폴더에서 글 찾는 중",
        _ => "작업 폴더 파일 보는 중",
    };
}

/// <summary>
/// 밖의 AI가 읽는 폴더 하나. git이 무시하지 않는 파일만 보이고, 무시한 것은 docs 폴더의 글만 더 보인다 (사용자 결정 2026-12-30 "docs/만 더 읽기").
/// 폴더 밖 · 링크 · 비밀처럼 보이는 이름은 <see cref="WorkspaceFiles"/>가 다시 거른다.
/// </summary>
internal sealed class OutsideFolder(string root)
{
    /// <summary>한 번에 주는 글자 수 — Codex는 도구 하나의 출력을 1만 토큰(UTF-8 40KB쯤)에서 자른다. 한글만 있어도 그 안에 든다.</summary>
    public const int MaxChars = 12_000;

    public const int MaxHits = 100;
    private const int MaxHitChars = 300;
    internal static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(20);

    public const string NotHere = "읽을 수 없는 파일이에요 — 작업 폴더에 없거나, 밖에 있거나, git이 무시하거나, 비밀이 들었을 수 있는 이름이에요.";
    private const string NoList = "파일 목록을 만들지 못했어요 (git이 답하지 않거나, 파일이 너무 많거나, 오래 걸림).";

    private SortedSet<string>? _files; // 도구는 답 하나 동안만 살아 다시 읽지 않는다

    [Description("작업 폴더의 파일 목록 (작업 폴더 기준 상대 경로)")]
    public async Task<string> ListAsync([Description("경로에 이 글이 든 파일만 (예: src/ 또는 .cs). 비우면 모두")] string? filter = null)
    {
        if (await FilesAsync() is not { } files) return NoList;
        var picked = Pick(files, filter);
        if (picked.Count == 0) return "그런 파일이 없어요.";
        var text = new StringBuilder();
        var shown = 0;
        foreach (var file in picked)
        {
            if (text.Length + file.Length > MaxChars) break;
            text.Append(file).Append('\n');
            shown++;
        }
        return shown == picked.Count ? text.ToString() : text.Append($"… 모두 {picked.Count}개 가운데 {shown}개. filter로 좁히세요.").ToString();
    }

    [Description("작업 폴더의 글 파일 하나를 줄 번호와 함께 읽는다. 길면 나눠서 주니 start로 이어 읽는다")]
    public async Task<string> ReadAsync([Description("작업 폴더 기준 상대 경로")] string path, [Description("읽기 시작할 줄 (1부터)")] int start = 1)
    {
        if (await FilesAsync() is not { } files) return NoList;
        var rel = Clean(path);
        if (!files.TryGetValue(rel, out var known) || WorkspaceFiles.Open(root, known) is not { } file) return NotHere;
        if (WorkspaceFiles.Read(file).Text is not { } content) // 까닭의 오류 글에는 전체 경로가 들 수 있어 옮기지 않는다
            return file.Length > WorkspaceFiles.MaxBytes ? $"파일이 {WorkspaceFiles.MaxBytes / 1024 / 1024}MB를 넘어 읽지 않아요." : "글 파일이 아니거나 다른 프로그램이 쓰는 중이라 읽지 못했어요.";
        var lines = content.TrimEnd('\n').Split('\n');
        start = Math.Max(1, start);
        if (start > lines.Length) return $"모두 {lines.Length}줄이에요.";
        var text = new StringBuilder();
        var at = start;
        for (; at <= lines.Length; at++)
        {
            var line = $"{at}\t{lines[at - 1]}\n";
            if (text.Length + line.Length > MaxChars)
            {
                if (text.Length > 0) break;
                line = line[..MaxChars] + "… (긴 줄을 잘랐어요)\n";
            }
            text.Append(line);
        }
        return at > lines.Length ? text.ToString() : text.Append($"… 모두 {lines.Length}줄 가운데 {start}~{at - 1}줄. 이어 읽기: start={at}").ToString();
    }

    [Description("작업 폴더의 글 파일에서 글을 찾는다 (대소문자 무시, 정규식 아님). 파일:줄: 그 줄")]
    public async Task<string> SearchAsync([Description("찾을 글 (한 줄)")] string text, [Description("경로에 이 글이 든 파일에서만 (예: src/ 또는 .cs). 비우면 모두")] string? filter = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return "찾을 글을 주세요.";
        if (await FilesAsync() is not { } files) return NoList;
        var found = new StringBuilder();
        var hits = 0;
        var clock = Stopwatch.StartNew();
        foreach (var rel in Pick(files, filter))
        {
            if (clock.Elapsed > SearchLimit) return found.Append("… 오래 걸려 다 찾지 못했어요. filter로 좁히세요.").ToString();
            if (WorkspaceFiles.Open(root, rel) is not { } file || WorkspaceFiles.Read(file).Text is not { } content || !content.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            var number = 0;
            foreach (var line in content.Split('\n'))
            {
                number++;
                if (!line.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                var shown = line.Trim();
                var from = Math.Max(0, shown.IndexOf(text, StringComparison.OrdinalIgnoreCase) - MaxHitChars / 3); // 긴 줄은 찾은 자리 둘레를
                var hit = $"{rel}:{number}: {(from > 0 ? "…" : "")}{RoomList.Cut(shown[from..], MaxHitChars)}\n";
                if (++hits > MaxHits || found.Length + hit.Length > MaxChars) return found.Append("… 더 있어요. 글이나 filter로 좁히세요.").ToString();
                found.Append(hit);
            }
        }
        return hits > 0 ? found.ToString() : "찾지 못했어요.";
    }

    private static List<string> Pick(SortedSet<string> files, string? filter) =>
        string.IsNullOrWhiteSpace(filter) ? [.. files] : [.. files.Where(f => f.Contains(Clean(filter), StringComparison.OrdinalIgnoreCase))];

    private static string Clean(string path)
    {
        path = path.Trim().Replace('\\', '/');
        return path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
    }

    /// <summary>보이는 파일들. 목록을 만들지 못했으면 null — git이 무시한 파일을 가릴 수 없다.</summary>
    private async Task<SortedSet<string>?> FilesAsync()
    {
        if (_files is { } known) return known;
        var clock = Stopwatch.StartNew();
        var links = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [""] = false };
        // git은 junction 안도 나열한다 — 그 너머는 작업 폴더 밖이라 이름도 알리지 않는다
        bool Linked(string folder) => links.TryGetValue(folder, out var linked) ? linked
            : links[folder] = Linked(Parent(folder)) || new DirectoryInfo(Path.Combine(root, folder)).LinkTarget is not null;
        bool Shown(string file) => !file.EndsWith('/') && !IsSecret(file) && !Linked(Parent(file));

        var listed = new List<string>();
        if (InRepository(root) ? !await AddGitAsync(root, listed) : !await WalkAsync(root, listed, clock, repositories: true)) return null;
        var files = new SortedSet<string>(listed.Where(Shown), StringComparer.OrdinalIgnoreCase);
        // docs는 무시하지 않는 파일이 있는 폴더 바로 아래 것만 — 받아 온 패키지 폴더 안의 docs까지 열리지 않게
        var docs = new List<string>();
        foreach (var folder in files.SelectMany(Parents).Append("").ToHashSet(StringComparer.OrdinalIgnoreCase))
            if (new DirectoryInfo(Path.Combine(root, folder, "docs")) is { Exists: true, LinkTarget: null } dir && !await WalkAsync(dir.FullName, docs, clock, repositories: false)) return null;
        files.UnionWith(docs.Where(Shown));
        return _files = files;
    }

    /// <summary>화면에서 가리는 것에 더해, agy_run이 보내지 않는 도구 설정 폴더도 가린다 (사용자 결정 2026-12-30).</summary>
    private static bool IsSecret(string file) =>
        WorkspaceFiles.IsSecret(file) || file.Split('/').Intersect(AgyRelay.SecretFolders, StringComparer.OrdinalIgnoreCase).Any();

    private static string Parent(string path) => path.LastIndexOf('/') is > 0 and var at ? path[..at] : "";

    private static IEnumerable<string> Parents(string file)
    {
        for (var at = Parent(file); at.Length > 0; at = Parent(at)) yield return at;
    }

    private static bool InRepository(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
            if (Path.Exists(Path.Combine(dir.FullName, ".git"))) return true;
        return false;
    }

    private string Relative(string folder, string file) => Path.GetRelativePath(root, Path.Combine(folder, file)).Replace('\\', '/');

    /// <summary>그 저장소에서 git이 무시하지 않는 파일을 더한다. git이 답하지 않았으면 false.</summary>
    private async Task<bool> AddGitAsync(string folder, List<string> to)
    {
        if (await new GitChanges().FilesAsync(folder) is not { } listed) return false;
        to.AddRange(folder == root ? listed : listed.Where(f => !f.EndsWith('/')).Select(f => Relative(folder, f)));
        return true;
    }

    /// <summary>그 폴더 아래 파일을 더한다. 링크는 따라가지 않는다. 오래 걸리면 그만두고 false.</summary>
    /// <param name="repositories">안에 든 git 저장소는 git이 무시하지 않는 파일만 — git이 답하지 않는 저장소는 통째로 뺀다.</param>
    private async Task<bool> WalkAsync(string start, List<string> to, Stopwatch clock, bool repositories)
    {
        var left = new Stack<string>([start]);
        while (left.TryPop(out var folder))
        {
            if (clock.Elapsed > SearchLimit) return false;
            if (repositories && Path.Exists(Path.Combine(folder, ".git")))
            {
                await AddGitAsync(folder, to);
                continue;
            }
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
                if (entry is DirectoryInfo) left.Push(entry.FullName);
                else to.Add(Relative(folder, entry.Name));
        }
        return true;
    }
}
