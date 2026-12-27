namespace HB.Chat;

/// <summary>구독 한도 창을 화면에 보일 값으로.</summary>
public static class LimitText
{
    /// <summary>보일 사용률: 반올림한 정수(표시 · 색이 같은 값을 쓰게). 그 창의 초기화 시각이 지났으면 null(예전 값을 보이지 않음).</summary>
    public static double? Shown(LimitWindow w, DateTimeOffset now) =>
        w.ResetsAt is { } r && r <= now ? null : w.Percent is { } p ? Rounded(p) : null;

    public static double Rounded(double percent) => Math.Round(percent, MidpointRounding.AwayFromZero);

    /// <summary>색: 80% 이상 warn · 95% 이상 err.</summary>
    public static string? Level(double? shown) => shown >= 95 ? "err" : shown >= 80 ? "warn" : null;

    /// <summary>사용률 글. AGY는 사용률이 없으면 창 상태 글(꺼짐 · 남음 N) — Claude 상태는 영어 원문이라 "?" 그대로.</summary>
    public static string Percent(double? shown, LimitWindow w, DateTimeOffset now, bool agy = false) =>
        shown is { } p ? $"{p:0}%" : w.ResetsAt is { } r && r <= now ? "초기화됨" : agy && w.Percent is null && w.Status is { } note ? note : "?";

    /// <summary>"초기화 14:30 (2시간 5분 뒤)" — 지났으면 "초기화됨".</summary>
    public static string Reset(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } r) return "";
        if (r <= now) return "초기화됨";
        var left = r - now;
        var span = left.TotalDays >= 1 ? $"{(int)left.TotalDays}일 {left.Hours}시간" : left.TotalHours >= 1 ? $"{(int)left.TotalHours}시간 {left.Minutes}분" : $"{Math.Max(1, left.Minutes)}분";
        return $"초기화 {r.ToLocalTime():MM-dd HH:mm} ({span} 뒤)";
    }

    /// <summary>
    /// "지금 빠르기면 오후 3시 반쯤 바닥나요". 5시간 창은 30분 단위, 7일 창은 하루를 넷으로 — 되돌려 재 보면 각각 20분 · 반나절쯤 빗나간다. 어림이 없으면 null.
    /// </summary>
    public static string? Pace(LimitForecast? forecast, LimitWindow w, DateTimeOffset now) => forecast is null ? null
        : forecast.RunsOutAt is { } end ? $"지금 빠르기면 {(w.IsWeekly ? DayPart(end, now) : HalfHour(end, w.ResetsAt ?? end, now))} 바닥나요"
        : "지금 빠르기면 초기화 전에 안 바닥나요";

    private static string HalfHour(DateTimeOffset end, DateTimeOffset reset, DateTimeOffset now)
    {
        var half = TimeSpan.FromMinutes(30).Ticks;
        var at = end.ToLocalTime().DateTime;
        at = new DateTime((at.Ticks + half / 2) / half * half);
        if (at > reset.ToLocalTime().DateTime) at = at.AddTicks(-half); // 초기화된 뒤에 바닥난다고 하지 않게
        if (end - now < TimeSpan.FromMinutes(15) || at <= now.ToLocalTime().DateTime) return "곧";
        var day = at.Hour > 0 && at.Date > now.ToLocalTime().Date ? "내일 " : ""; // 밤 12시는 날짜를 붙이면 헷갈린다
        var hour = at.Hour switch { 0 => "밤 12", < 6 and var h => $"새벽 {h}", < 12 and var h => $"오전 {h}", 12 => "낮 12", var h => $"오후 {h - 12}" };
        return $"{day}{hour}시{(at.Minute == 30 ? " 반" : "")}쯤";
    }

    private static string DayPart(DateTimeOffset end, DateTimeOffset now)
    {
        var at = end.ToLocalTime().DateTime;
        var days = (at.Date - now.ToLocalTime().Date).Days;
        var day = days switch { 0 => "오늘", 1 => "내일", _ => (days >= 7 ? "다음 주 " : "") + "일월화수목금토"[(int)at.DayOfWeek] + "요일" };
        return $"{day} {at.Hour switch { < 6 => "새벽", < 12 => "오전", < 18 => "오후", _ => "밤" }}쯤";
    }

    /// <summary>받은 값이 없을 때의 안내.</summary>
    public static string Missing(string source) => source switch
    {
        "Claude" => "아직 받은 값이 없어요 — HB_Chat에서 Claude를 한 번 돌리면 보여요.",
        "Codex" => "Codex 계정 조회 · 세션 기록에서 한도 값을 받지 못했어요.",
        _ => "agy에서 받은 값이 없어요 — 설정 'agy' 칸의 넣을 JSON(statusLine)을 agy 설정에 넣고 agy를 띄우면 보여요.",
    };

    /// <summary>요약 줄에 보일 창 — AGY는 창이 4개라 쓴 창만.</summary>
    public static IEnumerable<LimitWindow> InSummary(string source, LimitSnapshot s, DateTimeOffset now) =>
        source == "AGY" ? s.Windows.Where(w => Shown(w, now) is > 0 || w.Status is not null) : s.Windows;
}
