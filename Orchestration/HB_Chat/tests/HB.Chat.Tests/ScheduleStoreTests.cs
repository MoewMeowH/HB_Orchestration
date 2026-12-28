namespace HB.Chat.Tests;

/// <summary>예약 목록 · 기록 저장.</summary>
public sealed class ScheduleStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-schedules-").FullName;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 1, 0, 0, DateTimeOffset.Now.Offset);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FilePath => Path.Combine(_dir, "schedules.json");
    private ScheduleStore Open(string pc = "here") => new(FilePath, pc);

    private static ScheduleSpec Spec(string name = "밤 시험", ScheduleWhen? when = null) =>
        new(name, "시험을 돌려 줘", "실패만", when ?? new(ScheduleKind.Daily, "02:00"), "ws", PermissionLevel.App, "sonnet", null);

    [Fact]
    public void Save_IsReadBack()
    {
        var store = Open();
        Assert.Null(store.Save(null, Spec(when: new(ScheduleKind.Weekly, "09:30", [1, 3])), Now));
        var made = Assert.Single(store.All());
        Assert.True(made.On);
        var (_, run, error) = store.Claim(made.Id, Now, keepNext: true);
        Assert.Null(error);
        Assert.Null(store.Update(run!.Id, r => r with { Outcome = ScheduleOutcome.Alert, Text = "시험 2개 실패", RoomId = "0123456789ab", EndedAt = Now, Blocked = 2 }));

        var again = Assert.Single(Open().All());
        Assert.Equal(("밤 시험", PermissionLevel.App, "월 · 수 09:30"), (again.Spec.Name, again.Spec.Level, ScheduleTimes.Text(again.Spec.When)));
        Assert.Equal((ScheduleOutcome.Alert, "시험 2개 실패", 2), (again.Runs[0].Outcome, again.Runs[0].Text, again.Runs[0].Blocked));
        Assert.Contains("시험 2개 실패", File.ReadAllText(FilePath)); // 사람이 읽을 수 있게
        Assert.Equal(1, Open().StartedOn(Now));
        Assert.Equal(0, Open().StartedOn(Now.AddDays(1)));
    }

    /// <summary>때가 된 목록을 만든 뒤 끄거나 · 모두 멈추거나 · 고쳤으면 그것을 따른다. 지금 돌리기는 꺼 둔 것도 돈다.</summary>
    [Fact]
    public void Claim_LooksAgain()
    {
        var store = Open();
        Assert.Null(store.Save(null, Spec(), Now));
        var (id, due) = (store.All()[0].Id, store.All()[0].NextAt);
        Assert.NotNull(store.Claim(id, due.AddSeconds(-1)).Error);
        Assert.Null(store.Switch(id, false, Now));
        Assert.NotNull(store.Claim(id, due).Error);
        Assert.Null(store.Switch(id, true, Now));
        Assert.Null(store.Pause(true, Now));
        Assert.NotNull(store.Claim(id, due).Error);
        Assert.Null(store.Pause(false, Now));
        Assert.Empty(store.Get(id)!.Runs);

        Assert.Null(store.Save(id, Spec() with { Task = "고친 일" }, Now));
        Assert.Equal("고친 일", store.Claim(id, due).Schedule!.Spec.Task);
    }

    [Theory]
    [InlineData("{ 깨짐")]
    [InlineData("""{"version":2,"items":[]}""")]
    [InlineData("""{"version":1,"items":[{"id":"a","spec":{"name":"x","when":{"kind":"Hours","hours":0}}}]}""")]
    [InlineData("""{"version":1,"items":[null]}""")]
    [InlineData("""{"version":1,"items":[{"id":"a","spec":{"name":"x","when":{"kind":"Hours","hours":6}},"runs":[null]}]}""")]
    public void UnreadableFile_IsNotOverwritten(string text)
    {
        File.WriteAllText(FilePath, text);
        var store = Open();
        Assert.NotNull(store.LoadError);
        Assert.Empty(store.All());
        Assert.NotNull(store.Save(null, Spec(), Now));
        Assert.NotNull(store.Pause(false, Now));
        store.FixClock(Now);
        Assert.Equal(text, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Claim_NotSaved_DoesNotRun()
    {
        var store = Open();
        store.Save(null, Spec(), Now);
        var id = store.All()[0].Id;
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var (_, run, error) = store.Claim(id, Now, keepNext: true);
            Assert.Null(run);
            Assert.Contains("저장하지 못했어요", error);
        }
        Assert.Empty(store.All()[0].Runs);
        Assert.Equal(0, store.StartedOn(Now));
    }

    [Fact]
    public void Claim_MovesNext_AndOnlyOneRuns()
    {
        var store = Open();
        store.Save(null, Spec("하나"), Now);
        store.Save(null, Spec("둘"), Now);
        var (a, b) = (store.All()[0], store.All()[1]);
        var due = a.NextAt.AddDays(3).AddMinutes(1); // 앱이 사흘 꺼져 있었다
        Assert.NotNull(store.Claim(a.Id, due).Run);
        Assert.Equal(a.NextAt.AddDays(4), store.Get(a.Id)!.NextAt); // 놓친 세 번이 한 번으로
        Assert.Contains("도는 중", store.Claim(b.Id, due).Error);
        Assert.Contains("도는 중", store.Delete(a.Id));
        Assert.Null(store.Delete(b.Id));
    }

    [Fact]
    public void ClaimNow_KeepsNext()
    {
        var store = Open();
        store.Save(null, Spec(), Now);
        var before = store.All()[0];
        Assert.NotNull(store.Claim(before.Id, Now, keepNext: true).Run);
        Assert.Equal(before.NextAt, store.All()[0].NextAt);
    }

    [Fact]
    public void OtherPc_StartsPaused_UntilTurnedOn()
    {
        Open("old").Save(null, Spec(), Now);
        var store = Open("new");
        Assert.True(store.Paused && store.FromOtherPc);
        Assert.True(Open("new").Paused); // 아직 아무것도 고르지 않았다
        Assert.Null(store.Pause(false, Now.AddDays(5)));
        Assert.False(store.Paused || store.FromOtherPc);
        Assert.True(store.All()[0].NextAt > Now.AddDays(5)); // 멈춘 동안의 때는 돌지 않는다
        Assert.False(Open("new").Paused);
        Assert.True(Open("old").Paused);
    }

    [Fact]
    public void Runs_KeepTwenty_AndSkipsFold()
    {
        var store = Open();
        store.Save(null, Spec(), Now);
        var id = store.All()[0].Id;
        for (var i = 0; i < 25; i++)
        {
            var (_, run, _) = store.Claim(id, Now.AddDays(i), keepNext: true);
            store.Update(run!.Id, r => r with { Outcome = ScheduleOutcome.Quiet, Text = i.ToString() });
        }
        Assert.Equal(ScheduleStore.MaxRuns, store.Get(id)!.Runs.Count);
        Assert.Equal("24", store.Get(id)!.Runs[0].Text);
        for (var i = 0; i < 30; i++) store.Skip(id, $"7일 한도 {i}%", Now.AddDays(30 + i));
        var last = store.Get(id)!.Runs;
        Assert.Equal((ScheduleOutcome.Skipped, "7일 한도 29%", 30), (last[0].Outcome, last[0].Text, last[0].Times));
        Assert.Equal("24", last[1].Text);
    }

    [Fact]
    public void Edit_RecomputesNext_OnlyWhenTimeChanged()
    {
        var store = Open();
        store.Save(null, Spec(), Now);
        var made = store.All()[0];
        var later = Now.AddDays(3);
        Assert.Null(store.Save(made.Id, Spec("새 이름"), later));
        Assert.Equal(("새 이름", made.NextAt), (store.All()[0].Spec.Name, store.All()[0].NextAt));
        Assert.Null(store.Save(made.Id, Spec(when: new(ScheduleKind.Daily, "03:00")), later));
        Assert.True(store.All()[0].NextAt > later);
        Assert.Equal(ScheduleStore.Gone, store.Save("nope", Spec(), later));
    }

    [Fact]
    public void Switch_On_DoesNotRunWhatPassedWhileOff()
    {
        var store = Open();
        store.Save(null, Spec(), Now);
        var id = store.All()[0].Id;
        store.Switch(id, false, Now);
        store.Switch(id, true, Now.AddDays(9));
        Assert.True(store.Get(id)!.NextAt > Now.AddDays(9));
    }

    [Fact]
    public void WrongClock_IsFixed()
    {
        var store = Open();
        store.Save(null, Spec(), Now.AddYears(4));
        store.FixClock(Now);
        Assert.True(store.All()[0].NextAt < Now.AddDays(1));
    }
}
