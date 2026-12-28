using System.ComponentModel;
using ModelContextProtocol.Server;

namespace HB.Chat;

/// <summary>예약 작업 방의 schedule_notify. 어느 방인지는 요청 헤더의 실행 토큰으로. 실패는 '['로 시작하는 한 줄.</summary>
[McpServerToolType]
public sealed class ScheduleTools(RunTokens tokens, ScheduleRunner runner, IHttpContextAccessor http)
{
    public const string NotifyTool = "schedule_notify";

    [McpServerTool(Name = NotifyTool)]
    [Description("예약 작업이 끝나면 사용자에게 보낼 알림을 남긴다 — 이 예약의 알릴 기준에 맞을 때만 한 번 부른다. 부르지 않으면 사용자는 알림 없이 기록만 본다.")]
    public string Notify([Description("알림에 보일 글: 무엇이 어떻게 됐는지 한두 문장 (1,000자까지)")] string text)
    {
        if (tokens.RoomFor(http.HttpContext?.Request.Headers[TerminalMcp.TokenHeader]) is not { } roomId) return "[거절] 채팅방 실행에서만 쓸 수 있습니다.";
        return runner.Notify(roomId, text) is { } bad ? "[거절] " + bad : "남겼음 — 이 작업이 끝나면 사용자에게 알립니다.";
    }
}
