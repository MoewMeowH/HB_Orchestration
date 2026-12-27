using System.Text;
using System.Text.RegularExpressions;

namespace HB.Chat;

/// <summary>늘 실리는 글 하나. Note는 덜 세거나 세지 않은 까닭 (Bytes는 센 양).</summary>
public sealed record RuleSizeJson(string Name, long Bytes, string? Note);

/// <summary>늘 실리는 글의 크기 (곁칸 "방 정보"). Tokens는 어림 — Codex 방은 재지 않아 null.</summary>
public sealed record RuleSizesJson(long Bytes, long? Tokens, IReadOnlyList<RuleSizeJson> Files);

/// <summary>
/// 세션마다 늘 실리는 지침 파일 · 방 규칙의 크기. 이름과 크기만 돌려준다 (글 내용은 화면 · 로그로 보내지 않는다).
/// 읽는 자리는 실측한 것만 센다 — claude 2.1.358: 하위 폴더 CLAUDE.md · AGENTS.md · 주석 속 글은 실리지 않음.
/// codex 0.180.0: 저장소 루트부터 작업 폴더까지의 AGENTS.md, 합쳐서 32KB에서 잘림, 저장소가 아니면 작업 폴더 것만.
/// </summary>
public static partial class RuleSizes
{
    /// <summary>1토큰의 바이트 수 어림 (claude-opus-5-6에서 한글 지침 16,101바이트 = 7,631토큰).</summary>
    private const double BytesPerToken = 2.1;

    private const int MaxImportDepth = 4;
    private const long MaxRead = 1024 * 1024;
    private const long CodexDocLimit = 32 * 1024;
    private const string RoomRulesName = "방 규칙 (어림)";

    /// <param name="workDir">실행 폴더 (허용 목록에 없으면 null — 방 규칙과 개인 지침만).</param>
    /// <param name="claudeHome">개인 지침 폴더 (~/.claude). 자리를 모르면 null — 개인 지침만 빠진다.</param>
    public static RuleSizesJson Claude(string? workDir, string? claudeHome, string roomRules)
    {
        workDir = Clean(workDir);
        var files = new List<RuleSizeJson>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new Dictionary<string, RuleSizeJson>(StringComparer.OrdinalIgnoreCase);
        // 있는지도 보지 않는다 — 네트워크로 이어진 자리면 그것만으로 접속한다
        void Skip(string path, string name)
        {
            if (skipped.TryAdd(path, new(name, 0, "작업 폴더 밖이나 링크라 세지 않음"))) files.Add(skipped[path]);
        }
        // root: 링크를 찾기 시작할 폴더, importRoot: 불러오기를 세는 폴더 (위쪽 폴더의 지침이 불러온 것도 작업 폴더 안만)
        void Add(string path, string root, string importRoot, string? name, int depth)
        {
            if (seen.Contains(path)) return;
            name ??= NameOf(path, workDir ?? root);
            if (depth > 0 && !WorkspaceStore.SameOrInside(path, root) || HasLink(path, root)) { Skip(path, name); return; }
            if (Length(path) is not { } length) return;
            seen.Add(path);
            if (skipped.Remove(path, out var before)) files.Remove(before); // 다른 지침이 밖의 것으로 불러와 뺐던 파일
            var text = length > MaxRead ? null : Read(path);
            files.Add(new(name, text is null ? length : Encoding.UTF8.GetByteCount(NotRead().Replace(text, m => m.Value.StartsWith("<!--", StringComparison.Ordinal) ? "" : m.Value)),
                length > MaxRead ? "커서 불러오는 파일은 세지 않음" : null));
            if (text is null || depth == MaxImportDepth) return;
            foreach (Match m in Import().Matches(NotRead().Replace(text, "")))
                if (Resolve(m.Groups[1].Value, Path.GetDirectoryName(path)!) is { } import) Add(import, importRoot, importRoot, null, depth + 1);
        }

        if (claudeHome is not null) Add(Path.Combine(claudeHome, "CLAUDE.md"), claudeHome, claudeHome, "내 지침 (~/.claude/CLAUDE.md)", 0);
        foreach (var dir in FromTop(workDir, stopAt: null))
        {
            foreach (var file in new[] { "CLAUDE.md", Path.Combine(".claude", "CLAUDE.md"), "CLAUDE.local.md" }) Add(Path.Combine(dir, file), dir, workDir!, null, 0);
            var rules = Path.Combine(dir, ".claude", "rules");
            if (HasLink(rules, dir)) Skip(rules, NameOf(rules, workDir!));
            else foreach (var rule in RuleFiles(rules)) Add(rule, dir, workDir!, null, 0);
        }
        return Total(files, roomRules, tokens: true);
    }

    public static RuleSizesJson Codex(string? workDir, string codexHome, string roomRules)
    {
        workDir = Clean(workDir);
        var files = new List<RuleSizeJson>();
        if (CodexDoc(codexHome) is { } mine) files.Add(new($"내 지침 (~/.codex/{Path.GetFileName(mine)})", Length(mine) ?? 0, null));
        var left = CodexDocLimit;
        foreach (var dir in FromTop(workDir, stopAt: GitRoot(workDir) ?? workDir))
        {
            if (CodexDoc(dir) is not { } doc || Length(doc) is not { } length) continue;
            var used = Math.Min(length, left);
            left -= used;
            files.Add(new(NameOf(doc, workDir!), used, used < length ? "합쳐서 32KB까지만 실림" : null));
        }
        return Total(files, roomRules, tokens: false);
    }

    private static RuleSizesJson Total(List<RuleSizeJson> files, string roomRules, bool tokens)
    {
        files.Add(new(RoomRulesName, Encoding.UTF8.GetByteCount(roomRules), null));
        var bytes = files.Sum(f => f.Bytes);
        return new(bytes, tokens ? (long)(bytes / BytesPerToken) : null, files);
    }

    /// <summary>설정에 "F:/AI/…"처럼 적힌 폴더를 견줄 수 있는 꼴로.</summary>
    private static string? Clean(string? dir) => dir is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

    /// <summary>맨 위 폴더부터 dir까지 (실리는 차례). stopAt을 주면 거기부터.</summary>
    private static IEnumerable<string> FromTop(string? dir, string? stopAt)
    {
        var dirs = new List<string>();
        for (var at = dir; at is not null; at = Path.GetDirectoryName(at))
        {
            dirs.Add(at);
            if (string.Equals(at, stopAt, StringComparison.OrdinalIgnoreCase)) break;
        }
        dirs.Reverse();
        return dirs;
    }

    /// <summary>.git이 있는 가장 가까운 위쪽 폴더 (워크트리는 .git이 파일이다).</summary>
    private static string? GitRoot(string? dir)
    {
        for (var at = dir; at is not null; at = Path.GetDirectoryName(at))
            if (Path.Exists(Path.Combine(at, ".git"))) return at;
        return null;
    }

    private static string? CodexDoc(string dir) =>
        new[] { "AGENTS.override.md", "AGENTS.md" }.Select(n => Path.Combine(dir, n)).FirstOrDefault(p => Length(p) > 0);

    /// <summary>.claude/rules의 규칙 파일. paths가 있는 것은 맞는 파일을 열 때만 실려 뺀다.</summary>
    private static IEnumerable<string> RuleFiles(string rules)
    {
        try
        {
            return [.. Directory.EnumerateFiles(rules, "*.md", Recurse).Order(StringComparer.OrdinalIgnoreCase)
                .Where(f => Length(f) > MaxRead || Read(f) is not { } text || !ScopedRule().IsMatch(text))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static readonly EnumerationOptions Recurse = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private static string? Resolve(string import, string from)
    {
        try
        {
            var path = import.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), import[2..]) : import;
            // 네트워크 경로(\\서버 · //서버)는 있는지 보는 것만으로도 밖에 붙는다
            var full = Path.GetFullPath(Path.Combine(from, path));
            return full.StartsWith(@"\\", StringComparison.Ordinal) && !from.StartsWith(@"\\", StringComparison.Ordinal) ? null : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>root 아래로 path까지 링크(심볼릭 링크 · 정션)가 있는가. 위에서부터 본다 — 링크 너머를 먼저 보면 네트워크로 이어지는 링크에서는 그것만으로 접속한다.</summary>
    private static bool HasLink(string path, string root)
    {
        var parts = new Stack<string>();
        for (var at = path; at is not null && at.Length > root.Length; at = Path.GetDirectoryName(at)) parts.Push(at);
        try
        {
            foreach (var at in parts)
                if (File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint)) return true;
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private static long? Length(string path)
    {
        try { return new FileInfo(path) is { Exists: true } file ? file.Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string NameOf(string path, string workDir) => Path.GetRelativePath(workDir, path).Replace('\\', '/');

    /// <summary>불러오기로 보지 않는 글: 주석 · 코드 블록 · 코드 글자.</summary>
    [GeneratedRegex(@"<!--.*?-->|^```.*?^```|`[^`\n]*`", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex NotRead();

    [GeneratedRegex(@"(?:^|\s)@([^\s@]+)")]
    private static partial Regex Import();

    [GeneratedRegex(@"\A---\r?\n(?:(?!---).*\n)*?paths:")]
    private static partial Regex ScopedRule();
}
