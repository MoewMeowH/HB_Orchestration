using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using HB.Orchestration.Shared;

namespace HB.Chat;

/// <summary>답 하나가 고친 파일. Path는 작업 폴더 기준 '/' 경로 (밖이면 전체 경로), Why가 있으면 줄은 보이지 않고 그 까닭만. Mixed는 서브에이전트도 고친 것.</summary>
internal sealed record AnswerFile(string Path, FileMark Mark, string? Why, bool Mixed);

/// <summary>답 하나 = 내 말 하나(기록의 Line번째 줄) 뒤로 다음 내 말 전까지 끝난 턴들. Ask는 그 말의 첫 줄.</summary>
internal sealed record AnswerChange(int Line, DateTimeOffset At, string Ask, int Commands, IReadOnlyList<AnswerFile> Files);

/// <summary>
/// 답 하나가 바꾼 파일과 줄. 무엇을 고쳤는지와 고친 뒤 내용은 턴이 끝날 때 남긴 지문(<see cref="TurnMark"/>)으로, 고치기 전 내용은 CLI가 둔 사본으로 안다.
/// 지문과 내용이 같은 것을 찾지 못하면 줄을 지어내지 않는다. 읽기만 한다.
/// </summary>
internal static partial class AnswerChanges
{
    /// <summary>견줄 파일 하나의 상한.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    private const int AskChars = 80;
    private const string TooBig = "파일이 커서 줄은 보이지 않아요.";

    /// <summary>답들 (기록 차례). 고친 파일도 명령도 없는 답은 없다.</summary>
    public static IReadOnlyList<AnswerChange> List(string? workspace, IReadOnlyList<ChatEntry> entries, IReadOnlyList<TurnMark> marks)
    {
        var said = entries.Where(e => e.Speaker == ChatSpeaker.User && e.Timestamp is not null).ToList();
        return [.. marks.Select(m => (Mark: m, Said: said.LastOrDefault(e => e.Timestamp <= m.At)))
            .Where(x => x.Said is not null)
            .GroupBy(x => x.Said!.Line)
            .Select(turns => new AnswerChange(turns.Key, turns.First().Said!.Timestamp!.Value, Ask(turns.First().Said!.Text), turns.Sum(t => t.Mark.Commands), Files(workspace, turns.Select(t => t.Mark))))
            .Where(a => a.Files.Count > 0 || a.Commands > 0)
            .OrderBy(a => a.Line)];
    }

    private static IReadOnlyList<AnswerFile> Files(string? workspace, IEnumerable<TurnMark> turns) =>
    [.. turns.OrderBy(t => t.At).SelectMany(t => t.Files).GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
        .Select(f => Known(workspace, f.Last() with { Agent = f.All(m => m.Agent) }, f.Any(m => m.Agent))) // 마지막 턴이 남긴 모습이 이 답이 남긴 것
        .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];

    private static AnswerFile Known(string? workspace, FileMark mark, bool mixed)
    {
        var root = workspace is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        if (root is null || !WorkspaceStore.SameOrInside(mark.Path, root)) return new(mark.Path, mark, "작업 폴더 밖의 파일이에요.", mixed);
        var path = Path.GetRelativePath(root, mark.Path).Replace('\\', '/');
        return new(path, mark, WorkspaceFiles.IsSecret(path) ? "비밀이 들었을 수 있는 파일이라 내용은 보이지 않아요."
            : mark.Agent ? "서브에이전트가 고친 파일은 고치기 전 사본이 없어요."
            : !RoomUndo.IsPlain(mark.Path) ? "링크나 네트워크를 거치는 파일이라 내용은 보이지 않아요." : null, mixed);
    }

    /// <summary>목록에서 알아볼 만큼만 — 인용 줄과 빈 줄은 건너뛴다.</summary>
    private static string Ask(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var line = lines.Find(l => !l.StartsWith('>')) ?? lines.FirstOrDefault() ?? "";
        return line.Length > AskChars ? line[..(char.IsHighSurrogate(line[AskChars - 1]) ? AskChars - 1 : AskChars)] + "…" : line; // 이모지를 반으로 가르지 않게
    }

    /// <summary>파일 하나의 고치기 전 · 뒤 글. 글을 줄 수 없으면 Note가 까닭, 있으면 새 파일 · 지운 파일이라는 안내.</summary>
    /// <param name="transcript">세션 기록 파일.</param>
    /// <param name="copies">그 세션의 CLI 파일 사본 폴더.</param>
    public static (string? Before, string? After, string? Note) Texts(string transcript, string? copies, string? workspace, IReadOnlyList<ChatEntry> entries, int line, FileMark mark)
    {
        var (found, before, later) = Copies(transcript, workspace, entries.Where(e => e.Speaker == ChatSpeaker.User).Select(e => e.Line).ToHashSet(), line, mark.Path);
        byte[]? was = [], now = [];
        if (found && before is not null) was = copies is null ? null : Read(Path.Combine(copies, before));
        if (!found || was is null) return (null, null, "고치기 전 사본이 없어 줄은 볼 수 없어요.");
        var gone = mark.Hash == RoomUndo.Gone;
        if (!gone)
        {
            var current = RoomUndo.IsPlain(mark.Path) ? Read(mark.Path) : null;
            now = new[] { current }.Concat(copies is null ? [] : later.Select(c => Path.Combine(copies, c)).Select(p => RoomUndo.IsPlain(p) ? Read(p) : null))
                .FirstOrDefault(b => b is not null && Convert.ToHexString(SHA256.HashData(b)) == mark.Hash);
            if (now is null) return (null, null, current is null && File.Exists(mark.Path) ? "지금 파일을 읽지 못해 줄은 볼 수 없어요."
                : current?.Length > MaxBytes ? TooBig : "그 뒤에 또 바뀌어 줄은 볼 수 없어요.");
        }
        if (was.Length > MaxBytes || now.Length > MaxBytes) return (null, null, TooBig);
        if (WorkspaceFiles.TextOf(was) is not { } old || WorkspaceFiles.TextOf(now) is not { } text) return (null, null, "글 파일이 아니라 줄은 보이지 않아요.");
        if (before is null && gone) return (null, null, "이 답 안에서 만들었다가 지운 파일이에요.");
        return (old, text, before is null ? "새로 만든 파일이에요." : gone ? "지운 파일이에요." : null);
    }

    /// <summary>파일 바이트. 없거나 못 읽으면 null. 상한을 넘으면 상한보다 하나 더 읽고 그친다 (지문은 맞지 않는다).</summary>
    private static byte[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[Math.Min(file.Length, MaxBytes + 1)];
            return bytes.AsSpan(0, file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"\A[0-9a-f]{16}@v[0-9]{1,9}\z")]
    private static partial Regex CopyName();

    /// <summary>
    /// 기록에서 그 말이 부른 턴들이 이 파일을 고치기 전의 사본 이름 (null이면 그때 없던 파일)과, 그 뒤에 뜬 사본 이름들.
    /// 말마다 file-history-snapshot 줄이 앞서 고친 파일의 사본을 적고, 그 말에서 처음 고친 파일은 file-history-delta 줄에 따로 온다 (CLI 2.1.358 실측).
    /// 도는 턴에 끼어든 말(attachment 줄)은 그 턴을 부른 말에 든다.
    /// </summary>
    private static (bool Found, string? Before, IReadOnlyList<string> Later) Copies(string transcript, string? workspace, IReadOnlySet<int> said, int line, string path)
    {
        var (inside, found) = (false, false);
        string? before = null;
        var later = new List<string>();
        using var reader = new StreamReader(new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        for (var number = 1; reader.ReadLine() is { } text; number++)
        {
            if (said.Contains(number))
            {
                if (text.Contains("\"type\":\"attachment\"", StringComparison.Ordinal) && Parse(text, e => Text(e, "type")) == "attachment") continue;
                inside = number <= line;
                if (!inside) continue;
                (found, before) = (false, null);
                later.Clear();
            }
            else if (text.Contains("\"type\":\"file-history-", StringComparison.Ordinal) && Parse(text, e => CopyOf(e, workspace, path)) is { } copy)
            {
                if (inside && !found) (found, before) = (true, copy.Name);
                else if (copy.Name is { } name) later.Add(name);
            }
        }
        return (found, before, later);
    }

    private sealed record Copy(string? Name);

    /// <summary>그 줄이 이 파일에 대해 적은 사본. 적지 않았거나 이름 모양이 다르면 null — 이름으로 파일을 열기 때문에 모양을 본다.</summary>
    private static Copy? CopyOf(JsonElement e, string? workspace, string path)
    {
        var backup = Text(e, "type") == "file-history-delta"
            ? Text(e, "trackingPath") is { } tracked && IsSame(workspace, tracked, path) ? Get(e, "backup") : null
            : Get(e, "snapshot") is { } snapshot && Get(snapshot, "trackedFileBackups") is { ValueKind: JsonValueKind.Object } all
                ? all.EnumerateObject().Where(f => IsSame(workspace, f.Name, path)).Select(f => (JsonElement?)f.Value).FirstOrDefault() : null;
        if (backup is not { } found || Get(found, "backupFileName") is not { } name) return null;
        return name.ValueKind == JsonValueKind.Null ? new(null)
            : name.ValueKind == JsonValueKind.String && CopyName().IsMatch(name.GetString()!) ? new(name.GetString()) : null;
    }

    private static bool IsSame(string? workspace, string tracked, string path)
    {
        try { return string.Equals(Path.GetFullPath(Path.Combine(workspace ?? "", tracked)), path, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static JsonElement? Get(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : null;

    private static string? Text(JsonElement e, string name) => Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    /// <summary>한 줄을 JSON으로 읽는다. 쓰다 만 줄이면 null.</summary>
    private static T? Parse<T>(string line, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return read(doc.RootElement);
        }
        catch (JsonException) { return null; }
    }
}
