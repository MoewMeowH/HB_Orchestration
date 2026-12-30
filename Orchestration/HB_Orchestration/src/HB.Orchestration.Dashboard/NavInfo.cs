using HB.Orchestration.Records;
using HB.Orchestration.Shared;

namespace HB.Orchestration.Dashboard;

/// <summary>
/// 머리줄의 탭 숫자와 '경로 정보'. 모든 화면이 쓰므로 잠깐(<see cref="Keep"/>) 갖고 있고, 하나를 못 읽어도 화면은 뜬다 (그 숫자만 빠진다).
/// </summary>
public sealed class NavInfo(CallLogCache log, VerdictLogCache verdicts, SubagentResultsService subagents, ModesConfigService modes,
    ClaudeSessionsService sessions, ChatAppRooms rooms, Microsoft.Extensions.Options.IOptions<RecordReadOptions> options, ILogger<NavInfo> logger)
{
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(15);

    /// <param name="Runs">최근 7일 실행 수 (실행 번호가 없는 기록은 한 건씩).</param>
    /// <param name="Adoption">최근 30일 판정의 채택률.</param>
    /// <param name="Unrecorded">최근 7일 기록 없는 서브에이전트 결과.</param>
    public sealed record Counts(int? Runs, double? Adoption, int Unrecorded, int? Modes);

    private readonly Lock _gate = new();
    private (DateTime At, Counts Value)? _cached;

    public Counts Current
    {
        get
        {
            lock (_gate)
            {
                if (_cached is { } c && DateTime.UtcNow - c.At < Keep) return c.Value;
                var value = Read();
                _cached = (DateTime.UtcNow, value);
                return value;
            }
        }
    }

    public IReadOnlyList<(string Label, string Path)> Paths
    {
        get
        {
            var list = new List<(string, string)>
            {
                ("실행 기록", options.Value.ResolvedLogPath),
                ("판정 기록", verdicts.Path),
                ("Claude Code 세션", sessions.Root),
                ("채팅 앱 방 목록", rooms.Path),
            };
            if (modes.McpConfigDir is { } dir) list.Add(("MCP 서버 폴더 (modes.json · appsettings.json)", dir));
            return list;
        }
    }

    private Counts Read()
    {
        IReadOnlyList<CallRecord> calls = Try(() => log.All) ?? [];
        var week = DateTimeOffset.Now.AddDays(-7);
        return new Counts(
            Runs: calls.Count == 0 ? null : calls.Where(c => c.Timestamp >= week).Select(c => c.RunId ?? c.Id).Distinct().Count(),
            Adoption: Try(() => Rate(VerdictStats.Build(verdicts.Latest, calls, DateTimeOffset.Now.AddDays(-30)).ByAgent)),
            Unrecorded: subagents.UnrecordedRecent(calls),
            Modes: Try<int?>(() => modes.Load().Typed.Modes.Count));
    }

    /// <summary>여러 줄을 합친 채택률.</summary>
    public static double? Rate(IEnumerable<VerdictRow> rows)
    {
        var all = new VerdictRow("");
        foreach (var r in rows)
        {
            all.Adopted += r.Adopted;
            all.Partial += r.Partial;
            all.Rejected += r.Rejected;
        }
        return all.Rate;
    }

    private T? Try<T>(Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "머리줄 숫자를 읽지 못함");
            return default;
        }
    }
}
