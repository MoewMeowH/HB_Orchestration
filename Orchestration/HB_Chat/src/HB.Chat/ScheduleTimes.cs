using System.Globalization;
using System.Text.Json.Serialization;

namespace HB.Chat;

[JsonConverter(typeof(JsonStringEnumConverter<ScheduleKind>))]
public enum ScheduleKind
{
    Daily,
    /// <summary>고른 요일마다.</summary>
    Weekly,
    /// <summary>몇 시간마다 — 자정부터 센 정각 (6시간이면 0 · 6 · 12 · 18시).</summary>
    Hours,
}

/// <summary>예약이 도는 때. At은 "HH:mm"(매일 · 요일), Days는 요일(일요일 0), Hours는 간격(시간). 안 쓰는 칸은 null.</summary>
public sealed record ScheduleWhen(ScheduleKind Kind, string? At = null, IReadOnlyList<int>? Days = null, int? Hours = null);

/// <summary>예약의 때 계산. 시각은 이 PC의 시계로 본다.</summary>
public static class ScheduleTimes
{
    public static readonly IReadOnlyList<int> HourSteps = [1, 2, 3, 4, 6, 8, 12];

    private const string DayNames = "일월화수목금토";

    /// <summary>화면이 보낸 값을 다듬는다. 안 되면 Error.</summary>
    public static (ScheduleWhen? When, string? Error) Clean(string? kind, string? at, IEnumerable<int>? days, int? hours)
    {
        if (!Enum.TryParse<ScheduleKind>(kind, out var k) || !Enum.IsDefined(k)) return (null, "언제 돌지 고르세요.");
        if (k == ScheduleKind.Hours) return hours is { } h && HourSteps.Contains(h) ? (new(k, Hours: h), null) : (null, "고를 수 없는 간격이에요.");
        if (Time(at) is not { } time) return (null, "시각을 고르세요.");
        var clean = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (k == ScheduleKind.Daily) return (new(k, clean), null);
        int[] picked = [.. (days ?? []).Distinct().Order()];
        return picked.Length == 0 || picked.Any(d => d is < 0 or > 6) ? (null, "요일을 고르세요.") : (new(k, clean, picked), null);
    }

    /// <summary>파일에서 읽은 때를 쓸 수 있는지.</summary>
    public static bool Valid(ScheduleWhen? when) => when is not null && Clean(when.Kind.ToString(), when.At, when.Days, when.Hours).Error is null;

    /// <summary>
    /// after 다음에 도는 때. 시계가 앞으로 넘어가 없는 시각(서머타임)은 넘어간 만큼 뒤로, 두 번 오는 시각은 먼저 온 것만.
    /// </summary>
    public static DateTimeOffset Next(ScheduleWhen when, DateTimeOffset after, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(after, zone).Date;
        for (var day = 0; day <= 8; day++)
        {
            var date = today.AddDays(day);
            if (when.Kind == ScheduleKind.Weekly && !when.Days!.Contains((int)date.DayOfWeek)) continue;
            IEnumerable<TimeOnly> times = when.Kind == ScheduleKind.Hours
                ? Enumerable.Range(0, 24 / when.Hours!.Value).Select(i => new TimeOnly(i * when.Hours.Value, 0))
                : [Time(when.At)!.Value];
            foreach (var time in times)
                if (At(date + time.ToTimeSpan(), zone) is var at && at > after) return at;
        }
        throw new InvalidOperationException("다음 때를 찾지 못했습니다.");
    }

    /// <summary>
    /// 적어 둔 다음 때를 그대로 쓸 수 있는지. 시계를 조금 되돌린 것은 그대로 두고(같은 때에 두 번 돌지 않게),
    /// 하루 넘게 어긋났으면(시계가 틀렸다가 고쳐짐) 다시 계산해야 한다.
    /// </summary>
    public static bool Plausible(ScheduleWhen when, DateTimeOffset nextAt, DateTimeOffset now, TimeZoneInfo? zone = null) => nextAt <= Next(when, now.AddDays(1), zone);

    /// <summary>"매일 02:00" · "월~금 09:30" · "월 · 수 09:30" · "6시간마다".</summary>
    public static string Text(ScheduleWhen when) => when.Kind switch
    {
        ScheduleKind.Daily => $"매일 {when.At}",
        ScheduleKind.Hours => $"{when.Hours}시간마다",
        _ => $"{DaysText(when.Days!)} {when.At}",
    };

    private static string DaysText(IReadOnlyList<int> days) =>
        days.Count == 7 ? "매일"
        : days.SequenceEqual([1, 2, 3, 4, 5]) ? "월~금"
        : string.Join(" · ", days.OrderBy(d => (d + 6) % 7).Select(d => DayNames[d]));

    private static TimeOnly? Time(string? at) => TimeOnly.TryParseExact(at, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static DateTimeOffset At(DateTime local, TimeZoneInfo zone)
    {
        // 없는 시각은 넘어가기 전 시차로 읽는다 — 02:30이 없는 날에는 03:30
        if (zone.IsInvalidTime(local)) return new DateTimeOffset(local, zone.GetUtcOffset(local.AddHours(-3)));
        return new DateTimeOffset(local, zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local));
    }
}
