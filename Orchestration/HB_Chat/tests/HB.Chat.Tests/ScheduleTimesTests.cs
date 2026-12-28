namespace HB.Chat.Tests;

/// <summary>예약의 때 계산.</summary>
public sealed class ScheduleTimesTests
{
    private static readonly TimeZoneInfo Seoul = TimeZoneInfo.CreateCustomTimeZone("kst", TimeSpan.FromHours(9), "kst", "kst");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private static ScheduleWhen Daily(string at) => new(ScheduleKind.Daily, at);
    private static DateTimeOffset Kst(string at) => DateTimeOffset.Parse(at + "+09:00");

    [Theory]
    [InlineData("2026-12-28T01:59:59", "2026-12-28T02:00:00")]
    [InlineData("2026-12-28T02:00:00", "2026-12-29T02:00:00")] // 막 돈 때는 다시 고르지 않는다
    [InlineData("2026-12-31T23:00:00", "2027-01-01T02:00:00")]
    public void Daily_Next(string after, string expected) => Assert.Equal(Kst(expected), ScheduleTimes.Next(Daily("02:00"), Kst(after), Seoul));

    [Fact]
    public void Daily_Midnight() => Assert.Equal(Kst("2026-12-29T00:00:00"), ScheduleTimes.Next(Daily("00:00"), Kst("2026-12-28T00:00:00"), Seoul));

    [Theory]
    [InlineData("2026-12-28T09:00:00", "2026-12-28T09:30:00")] // 월
    [InlineData("2026-12-28T09:30:00", "2026-12-30T09:30:00")] // 월 → 수
    [InlineData("2026-12-30T10:00:00", "2027-01-04T09:30:00")] // 수 → 다음 월
    public void Weekly_Next(string after, string expected) =>
        Assert.Equal(Kst(expected), ScheduleTimes.Next(new(ScheduleKind.Weekly, "09:30", [1, 3]), Kst(after), Seoul));

    [Fact]
    public void Weekly_OneDay_ComesBackAfterAWeek() =>
        Assert.Equal(Kst("2027-01-04T09:30:00"), ScheduleTimes.Next(new(ScheduleKind.Weekly, "09:30", [1]), Kst("2026-12-28T09:30:00"), Seoul));

    [Theory]
    [InlineData(6, "2026-12-28T05:59:00", "2026-12-28T06:00:00")]
    [InlineData(6, "2026-12-28T18:00:00", "2026-12-29T00:00:00")]
    [InlineData(1, "2026-12-28T18:00:01", "2026-12-28T19:00:00")]
    public void Hours_Next(int hours, string after, string expected) =>
        Assert.Equal(Kst(expected), ScheduleTimes.Next(new(ScheduleKind.Hours, Hours: hours), Kst(after), Seoul));

    [Fact]
    public void SummerTime_MissingHour_RunsOnce_AndRepeatedHour_RunsOnce()
    {
        // 2026-03-08 02:30은 없다 → 03:30(-4). 2026-11-01 01:30은 두 번 → 먼저 온 것(-4)만
        var spring = ScheduleTimes.Next(Daily("02:30"), DateTimeOffset.Parse("2026-03-08T00:00:00-05:00"), NewYork);
        Assert.Equal(DateTimeOffset.Parse("2026-03-08T03:30:00-04:00"), spring);
        Assert.Equal(DateTimeOffset.Parse("2026-03-09T02:30:00-04:00"), ScheduleTimes.Next(Daily("02:30"), spring, NewYork));
        var autumn = ScheduleTimes.Next(Daily("01:30"), DateTimeOffset.Parse("2026-11-01T00:00:00-04:00"), NewYork);
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T01:30:00-04:00"), autumn);
        Assert.Equal(DateTimeOffset.Parse("2026-11-02T01:30:00-05:00"), ScheduleTimes.Next(Daily("01:30"), autumn, NewYork));
    }

    [Fact]
    public void ClockTurnedBack_ALittle_IsKept_ALot_IsNot()
    {
        var next = Kst("2026-12-29T02:00:00");
        Assert.True(ScheduleTimes.Plausible(Daily("02:00"), next, Kst("2026-12-28T01:59:00"), Seoul));
        Assert.False(ScheduleTimes.Plausible(Daily("02:00"), Kst("2030-01-01T02:00:00"), Kst("2026-12-28T01:59:00"), Seoul));
        Assert.True(ScheduleTimes.Plausible(Daily("02:00"), next, Kst("2026-12-31T12:00:00"), Seoul)); // 놓친 때
    }

    [Theory]
    [InlineData("Daily", "02:00", null, null, "매일 02:00")]
    [InlineData("Weekly", "09:30", new[] { 5, 1, 2, 3, 4 }, null, "월~금 09:30")]
    [InlineData("Weekly", "09:30", new[] { 0, 3, 1, 1 }, null, "월 · 수 · 일 09:30")]
    [InlineData("Hours", null, null, 6, "6시간마다")]
    [InlineData("Hours", null, null, 5, null)]
    [InlineData("Hours", null, null, 0, null)]
    [InlineData("Daily", "24:00", null, null, null)]
    [InlineData("Daily", "2:0", null, null, null)]
    [InlineData("Weekly", "09:30", new int[0], null, null)]
    [InlineData("Weekly", "09:30", new[] { 7 }, null, null)]
    [InlineData("9", "09:30", null, null, null)]
    [InlineData(null, "09:30", null, null, null)]
    public void Clean_AndText(string? kind, string? at, int[]? days, int? hours, string? text)
    {
        var (when, error) = ScheduleTimes.Clean(kind, at, days, hours);
        Assert.Equal(text, when is null ? null : ScheduleTimes.Text(when));
        Assert.Equal(text is null, error is not null);
    }
}
