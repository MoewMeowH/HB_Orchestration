using System.Text.Json;
using HB.Orchestration.Records;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace HB.Chat.Pages;

/// <summary>지휘자 판정 모음. Rate는 모두 합친 채택률, Alone은 지휘자만 찾은 것, Unjudged는 앞의 몇 개만 (전체 수는 UnjudgedCount).</summary>
public sealed record VerdictsJson(double? Rate, int JudgedRuns, IReadOnlyList<VerdictRow> Agents, IReadOnlyList<VerdictRow> Roles, IReadOnlyList<VerdictRow> Alone,
    IReadOnlyList<RunVerdictJson> Recent, int UnjudgedCount, IReadOnlyList<UnjudgedRun> Unjudged, RequestSummary Requests);

/// <summary>"기록" 화면의 판정: 에이전트 · 모드마다 지적이 얼마나 받아들여졌는지.</summary>
public sealed class VerdictsModel(CallLogCache log, VerdictLogCache verdicts) : PageModel
{
    private const int MaxUnjudged = 30;

    /// <param name="days">최근 며칠 안에 시작한 실행만. 0이면 전체.</param>
    public IActionResult OnGetVerdictsJson(int days = 30)
    {
        Response.Headers.CacheControl = "no-store";
        VerdictSummary s;
        try { s = VerdictStats.Build(verdicts.Latest, log.All, days > 0 ? DateTimeOffset.Now.AddDays(-Math.Min(days, 3650)) : null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return StatusCode(StatusCodes.Status503ServiceUnavailable, "판정 기록을 읽지 못했어요."); }
        return new JsonResult(new VerdictsJson(VerdictStats.Rate(s.ByAgent), s.JudgedRuns, s.ByAgent, s.ByModeRole, s.ClaudeOnlyByMode,
            [.. s.Recent.Select(RunVerdictJson.Of)], s.Unjudged.Count, [.. s.Unjudged.Take(MaxUnjudged)], s.Requests!), JsonSerializerOptions.Web);
    }
}
