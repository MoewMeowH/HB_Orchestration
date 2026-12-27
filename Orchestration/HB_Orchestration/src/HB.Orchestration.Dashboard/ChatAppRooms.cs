using System.Text.Json;
using Microsoft.Extensions.Options;

namespace HB.Orchestration.Dashboard;

/// <summary>채팅 앱(HB_Chat) 방 하나: 앱의 방 ID와 제목. Link는 앱 주소가 설정돼 있을 때만.</summary>
public sealed record ChatAppRoom(string RoomId, string? Title, string? Link);

/// <summary>컨텍스트 구성 화면이 쓰는 방 하나 (방 목록에 적힌 값 그대로).</summary>
/// <param name="Engine">null이면 Claude, 아니면 다른 엔진(codex).</param>
public sealed record ChatAppRoomState(string RoomId, string SessionId, string? Title, string? Link, string? Folder, string? Engine,
    long? ContextWindow, DateTimeOffset? LastRunAt, DateTimeOffset? RunStartedAt, bool Deleted)
{
    public bool Running => RunStartedAt is not null;

    /// <summary>마지막으로 움직인 때.</summary>
    public DateTimeOffset At => RunStartedAt is { } s && !(LastRunAt > s) ? s : LastRunAt ?? DateTimeOffset.MinValue;
}

/// <summary>
/// 채팅 앱의 방 색인(rooms.json)을 읽어 세션 → 앱 방을 찾는다 (대시보드는 읽기만, 링크만).
/// 앱 세션도 보통 세션 기록이라 세션 목록에는 이미 나온다 — 여기서는 "채팅 앱" 표시와 앱으로 가는 링크만 더한다.
/// 파일 크기 · 수정 시각이 같으면 다시 읽지 않는다. 없거나 깨졌거나 모양이 다른 항목은 건너뛴다 (예외를 던지지 않는다).
/// </summary>
public sealed class ChatAppRooms(IOptions<DashboardOptions> options)
{
    private readonly Lock _gate = new();
    private (long Length, DateTime WriteUtc)? _stamp;
    private static readonly Index Empty = new(new Dictionary<string, ChatAppRoom>(), []);
    private Index _index = Empty;

    private sealed record Index(IReadOnlyDictionary<string, ChatAppRoom> BySession, IReadOnlyList<ChatAppRoomState> Rooms);

    public string Path =>
        string.IsNullOrWhiteSpace(options.Value.ChatAppRoomsPath)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HB_Chat", "rooms.json")
            : options.Value.ChatAppRoomsPath.Trim();

    /// <summary>그 세션이 채팅 앱의 방이면 그 방, 아니면 null.</summary>
    public ChatAppRoom? For(string sessionId) => Load().BySession.GetValueOrDefault(sessionId);

    /// <summary>앱의 방 전부 (지운 방 포함, 적힌 차례).</summary>
    public IReadOnlyList<ChatAppRoomState> All => Load().Rooms;

    private Index Load()
    {
        lock (_gate)
        {
            var info = new FileInfo(Path);
            if (!info.Exists)
            {
                _stamp = null;
                return _index = Empty;
            }
            var stamp = (info.Length, info.LastWriteTimeUtc);
            if (_stamp == stamp) return _index;
            _stamp = stamp;
            return _index = Read(info.FullName, options.Value.ChatAppUrl);
        }
    }

    private static Index Read(string path, string? appUrl)
    {
        var map = new Dictionary<string, ChatAppRoom>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ChatAppRoomState>();
        var index = new Index(map, list);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("rooms", out var rooms) || rooms.ValueKind != JsonValueKind.Array) return index;
            var baseUrl = string.IsNullOrWhiteSpace(appUrl) ? null : appUrl.Trim().TrimEnd('/');
            foreach (var r in rooms.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object) continue;
                var id = Str(r, "id");
                var session = Str(r, "sessionId");
                // 링크 · 화면에 들어가므로 앱이 만드는 모양만 받는다 (방 ID 12자 소문자 16진, 세션 ID uuid).
                if (id is not { Length: 12 } || !id.All(char.IsAsciiHexDigitLower) || !Guid.TryParseExact(session, "D", out _)) continue;
                var link = baseUrl is null ? null : $"{baseUrl}/Room/{id}";
                map[session!] = new ChatAppRoom(id, Str(r, "title"), link);
                list.Add(new ChatAppRoomState(id, session!, Str(r, "title"), link, Str(r, "workspace"), Str(r, "engine"),
                    r.TryGetProperty("contextWindow", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetInt64(out var window) ? window : null,
                    Time(r, "lastRunAt"), Time(r, "runStartedAt"), Str(r, "deletedAt") is not null));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return index;
    }

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Str(e, name), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
