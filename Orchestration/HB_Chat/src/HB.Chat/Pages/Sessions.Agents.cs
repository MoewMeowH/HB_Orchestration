using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>
/// 검토형 서브에이전트가 넘긴 결과 하나. Link는 서버 기록에 들어갔는지(Exact 그대로 · Near 거의 같음 · None 없음), RunId · Via · Similarity는 그 기록 (None이면 가장 비슷한 것).
/// Pending은 넘긴 지 얼마 안 돼 아직 기록하는 중일 수 있음.
/// </summary>
public sealed record AgentResultJson(string Key, DateTimeOffset? At, string Folder, string? Dir, string Agent, string? About, int Chars, string? Session, string Link, string? RunId, string? Via, double Similarity,
    bool Pending);

/// <summary>결과 목록. Kept는 보관한 모든 결과, Added부터 Errors까지는 마지막으로 보관한 일 (아직 없으면 At이 null).</summary>
public sealed record AgentResultsJson(IReadOnlyList<string> Agents, IReadOnlyList<AgentResultJson> Results, string Archive, int Kept, int Unreadable, DateTimeOffset? SyncedAt, int Added, int Scanned, int NoResult,
    IReadOnlyList<string> Errors);

/// <summary>결과의 원문. AgentId · Cwd는 서브에이전트의 것.</summary>
public sealed record AgentTextJson(AgentResultJson Result, string AgentId, string? Cwd, string Text);

public sealed partial class SessionsModel
{
    /// <param name="days">최근 며칠. 0이면 전체. 넘긴 때를 모르는 결과는 늘 보인다.</param>
    /// <param name="missing">서버 기록에 없는 것만.</param>
    public async Task<IActionResult> OnGetAgentsJsonAsync(int days = 30, string? agent = null, bool missing = false)
    {
        if (Calls() is not { } calls) return Unreadable();
        var s = await LoadAsync(calls);
        var since = DateTimeOffset.Now.AddDays(-Math.Clamp(days, 0, 3650));
        var shown = s.Views.Where(v => (days <= 0 || v.Result.ReturnedAt is null || v.Result.ReturnedAt >= since) && (string.IsNullOrEmpty(agent) || v.Result.AgentType == agent)
            && (!missing || v.Link.Kind == SubagentLinkKind.None));
        return Json(new AgentResultsJson(SubagentArchive.ReviewerTypes, [.. shown.Select(Result)], s.Folder, s.Views.Count, s.Unreadable, s.LastSyncAt, s.LastSync?.Added ?? 0, s.LastSync?.Scanned ?? 0,
            s.LastSync?.NoResult ?? 0, s.LastSync?.Errors is { Count: > 0 } errors ? OnPhone ? [$"{errors.Count}개 (까닭은 PC에서 보여요)"] : errors : []));
    }

    public async Task<IActionResult> OnGetAgentJsonAsync(string key)
    {
        if (Calls() is not { } calls) return Unreadable();
        return (await LoadAsync(calls)).Views.FirstOrDefault(v => v.Result.Key == key) is { } v
            ? Json(new AgentTextJson(Result(v), v.Result.AgentId, v.Result.Cwd, v.Result.Message)) : NotFound("보관하지 않은 결과예요.");
    }

    /// <summary>최근 7일에 넘겼는데 서버 기록에 없는 결과 수.</summary>
    public async Task<IActionResult> OnGetMissingJsonAsync() =>
        Calls() is { } calls ? Json(SubagentResultsService.UnrecordedRecent((await LoadAsync(calls)).Views)) : Unreadable();

    private async Task<SubagentResultsService.Snapshot> LoadAsync(IReadOnlyList<CallRecord> calls)
    {
        var (s, hidden) = (await scan.InTurnAsync(() => agents.Load(calls), HttpContext.RequestAborted), Hidden());
        return hidden.Count == 0 ? s : s with { Views = [.. s.Views.Where(v => v.Result.SessionId is not { } id || !hidden.Contains(id))] };
    }

    private static AgentResultJson Result(SubagentView v) => new(v.Result.Key, v.Result.ReturnedAt, FolderName.Of(v.Result.ProjectDir), v.Result.ProjectDir, v.Result.AgentType, v.Result.Description,
        v.Result.Message.Length, v.Result.SessionId, v.Link.Kind.ToString(), v.Link.RunId, v.Link.Via, v.Link.Similarity, SubagentResultsService.MaybePending(v));
}
