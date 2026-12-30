using System.Text.Json;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace HB.Chat.Pages;

/// <summary>호출 하나 (실행의 한 단계, 재시도마다 따로). Problem은 실패한 까닭 한 줄, Attempts는 그 단계를 여러 번 시도했을 때만. Estimate는 토큰이 어림값인 까닭.</summary>
public sealed record RunStepJson(string Id, int? Step, string? Role, string Agent, string Model, string? Effort, long? In, long? Out, string? Estimate, long Ms,
    bool Ok, string? Problem, int Warnings, int Attempt, int? Attempts);

/// <summary>실행 하나. Text는 부른 까닭, 없으면 답의 앞부분. Steps는 조건에 맞은 호출만.</summary>
public sealed record RunItemJson(string? RunId, string Mode, DateTimeOffset At, string Project, string Text, int Verdicts, IReadOnlyList<RunStepJson> Steps);

/// <summary>고른 조건의 합계. CacheRate는 캐시 값을 준 호출만 센 비율, CacheUnknown은 값을 주지 않은 호출 수.</summary>
public sealed record RunTotalsJson(int Calls, int Failures, double AverageSeconds, long In, long Out, long Reasoning, long Cached, long CacheWrite, double? CacheRate, int CacheUnknown,
    string? Estimate, IReadOnlyList<ProviderCallsJson> Providers);

public sealed record ProviderCallsJson(string Name, int Calls);

/// <summary>오늘 0시부터 쓴 토큰 (거르기와 무관). Paid는 그 가운데 구독이 아니라 쓴 만큼 내는 것, WeekAverage는 어제까지 7일의 하루 평균.</summary>
public sealed record TodayTokensJson(long In, long Out, long Paid, long WeekAverage, string? Estimate);

public sealed record DayTokensJson(string Day, long Tokens, int Calls);

/// <summary>실행 목록. Count는 조건에 맞은 실행 수 — Runs보다 많으면 더 있다. Days는 하루도 빠짐없이, 하루뿐이면 비어 있다.</summary>
public sealed record RunListJson(IReadOnlyList<string> Modes, IReadOnlyList<string> Providers, TodayTokensJson Today, RunTotalsJson Totals, IReadOnlyList<DayTokensJson> Days,
    int Count, IReadOnlyList<RunItemJson> Runs);

/// <summary>"기록" 화면의 실행: 목록과 호출 상세 (Runs.Call.cs). 보기만 한다 — 화면은 React가 그리고 여기는 JSON만 준다.</summary>
public sealed partial class RunsModel(IOptions<RecordReadOptions> options, CallLogCache log, VerdictLogCache verdicts, ModesConfigService modes) : PageModel
{
    private const int PreviewChars = 200;

    /// <param name="days">최근 며칠. 0이면 전체.</param>
    /// <param name="run">이 실행 번호로 시작하는 것만.</param>
    /// <param name="take">받을 실행 수 — "더 보기"가 늘린다.</param>
    public IActionResult OnGetListJson(int days = 7, string? mode = null, string? provider = null, string? run = null, string? q = null, bool fail = false, int take = 60)
    {
        if (Read() is not { } all || Judged() is not { } latest) return Unreadable();
        var since = DateTimeOffset.Now.AddDays(-Math.Clamp(days, 0, 3650));
        (run, q) = (run?.Trim(), q?.Trim());
        var calls = all.Where(c => (days <= 0 || c.Timestamp >= since) && (!fail || !c.Success)
            && (string.IsNullOrEmpty(mode) || c.Tool == mode) && (string.IsNullOrEmpty(provider) || CallQuery.ProviderOf(c) == provider)
            && (string.IsNullOrEmpty(run) || c.RunId?.StartsWith(run, StringComparison.OrdinalIgnoreCase) == true)
            && (string.IsNullOrEmpty(q) || CallQuery.Matches(c, q))).ToList();
        var runs = calls.GroupBy(c => c.RunId ?? c.Id).ToList(); // 최신 호출이 앞이라 실행도 최신 순
        var shown = runs.Take(take).ToList();
        var ids = shown.Select(g => g.Key).ToHashSet();
        var attempts = Attempts(all.Where(c => c.RunId is { } id && ids.Contains(id)));
        var judged = latest.Where(v => ids.Contains(v.RunId)).CountBy(v => v.RunId).ToDictionary();
        return Json(new RunListJson([.. all.Select(c => c.Tool).Distinct().Order()], [.. all.Select(CallQuery.ProviderOf).Distinct().Order()], Today(all), Totals(calls), Daily(calls),
            runs.Count, [.. shown.Select(g => Item(g, attempts, judged.GetValueOrDefault(g.Key)))]));
    }

    private static RunItemJson Item(IGrouping<string, CallRecord> run, Dictionary<(string, int), int> attempts, int verdicts)
    {
        var calls = run.OrderBy(c => c.Step).ThenBy(c => c.Attempt ?? 1).ToList();
        var first = calls[0];
        return new(first.RunId, first.Tool, calls.Min(c => c.Timestamp), FolderName.Of(first.ProjectDir), Preview(string.IsNullOrWhiteSpace(first.Reason) ? first.Response : first.Reason), verdicts,
            [.. calls.Select(c => Step(c, attempts))]);
    }

    private static RunStepJson Step(CallRecord c, Dictionary<(string, int), int> attempts) => new(c.Id, c.Step, c.Role, c.Agent ?? c.Tool, c.Model, c.ReasoningEffort, c.InputTokens, c.OutputTokens, EstimateLabel.Of(c), c.ElapsedMs,
        c.Success, c.Success ? null : string.Join(": ", new[] { c.ErrorKind, Preview(c.Error) }.Where(s => !string.IsNullOrEmpty(s))), c.Warnings.Count, c.Attempt ?? 1,
        c is { RunId: { } run, Step: { } step } && attempts.GetValueOrDefault((run, step)) is > 1 and var tries ? tries : null);

    /// <summary>실행 · 단계마다 시도 수 — 거른 것이 아니라 그 실행 전체에서 센다.</summary>
    private static Dictionary<(string, int), int> Attempts(IEnumerable<CallRecord> calls) => calls.Where(c => c is { RunId: not null, Step: not null }).CountBy(c => (c.RunId!, c.Step!.Value)).ToDictionary();

    private TodayTokensJson Today(IReadOnlyList<CallRecord> all)
    {
        var today = new DateTimeOffset(DateTime.Today);
        var calls = all.Where(c => c.Timestamp >= today).ToList();
        return new(calls.Sum(c => c.InputTokens ?? 0), calls.Sum(c => c.OutputTokens ?? 0), modes.McpOptionsOrDefault().Budget.CountedTokens(calls),
            all.Where(c => c.Timestamp < today && c.Timestamp >= today.AddDays(-7)).Sum(Tokens) / 7, EstimateLabel.OfSum(calls));
    }

    private static RunTotalsJson Totals(List<CallRecord> calls)
    {
        var cached = calls.Where(c => c.InputTokens is not null && c.CachedInputTokens is not null && c.Estimate is null).ToList();
        var read = cached.Sum(c => c.CachedInputTokens ?? 0);
        return new(calls.Count, calls.Count(c => !c.Success), calls.Count == 0 ? 0 : calls.Average(c => c.ElapsedMs) / 1000, calls.Sum(c => c.InputTokens ?? 0), calls.Sum(c => c.OutputTokens ?? 0),
            calls.Sum(c => c.ReasoningTokens ?? 0), read, calls.Sum(c => c.CacheWriteTokens ?? 0), cached.Sum(c => c.InputTokens ?? 0) is > 0 and var input ? (double)read / input : null,
            calls.Count(c => c.InputTokens is not null && c.CachedInputTokens is null && c.Estimate is null), EstimateLabel.OfSum(calls),
            [.. calls.CountBy(CallQuery.ProviderOf).OrderByDescending(p => p.Value).Select(p => new ProviderCallsJson(p.Key, p.Value))]);
    }

    private static IReadOnlyList<DayTokensJson> Daily(List<CallRecord> calls)
    {
        var days = calls.GroupBy(c => DateOnly.FromDateTime(c.Timestamp.LocalDateTime)).ToDictionary(g => g.Key, g => (Tokens: g.Sum(Tokens), Calls: g.Count()));
        if (days.Count < 2) return [];
        var first = days.Keys.Min();
        return [.. Enumerable.Range(0, days.Keys.Max().DayNumber - first.DayNumber + 1).Select(first.AddDays).Select(d => (Day: d, Of: days.GetValueOrDefault(d)))
            .Select(d => new DayTokensJson(d.Day.ToString("MM-dd"), d.Of.Tokens, d.Of.Calls))];
    }

    private static long Tokens(CallRecord c) => (c.InputTokens ?? 0) + (c.OutputTokens ?? 0);

    /// <summary>한 줄로 줄인 앞부분 — 제목과 코드 울타리 줄은 뺀다.</summary>
    private static string Preview(string? text)
    {
        var line = string.Join(' ', (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("```")));
        return line.Length <= PreviewChars ? line : line[..PreviewChars] + "…";
    }

    private IReadOnlyList<CallRecord>? Read() => Try(() => log.All);
    private IReadOnlyList<VerdictRecord>? Judged() => Try(() => verdicts.Latest);

    private static T? Try<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private ObjectResult Unreadable() => StatusCode(StatusCodes.Status503ServiceUnavailable, "기록 파일을 읽지 못했어요.");

    private JsonResult Json(object value)
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(value, JsonSerializerOptions.Web);
    }
}
