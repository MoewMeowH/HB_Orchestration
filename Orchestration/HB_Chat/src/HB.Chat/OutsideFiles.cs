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
/// 폴더 밖 · 링크 · 비밀처럼 보이는 이름은 <see cref="WorkspaceFiles"/>가 거른다.
/// </summary>
internal sealed class OutsideFolder(string root)
{
    /// <summary>한 번에 주는 글자 수 — Codex는 도구 하나의 출력을 1만 토큰쯤에서 자른다.</summary>
    public const int MaxChars = 16_000;

    public const int MaxHits = 100;
    private const int MaxHitChars = 300;
    internal static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(20);

    public const string NotHere = "읽을 수 없는 파일이에요 — 작업 폴더에 없거나, 밖에 있거나, git이 무시하거나, 비밀이 들었을 수 있는 이름이에요.";
    private const string NoList = "파일 목록을 만들지 못했어요 (git이 답하지 않음).";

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
        var rel = Relative(path);
        if (!files.TryGetValue(rel, out var known) || WorkspaceFiles.Open(root, known) is not { } file) return NotHere;
        var (content, why) = WorkspaceFiles.Read(file);
        if (content is null) return why!;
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
                var hit = $"{rel}:{number}: {RoomList.Cut(line.Trim(), MaxHitChars)}\n";
                if (++hits > MaxHits || found.Length + hit.Length > MaxChars) return found.Append("… 더 있어요. 글이나 filter로 좁히세요.").ToString();
                found.Append(hit);
            }
        }
        return hits > 0 ? found.ToString() : "찾지 못했어요.";
    }

    private static List<string> Pick(SortedSet<string> files, string? filter) =>
        string.IsNullOrWhiteSpace(filter) ? [.. files] : [.. files.Where(f => f.Contains(Relative(filter), StringComparison.OrdinalIgnoreCase))];

    private static string Relative(string path)
    {
        path = path.Trim().Replace('\\', '/');
        return path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
    }

    /// <summary>보이는 파일들. git 저장소가 아니면 모두, 저장소인데 git이 답하지 않으면 null — 무시한 파일을 가릴 수 없다.</summary>
    private async Task<SortedSet<string>?> FilesAsync()
    {
        if (_files is { } known) return known;
        IEnumerable<string>? listed = InRepository(root) ? await new GitChanges().FilesAsync(root) : Under(root);
        if (listed is null) return null;
        var files = new SortedSet<string>(listed.Where(f => !WorkspaceFiles.IsSecret(f)), StringComparer.OrdinalIgnoreCase);
        // docs는 무시하지 않는 파일이 있는 폴더 바로 아래 것만 — 받아 온 패키지 폴더 안의 docs까지 열리지 않게
        foreach (var folder in files.SelectMany(Parents).Append("").ToHashSet(StringComparer.OrdinalIgnoreCase))
            files.UnionWith(Under(Path.Combine(root, folder, "docs")).Where(f => !WorkspaceFiles.IsSecret(f)));
        return _files = files;
    }

    private static IEnumerable<string> Parents(string file)
    {
        for (var at = file.LastIndexOf('/'); at > 0; at = file.LastIndexOf('/', at - 1)) yield return file[..at];
    }

    private static bool InRepository(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
            if (Path.Exists(Path.Combine(dir.FullName, ".git"))) return true;
        return false;
    }

    /// <summary>그 폴더 아래 파일들 (작업 폴더 기준 '/' 경로). 링크는 따라가지 않는다.</summary>
    private IEnumerable<string> Under(string folder)
    {
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists || folder != root && dir.LinkTarget is not null) return [];
        return dir.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Select(f => Path.GetRelativePath(root, f.FullName).Replace('\\', '/'));
    }
}
