using HB.Orchestration.Shared;

namespace HB.Orchestration.Records;

/// <summary>실행 목록의 거르기 규칙 — 대시보드와 채팅 앱이 같은 것을 찾는다.</summary>
public static class CallQuery
{
    /// <summary>검색어. Id·RunId는 앞부분 일치, 나머지(이유·역할·에이전트·모델·파일·응답·오류)는 부분 일치.</summary>
    public static bool Matches(CallRecord c, string q)
    {
        if (c.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (c.RunId?.StartsWith(q, StringComparison.OrdinalIgnoreCase) ?? false) return true;

        bool Has(string? text) => text?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false;
        return Has(c.Reason) || Has(c.Role) || Has(c.Agent) || Has(c.Model) || Has(c.Tool)
            || c.Files.Any(Has) || c.Context.Any(Has)
            || Has(c.Response) || Has(c.Error);
    }

    /// <summary>예전(GptAgents 시절) 기록은 Provider가 없으므로 openai로 본다.</summary>
    public static string ProviderOf(CallRecord c) => c.Provider ?? "openai";
}
