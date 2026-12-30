using HB.Orchestration.Records;
using HB.Orchestration.Shared;

namespace HB.Chat;

/// <summary>
/// 방에 보일 실행 말풍선의 자리: 말(ChatEntry) → 그 말 앞에 보일 말풍선들, 그리고 마지막 말 뒤의 말풍선(Trailing).
/// 말은 참조로 찾는다 — 지휘자 글 한 줄에서 말이 여럿 나와 줄 번호가 같아도 Place가 고른 그 말에만 붙는다.
/// </summary>
public sealed record RunPlacement(IReadOnlyDictionary<ChatEntry, IReadOnlyList<RunBubble>> Before, IReadOnlyList<RunBubble> Trailing)
{
    public static readonly RunPlacement Empty = new(new Dictionary<ChatEntry, IReadOnlyList<RunBubble>>(ReferenceEqualityComparer.Instance), []);

    public IReadOnlyList<RunBubble> For(ChatEntry e) => Before.TryGetValue(e, out var list) ? list : [];

    /// <summary>시각 순 전체.</summary>
    public IEnumerable<RunBubble> All => Before.Values.SelectMany(b => b).Concat(Trailing).OrderBy(b => b.At);
}

/// <summary>
/// 시각으로 끼우기 — 실행 말풍선 · 방 기록 줄이 같은 규칙을 쓴다:
/// 항목 시각보다 늦은 첫 말 앞, 그런 말이 없으면 맨 뒤(Trailing). 말은 참조로 찾는다.
/// </summary>
public static class TimePlacement
{
    public static (IReadOnlyDictionary<ChatEntry, IReadOnlyList<T>> Before, IReadOnlyList<T> Trailing) Place<T>(
        IReadOnlyList<ChatEntry> entries, IEnumerable<T> items, Func<T, DateTimeOffset> at)
    {
        var before = new Dictionary<ChatEntry, List<T>>(ReferenceEqualityComparer.Instance);
        var trailing = new List<T>();
        foreach (var item in items.OrderBy(at))
        {
            var t = at(item);
            var next = entries.FirstOrDefault(e => e.Timestamp is { } ts && ts > t);
            if (next is null) { trailing.Add(item); continue; }
            if (!before.TryGetValue(next, out var list)) before[next] = list = [];
            list.Add(item);
        }
        var placed = new Dictionary<ChatEntry, IReadOnlyList<T>>(ReferenceEqualityComparer.Instance);
        foreach (var (entry, list) in before) placed[entry] = list;
        return (placed, trailing);
    }
}

/// <summary>
/// 외부 에이전트 말풍선: 지휘자가 이 방에서 부른 run_mode 실행의 응답을 그 방에 보인다.
/// 이 방 세션 기록의 run_mode 결과 머리말에 있는 runId(확정 연결)만 쓴다 — 추정 연결은 쓰지 않는다
/// (앱 세션은 결과 머리말이 늘 있어 확정으로 잡힘, 1차 확인 ebf595880b). 판정 · 서브에이전트 말풍선은 대시보드 몫.
/// runId는 이어 읽은 기록이 이미 모아 둔 것을 쓰고(세션 기록을 다시 읽지 않는다), 호출 기록은 "기록" 화면과 같은 것(CallLogCache)을 본다.
/// </summary>
public sealed class RoomRuns(CallLogCache log)
{
    /// <summary>그 방 세션 기록 · 본문에 맞춘 말풍선 자리. 기록이 없거나 읽지 못하면 비어 있다 (실패해도 화면은 그린다).</summary>
    public RunPlacement For(ChatTranscript? transcript)
    {
        if (transcript is not { FormatError: null } t || t.Entries.Count == 0) return RunPlacement.Empty;
        try
        {
            if (t.RunIds.Count == 0) return RunPlacement.Empty;
            return Place(t.Entries, CallsFor(t.RunIds).SelectMany(run => RunBubbles.ForRun(run.Key, run.Value)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return RunPlacement.Empty; // 잘못된 CallLogPath 등 — 방은 말풍선 없이 그린다
        }
    }

    /// <summary>
    /// 말풍선을 시각으로 끼운다: 말풍선 시각(호출 끝)보다 늦은 첫 말 앞. 그런 말이 없으면 맨 뒤(Trailing).
    /// 시각으로 끼우므로 같은 실행의 followUp 단계도 그때 자리에 들어간다.
    /// </summary>
    public static RunPlacement Place(IReadOnlyList<ChatEntry> entries, IEnumerable<RunBubble> bubbles)
    {
        var (before, trailing) = TimePlacement.Place(entries, bubbles, b => b.At);
        return new RunPlacement(before, trailing);
    }

    /// <summary>
    /// 호출 기록에 나온 외부 에이전트 이름들 (말풍선 이름과 같은 값 — Agent, 없으면 Model). 설정 화면 프로필 목록 (3차 e). 읽지 못하면 빈 목록.
    /// </summary>
    public IReadOnlyList<string> KnownAgents()
    {
        try
        {
            return [.. log.All.Where(r => r.RunId is not null).Select(r => r.Agent ?? r.Model).Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>실행 하나의 호출들. 이 방의 실행인지는 부르는 쪽이 For로 확인한다.</summary>
    public IReadOnlyList<CallRecord> Calls(string runId) => CallsFor([runId]) is [var run] ? run.Value : [];

    /// <summary>그 runId들의 호출 (기록에 있는 것만, 세션 차례 · 실행 안에서는 시각 순).</summary>
    private List<KeyValuePair<string, List<CallRecord>>> CallsFor(IReadOnlyList<string> runIds)
    {
        var wanted = runIds.ToHashSet(StringComparer.Ordinal);
        var byRun = log.All.Where(c => c.RunId is { } run && wanted.Contains(run)).Reverse().ToLookup(c => c.RunId!, StringComparer.Ordinal);
        return [.. runIds.Where(byRun.Contains).Select(id => KeyValuePair.Create(id, byRun[id].ToList()))];
    }
}
