using System.Text.Json;

namespace HB.Orchestration.Dashboard;

/// <summary>
/// 세션 기록 하나를 <see cref="ContextLedger"/>로 읽는다. 처음에는 파일 끝에서 거꾸로 마지막 압축 자리를 찾아 그 뒤만 읽고
/// (기록은 수백 MB까지 커진다), 다음부터는 늘어난 뒤쪽만 이어 읽는다. 파일이 줄었으면 처음부터 다시 한다. 읽기만 한다.
/// </summary>
public sealed class ContextReader(string path)
{
    /// <summary>압축 자리를 찾아 거슬러 가는 한도. 넘으면 거기서부터 센다 (모자란 몫은 '재지 못한 나머지'로 보인다).</summary>
    public const long BackLimit = 128L << 20;

    private const int Block = 1 << 20;

    private static readonly byte[] Boundary = "\"subtype\":\"compact_boundary\""u8.ToArray();
    private static readonly byte[] ShapeLine = "\"type\":\"api-request-shape\""u8.ToArray();

    private static readonly byte[] SnapshotLine = "\"type\":\"prompt_snapshot\""u8.ToArray();

    /// <summary>세는 줄에만 있는 글. 나머지(요청 사본 · 부기)는 풀지 않고 넘긴다.</summary>
    private static readonly byte[][] Wanted = ["\"type\":\"user\""u8.ToArray(), "\"type\":\"assistant\""u8.ToArray(), "\"type\":\"attachment\""u8.ToArray(), Boundary, ShapeLine];

    private readonly Lock _gate = new();
    private ContextLedger _ledger = new(ClaudeHome(path));
    private long _offset = -1;
    private ContextUsage? _usage;

    /// <summary>지금까지 읽어 들인 바이트 (시험용).</summary>
    public long BytesRead { get; private set; }

    /// <summary>지금 기록까지 읽은 결과. 기록이 비었으면 null. 파일을 열지 못하면 예외.</summary>
    public ContextUsage? Read()
    {
        lock (_gate)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var length = file.Length;
            if (length == _offset) return _usage;
            var from = _offset;
            _offset = -1; // 읽다가 실패하면 장부에 일부만 들어가 있다 — 다음에 처음부터 다시 한다
            if (from < 0 || length < from)
            {
                _ledger = new ContextLedger(ClaudeHome(path));
                from = Start(file, length);
            }
            from = Forward(file, from, length);
            _usage = _ledger.Build();
            _offset = from;
            return _usage;
        }
    }

    /// <summary>기록은 ~/.claude/projects/폴더/세션.jsonl에 있다.</summary>
    private static string ClaudeHome(string log) => Path.GetFullPath(Path.Combine(log, "..", "..", ".."));

    /// <summary>읽기 시작할 자리. 마지막 압축이 이어 남긴 첫 줄 → 압축 줄 → 한도 안의 첫 줄 순.</summary>
    private long Start(FileStream file, long length)
    {
        var floor = Math.Max(0, length - BackLimit);
        var start = floor == 0 ? 0 : NextLine(file, floor, length);
        for (var at = FindLast(file, Boundary, length, floor); at >= 0; at = FindLast(file, Boundary, at, floor))
        {
            var line = LineStart(file, at);
            if (Parse(ReadLine(file, line, length)) is not { } doc) continue;
            using (doc)
            {
                var root = doc.RootElement;
                if (!Is(root, "type", "system") || (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)) continue;
                start = line;
                if (root.TryGetProperty("compactMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                    && meta.TryGetProperty("preservedSegment", out var kept) && kept.ValueKind == JsonValueKind.Object
                    && kept.TryGetProperty("headUuid", out var head) && head.ValueKind == JsonValueKind.String && Guid.TryParse(head.GetString(), out _)
                    && FindLast(file, System.Text.Encoding.UTF8.GetBytes($"\"uuid\":\"{head.GetString()}\""), line, floor) is >= 0 and var headAt)
                    start = LineStart(file, headAt);
            }
            break;
        }
        // 시스템 프롬프트 · 도구 정의는 바뀔 때만 적힌다 — 시작 자리보다 앞에 있으면 마지막 것을 먼저 넣는다
        for (var at = start; !_ledger.HasShape && (at = FindLast(file, ShapeLine, at, floor)) >= 0;) Take(ReadLine(file, LineStart(file, at), length));
        if (!_ledger.HasShape) // 옛 기록은 시스템 프롬프트만 따로 적었다
            for (var at = start; !_ledger.HasSnapshot && (at = FindLast(file, SnapshotLine, at, floor)) >= 0;) Take(ReadLine(file, LineStart(file, at), length));
        return start;
    }

    /// <summary>from부터 끝난 줄까지 넣고, 다음에 읽을 자리를 돌려준다 (쓰는 중인 마지막 줄은 남긴다).</summary>
    private long Forward(FileStream file, long from, long to)
    {
        var buffer = new byte[Block];
        var held = 0; // buffer 앞에 남은, 아직 끝나지 않은 줄의 길이
        file.Position = from;
        while (from + held < to)
        {
            if (held == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
            var read = file.Read(buffer, held, (int)Math.Min(buffer.Length - held, to - from - held));
            if (read == 0) break;
            BytesRead += read;
            var end = held + read;
            var line = 0;
            // 앞에 남은 줄에는 줄 끝이 없으니 새로 읽은 곳부터 찾는다
            for (var search = held; search < end;)
            {
                var n = buffer.AsSpan(search, end - search).IndexOf((byte)'\n');
                if (n < 0) break;
                Take(buffer.AsMemory(line, search + n - line));
                line = search = search + n + 1;
            }
            held = end - line;
            from += line;
            if (line > 0 && held > 0) buffer.AsSpan(line, held).CopyTo(buffer);
        }
        return from;
    }

    private void Take(ReadOnlyMemory<byte> line)
    {
        var wanted = false;
        foreach (var w in Wanted)
            if (line.Span.IndexOf(w) >= 0) { wanted = true; break; }
        if (!wanted || Parse(line) is not { } doc) return;
        using (doc) _ledger.Add(doc.RootElement);
    }

    private static JsonDocument? Parse(ReadOnlyMemory<byte> line)
    {
        try { return JsonDocument.Parse(line); }
        catch (JsonException) { return null; } // 깨진 줄은 건너뛴다
    }

    private static bool Is(JsonElement e, string name, string value) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.ValueEquals(value);

    // ── 거꾸로 찾기 ─────────────────────────────────────────────────────────

    /// <summary>before 앞에서 끝나는 마지막 자리. 없으면 -1.</summary>
    private long FindLast(FileStream file, byte[] pattern, long before, long floor)
    {
        var buffer = new byte[Block + pattern.Length - 1];
        for (var end = before; end > floor;)
        {
            var start = Math.Max(floor, end - Block);
            var size = (int)Math.Min(before - start, end - start + pattern.Length - 1); // 블록 경계에 걸친 것도 보게 조금 겹친다
            Fill(file, start, buffer.AsSpan(0, size));
            var at = buffer.AsSpan(0, size).LastIndexOf(pattern);
            if (at >= 0) return start + at;
            end = start;
        }
        return -1;
    }

    private long LineStart(FileStream file, long at) => FindLast(file, "\n"u8.ToArray(), at, 0) + 1;

    private long NextLine(FileStream file, long at, long length)
    {
        var line = ReadLine(file, at, length);
        return Math.Min(length, at + line.Length + 1);
    }

    private ReadOnlyMemory<byte> ReadLine(FileStream file, long start, long length)
    {
        var buffer = new byte[Block];
        var size = 0;
        while (start + size < length)
        {
            if (size == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
            var n = (int)Math.Min(buffer.Length - size, length - start - size);
            Fill(file, start + size, buffer.AsSpan(size, n));
            var end = buffer.AsSpan(size, n).IndexOf((byte)'\n');
            if (end >= 0) return buffer.AsMemory(0, size + end);
            size += n;
        }
        return buffer.AsMemory(0, size);
    }

    private void Fill(FileStream file, long at, Span<byte> into)
    {
        file.Position = at;
        file.ReadExactly(into);
        BytesRead += into.Length;
    }
}
