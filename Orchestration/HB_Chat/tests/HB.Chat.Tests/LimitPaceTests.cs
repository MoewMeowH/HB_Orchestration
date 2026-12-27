using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HB.Chat.Tests;

/// <summary>한도가 언제 바닥날지 어림: 빠르기를 보는 동안 · 자료가 모자랄 때 · 초기화 · 계정 바뀜 · 시각 글.</summary>
public sealed class LimitPaceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Local)); // 일요일
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-pace-").FullName;
    private readonly LimitPace _pace;

    public LimitPaceTests() => _pace = new(() => _dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private string HistoryPath => Path.Combine(_dir, "limit-history.json");

    /// <summary>창 하나를 본다. at · reset은 Now에서 잰 분.</summary>
    private void See(double at, double percent, double reset, string name = "five_hour") =>
        _pace.Note([new LimitSnapshot("claude", Now.AddMinutes(at), [new LimitWindow(name, percent, Now.AddMinutes(reset), null)])]);

    /// <summary>바닥나는 때(Now에서 잰 분). 안 바닥나면 -1, 어림하지 않으면 null.</summary>
    private double? Ends(double percent, double reset, string name = "five_hour", double seen = 0, double now = 0) =>
        _pace.Forecast("claude", new LimitWindow(name, percent, Now.AddMinutes(reset), null), Now.AddMinutes(seen), Now.AddMinutes(now)) is { } f
            ? f.RunsOutAt is { } at ? Math.Round((at - Now).TotalMinutes, 1) : -1 : null;

    [Fact]
    public void FirstSight_UsesWindowStart()
    {
        See(0, 50, 180); // 2시간 전에 시작 — 그동안 50%
        Assert.Equal(120, Ends(50, 180));
        See(1, 51, 100);
        Assert.Equal(-1, Ends(51, 100, seen: 1, now: 1)); // 3시간 20분에 51%면 1시간 40분 안에는 안 바닥난다
    }

    [Fact]
    public void TooEarly_OrTooOld_OrFull_IsNotGuessed()
    {
        See(0, 30, 285); // 시작한 지 15분
        Assert.Null(Ends(30, 285));
        See(0, 50, 180, "b-5h");
        Assert.Equal(120, Ends(50, 180, "b-5h", now: 30));
        Assert.Null(Ends(50, 180, "b-5h", now: 31)); // 받은 지 오래됨
        Assert.Null(Ends(50, -1, "b-5h")); // 초기화 시각이 지남
        See(1, 100, 180, "b-5h");
        Assert.Null(Ends(100, 180, "b-5h", seen: 1, now: 1));
        See(0, 50, 180, "90분");
        Assert.Null(Ends(50, 180, "90분")); // 길이를 모르는 이름
        Assert.Null(_pace.Forecast("claude", new LimitWindow("five_hour", 50, null, null), Now, Now));
    }

    [Fact]
    public void LooksAtLastHourOnly()
    {
        See(-165, 5, 130);
        See(-60, 6, 130); // 천천히 쓰다가
        See(0, 36, 130); // 한 시간에 30
        Assert.Equal(128, Ends(36, 130));
        Assert.Equal(-1, Ends(36, 127)); // 초기화가 먼저
    }

    [Fact]
    public void AfterRest_UsesRecentPace()
    {
        See(-200, 60, 100);
        See(-10, 60, 100); // 오래 쉬었다 — 같은 값을 계속 봄
        See(0, 80, 100);
        Assert.Equal(60, Ends(80, 100)); // 최근 한 시간에 20
    }

    /// <summary>앱이 꺼져 있던 동안은 앞뒤 값 사이를 고르게 오른 것으로 본다 — 한꺼번에 오른 것으로 치지 않는다.</summary>
    [Fact]
    public void Gap_IsSpreadEvenly()
    {
        See(-240, 10, 60);
        See(0, 50, 60); // 네 시간에 40
        Assert.Equal(-1, Ends(50, 60));
    }

    [Fact]
    public void BarelyMoved_SaysSafeOnlyWhenSure()
    {
        See(-120, 40, 60);
        See(0, 41, 60);
        Assert.Equal(-1, Ends(41, 60));
        See(-120, 98, 60, "gemini-5h");
        See(-1, 98.5, 60, "gemini-5h");
        Assert.Null(Ends(98.5, 60, "gemini-5h", seen: -1)); // 조금만 더 써도 바닥 — 말하지 않는다
    }

    /// <summary>초기화되거나 다른 계정(초기화가 17분 다름)의 값이 오면 이어서 재지 않는다. 몇 초 흔들리는 것은 같은 주기다.</summary>
    [Fact]
    public void NewPeriod_StartsOver_JitterDoesNot()
    {
        See(-60, 90, 10);
        See(0, 3, 299);
        Assert.Null(Ends(3, 299));

        See(-60, 20, 120, "a-5h");
        See(0, 60, 120.4, "a-5h");
        Assert.Equal(60, Ends(60, 120.4, "a-5h"));
        See(1, 61, 137, "a-5h"); // 다른 계정: 164분 동안 61
        Assert.Equal(105.9, Ends(61, 137, "a-5h", seen: 1, now: 1));
    }

    [Fact]
    public void SmallDropIgnored_BigDropStartsOver()
    {
        See(-60, 40, 200);
        See(-30, 50, 200);
        See(-20, 47, 200); // 엇갈려 온 값
        See(0, 60, 200);
        Assert.Equal(120, Ends(60, 200));
        See(10, 5, 200); // 초기화 시각은 그대로인데 뚝 떨어짐
        Assert.Null(Ends(5, 200, seen: 10, now: 10));
        See(40, 20, 200); // 30분에 15
        Assert.Equal(200, Ends(20, 204, seen: 40, now: 40));
        Assert.Equal(-1, Ends(20, 199, seen: 40, now: 40));
    }

    [Fact]
    public void Weekly_LooksAtDay_NewNamesToo()
    {
        const double Day = 1440;
        See(-2 * Day, 10, 3 * Day, "seven_day_new");
        See(-Day, 20, 3 * Day, "seven_day_new");
        See(0, 60, 3 * Day, "seven_day_new");
        Assert.Equal(Day, Ends(60, 3 * Day, "seven_day_new"));
        See(0, 30, 6.6 * Day, "seven_day"); // 시작한 지 10시간쯤
        Assert.Null(Ends(30, 6.6 * Day, "seven_day"));
    }

    /// <summary>끝없이 늘지 않는다: 1 이상 오른 때만 한 칸. 앱을 다시 켜도 이어진다. 깨진 파일은 처음부터.</summary>
    [Fact]
    public void History_StaysSmall_Persists_SurvivesBrokenFile()
    {
        for (var i = 0; i < 3000; i++) See(-100 + i / 30.0, Math.Min(99, i / 30.0 + (i % 3 == 0 ? 0.4 : 0)), 200);
        var text = File.ReadAllText(HistoryPath);
        Assert.InRange(text.Split("\"percent\"").Length - 1, 50, 100);
        Assert.NotNull(new LimitPace(() => _dir).Forecast("claude", new LimitWindow("five_hour", 99, Now.AddMinutes(200), null), Now, Now));

        foreach (var broken in new[] { "{", "null", "[]", """{"windows":{"claude/five_hour":null}}""", """{"windows":{"claude/five_hour":{"resetsAt":"2026-12-27T07:50:00Z","steps":[null]}}}""" })
        {
            File.WriteAllText(HistoryPath, broken);
            See(0, 50, 180);
            Assert.Equal(120, Ends(50, 180));
        }
    }

    /// <summary>읽어 둔 앞 주기 값이 새 주기 값보다 늦게 와도 모은 기록이 남는다.</summary>
    [Fact]
    public void LateValueOfOldPeriod_KeepsNewHistory()
    {
        See(-60, 6, 130);
        See(0, 36, 130);
        See(-61, 90, -30);
        Assert.Equal(128, Ends(36, 130));
    }

    /// <summary>기록을 잠깐 읽지 못한 동안 온 값이 그때까지의 기록을 덮지 않는다.</summary>
    [Fact, SupportedOSPlatform("windows")]
    public void UnreadableHistory_IsNotOverwritten()
    {
        See(-60, 6, 130);
        See(0, 36, 130);
        var file = new FileInfo(HistoryPath);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny); // 읽기만 막혀 바꿔 쓰기는 된다
        var access = file.GetAccessControl();
        access.AddAccessRule(deny);
        file.SetAccessControl(access);
        See(1, 50, 200, "b-5h");
        access = file.GetAccessControl();
        access.RemoveAccessRule(deny);
        file.SetAccessControl(access);
        Assert.Equal(128, Ends(36, 130));
    }

    [Fact]
    public void Limits_RecordsWhatItSees()
    {
        var limits = new UsageLimits(() => _dir, () => _dir);
        limits.SaveClaude(new RateLimitEvent([new LimitWindow("five_hour", 50, Now.AddMinutes(180), null)], null, null), Now);
        Assert.Equal(Now.AddMinutes(120), limits.Pace.Forecast("claude", limits.Claude()!.Windows[0], Now, Now)!.RunsOutAt);
    }

    [Theory]
    [InlineData("12:00", "15:20", "17:00", "오후 3시 반쯤")]
    [InlineData("12:00", "15:10", "17:00", "오후 3시쯤")]
    [InlineData("08:00", "11:50", "13:00", "낮 12시쯤")]
    [InlineData("08:00", "09:40", "13:00", "오전 9시 반쯤")]
    [InlineData("22:00", "24:05", "26:00", "밤 12시쯤")]
    [InlineData("22:00", "25:35", "26:55", "내일 새벽 1시 반쯤")]
    [InlineData("12:00", "12:10", "17:00", "곧")]
    [InlineData("12:00", "15:50", "15:55", "오후 3시 반쯤")] // 초기화보다 늦은 시각으로 올리지 않는다
    public void FiveHourText(string now, string end, string reset, string want) => Assert.Equal($"지금 빠르기면 {want} 바닥나요", Text(now, end, reset, "five_hour"));

    [Theory]
    [InlineData("12:00", "20:00", "오늘 밤쯤")]
    [InlineData("12:00", "27:00", "내일 새벽쯤")]
    [InlineData("12:00", "61:00", "화요일 오후쯤")]
    [InlineData("12:00", "171:00", "다음 주 일요일 새벽쯤")]
    public void WeeklyText(string now, string end, string want) => Assert.Equal($"지금 빠르기면 {want} 바닥나요", Text(now, end, "175:00", "seven_day"));

    private static string? Text(string now, string end, string reset, string window)
    {
        DateTimeOffset At(string t) => new(Now.Date.AddHours(int.Parse(t.Split(':')[0])).AddMinutes(int.Parse(t.Split(':')[1])));
        return LimitText.Pace(new LimitForecast(At(end)), new LimitWindow(window, 50, At(reset), null), At(now));
    }

    [Fact]
    public void SafeText() => Assert.Equal("지금 빠르기면 초기화 전에 안 바닥나요", LimitText.Pace(new LimitForecast(null), new LimitWindow("five_hour", 5, Now, null), Now));
}
