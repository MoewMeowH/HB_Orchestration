using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace HB.Orchestration.Records;

/// <summary>방 하나의 컨텍스트. Usage가 없으면 Why에 까닭이 있다.</summary>
/// <param name="Limit">자동으로 압축되는 곳 (어림). 화면의 비율은 이것이 100%다.</param>
public sealed record RoomContext(ChatAppRoomState Room, ContextUsage? Usage, long Limit, string? Why)
{
    /// <summary>압축을 권하는 비율.</summary>
    public const double Heavy = 0.85;

    public double Fill => Usage is { } u ? (double)u.Total / Limit : 0;

    public long Free => Math.Max(0, Limit - (Usage?.Total ?? 0));

    public bool IsHeavy => Fill >= Heavy;

    /// <summary>지금 압축하면 비울 만한 양 (어림): 다시 실리는 기본 · 내 지침 · MCP와 요약(<see cref="SummaryTokens"/>)을 뺀 나머지.</summary>
    public long CompactSaves => Usage is { } u ? Math.Max(0, u.Total - u.Of(ContextKind.System) - u.Of(ContextKind.Mine) - u.Of(ContextKind.Mcp) - SummaryTokens) : 0;

    public const long SummaryTokens = 20_000;
}

/// <summary>채팅 앱에서 지금 돌거나 최근에 돈 방들의 컨텍스트 구성. 세션 기록을 읽기만 하고, 방마다 읽던 자리를 기억해 늘어난 만큼만 읽는다.</summary>
public sealed class RoomContextService(IOptions<RecordReadOptions> options, ChatAppRooms rooms, ClaudeSessionsService sessions, ILogger<RoomContextService> logger)
{
    /// <summary>이 시간 안에 돈 방이 '활성 방'이다.</summary>
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromHours(24);

    /// <summary>한 번에 보이는 방의 상한 (최근 순).</summary>
    public const int MaxRooms = 20;

    /// <summary>CLI가 설정 없이 쓰는 창과, 실제 압축이 창보다 아래에서 걸리는 만큼 — 채팅 앱의 컨텍스트 막대와 같은 식이다.</summary>
    private const long CliWindow = 400_000, Below = 33_000;

    private readonly ConcurrentDictionary<string, ContextReader> _readers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>활성 방, 많이 찬 순.</summary>
    public IReadOnlyList<RoomContext> Active()
    {
        var list = ActiveRooms();
        var result = new RoomContext[list.Length];
        Parallel.For(0, list.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => result[i] = Of(list[i]));
        return [.. result.OrderByDescending(r => r.Fill)];
    }

    /// <summary>활성 방의 목록만 (기록은 읽지 않는다), 최근 순. 하나씩 <see cref="Find"/>로 읽어 갈 때 쓴다.</summary>
    public ChatAppRoomState[] ActiveRooms()
    {
        var since = DateTimeOffset.Now - ActiveWindow;
        return [.. Rooms().Where(r => !r.Deleted && (r.Running || r.LastRunAt >= since)).OrderByDescending(r => r.At).Take(MaxRooms)];
    }

    /// <summary>방 목록에 있는 방만 연다. 없으면 null.</summary>
    public RoomContext? Find(string roomId) => Rooms().FirstOrDefault(r => !r.Deleted && r.RoomId == roomId) is { } room ? Of(room) : null;

    /// <summary>방 목록은 다른 앱이 쓰는 파일이다. 모양이 깨져도 이 구성만 비고 화면은 뜬다.</summary>
    private IReadOnlyList<ChatAppRoomState> Rooms()
    {
        try { return rooms.All; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "컨텍스트 구성: 방 목록을 읽지 못함");
            return [];
        }
    }

    private RoomContext Of(ChatAppRoomState room)
    {
        var limit = LimitOf(options.Value.ChatAutoCompactWindow, room.ContextWindow);
        if (room.Engine is not null) return new(room, null, limit, "Codex 방의 구성은 아직 볼 수 없어요.");
        try
        {
            if (PathOf(room.SessionId) is not { } path) return new(room, null, limit, "세션 기록이 아직 없어요.");
            var usage = _readers.GetOrAdd(path, p => new ContextReader(p)).Read();
            return new(room, usage, limit, usage is null ? "아직 주고받은 말이 없어요." : null);
        }
        catch (Exception ex) // 방 하나가 실패해도 이 카드만 못 본다 — 실행 기록 · 세션 화면이 함께 그린다
        {
            logger.LogWarning(ex, "컨텍스트 구성: 세션 기록을 읽지 못함 ({Room})", room.RoomId);
            return new(room, null, limit, "세션 기록을 읽지 못했어요.");
        }
    }

    public static long LimitOf(int window, long? modelMax) => Math.Max(1, Math.Min(window > 0 ? window : CliWindow, modelMax is > 0 and { } max ? max : long.MaxValue) - Below);

    /// <summary>세션 기록 파일. 세션 ID는 방 목록을 읽을 때 uuid 모양인지 확인했다.</summary>
    private string? PathOf(string sessionId)
    {
        var root = sessions.Root;
        if (!Directory.Exists(root)) return null;
        // 같은 세션이 두 폴더에 있으면 (폴더를 옮긴 방) 최근 것
        return Directory.EnumerateDirectories(root).Select(d => new FileInfo(Path.Combine(d, sessionId + ".jsonl")))
            .Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
    }
}
