using System.Text.Json;

namespace HB.Chat;

/// <summary>지금 빠르기로 쓰면 바닥나는 때. 초기화가 먼저면 null.</summary>
public sealed record LimitForecast(DateTimeOffset? RunsOutAt);

/// <summary>
/// 한도 창마다 사용률이 오른 때를 데이터 폴더 limit-history.json에 남기고, 최근 빠르기로 언제 바닥날지 어림한다.
/// 이번 주기(초기화 시각)의 것만, 1 이상 오를 때만 한 칸 남겨 창마다 많아야 100칸쯤이다.
/// 앱 두 개가 같이 쓰면 가끔 한 칸을 잃을 수 있다 — 어림이 조금 달라질 뿐이라 막지 않는다.
/// </summary>
public sealed class LimitPace(Func<string> dataFolder)
{
    /// <summary>초기화 시각이 이보다 다르면 다른 주기 — 같은 창은 27초까지 흔들렸고, 다른 계정의 창은 17분까지 가까웠다 (Codex 기록 실측).</summary>
    private static readonly TimeSpan SamePeriod = TimeSpan.FromMinutes(5);

    /// <summary>같은 주기에서 이만큼 떨어지면 초기화로 본다. 그보다 작으면 여러 세션의 값이 엇갈려 온 것 (실측 최대 10).</summary>
    private const double ResetDrop = 20;

    /// <summary>같은 사용률이 이어질 때 마지막으로 본 때를 고쳐 쓰는 간격.</summary>
    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();

    /// <summary>From부터 To까지 이 사용률로 보였다.</summary>
    private sealed record Step(DateTimeOffset From, DateTimeOffset To, double Percent);

    /// <summary>창 하나의 이번 주기. Cut이면 주기 중간에 떨어져 첫 칸부터 새로 잰다 (아니면 창이 시작한 때를 0%로 본다).</summary>
    private sealed record Track(DateTimeOffset ResetsAt, bool Cut, List<Step> Steps);

    private sealed record FileData(Dictionary<string, Track> Windows);

    /// <summary>창 길이 · 빠르기를 볼 동안 · 적어도 지나야 할 시간 · 받은 값을 믿는 시간. 길이를 모르는 창은 null.</summary>
    private static (TimeSpan Length, TimeSpan Look, TimeSpan Least, TimeSpan Fresh)? Rule(LimitWindow w) =>
        w.IsWeekly ? (TimeSpan.FromDays(7), TimeSpan.FromHours(24), TimeSpan.FromHours(12), TimeSpan.FromHours(6))
        : w.Name == "five_hour" || w.Name.EndsWith("-5h", StringComparison.Ordinal) ? (TimeSpan.FromHours(5), TimeSpan.FromHours(1), TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(30))
        : null;

    /// <summary>받은 한도를 남긴다. 이미 본 값 · 어림하지 않는 창은 건너뛴다. 쓰지 못하면 조용히 넘어간다 — 다음 값에서 다시.</summary>
    public void Note(IEnumerable<LimitSnapshot?> snapshots)
    {
        lock (_gate)
        {
            if (Load() is not { } windows) return; // 잠깐 못 읽은 기록을 덮지 않게
            var changed = false;
            foreach (var snap in snapshots)
                foreach (var w in snap?.Windows ?? [])
                {
                    if (Rule(w) is null || w.Percent is not { } percent || w.ResetsAt is not { } reset || reset <= snap!.At) continue;
                    var key = Key(snap.Source, w);
                    var was = windows.GetValueOrDefault(key);
                    if (Next(was, reset, percent, snap.At) is not { } next) continue;
                    windows[key] = next;
                    changed = true;
                }
            if (!changed) return;
            try { AtomicFile.WriteAllText(FilePath(), JsonSerializer.Serialize(new FileData(windows), Json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>값 하나를 더한 주기. 바뀐 것이 없으면 null.</summary>
    private static Track? Next(Track? was, DateTimeOffset reset, double percent, DateTimeOffset at)
    {
        if (was is not null && at <= was.Steps[^1].To) return null; // 주기보다 먼저 — 늦게 온 앞 주기 값이 새 주기를 지우지 않게
        if (was is null || (was.ResetsAt - reset).Duration() > SamePeriod) return new(reset, false, [new(at, at, percent)]);
        var last = was.Steps[^1];
        if (percent <= last.Percent - ResetDrop) return new(reset, true, [new(at, at, percent)]);
        if (percent >= last.Percent + 1) return was with { Steps = [.. was.Steps, new(at, at, percent)] };
        return at - last.To < TouchEvery ? null : was with { Steps = [.. was.Steps[..^1], last with { To = at }] };
    }

    /// <summary>at에 받은 창이 지금 빠르기로 언제 바닥나는지. 자료가 모자라거나 말할 만큼 확실하지 않으면 null.</summary>
    public LimitForecast? Forecast(string source, LimitWindow w, DateTimeOffset at, DateTimeOffset now)
    {
        if (Rule(w) is not { } rule || w.Percent is not { } shown || w.ResetsAt is not { } reset || reset <= now || now - at > rule.Fresh) return null;
        Track? track;
        lock (_gate) track = Load()?.GetValueOrDefault(Key(source, w));
        if (track is null || (track.ResetsAt - reset).Duration() > SamePeriod) return null;
        var percent = Math.Max(shown, track.Steps[^1].Percent);
        if (LimitText.Rounded(percent) >= 100) return null;

        var first = track.Steps[0];
        var start = track.Cut ? (At: first.From, Percent: first.Percent) : (At: reset - rule.Length, Percent: 0);
        var from = at - rule.Look;
        var before = from <= start.At ? start : (At: from, Percent: PercentAt(track.Steps, start, from));
        var (took, rose) = (at - before.At, percent - before.Percent);
        if (took < rule.Least) return null;
        // 거의 안 올랐으면 바닥난다고 하지 않는다 — 1을 더 올랐다고 쳐도 초기화가 먼저일 때만 안 바닥난다고 한다
        var sure = rose >= 2;
        var end = at + took * ((100 - percent) / (sure ? rose : Math.Max(rose, 0) + 1));
        return end >= reset ? new(null) : sure ? new(end < now ? now : end) : null;
    }

    /// <summary>그때의 사용률. 보지 못한 동안(앱이 꺼짐 등)은 앞뒤 값 사이를 고르게 오른 것으로 본다.</summary>
    private static double PercentAt(List<Step> steps, (DateTimeOffset At, double Percent) start, DateTimeOffset at)
    {
        var (since, percent) = start;
        foreach (var step in steps)
        {
            if (at < step.From) return percent + (step.Percent - percent) * ((at - since) / (step.From - since));
            if (at <= step.To) return step.Percent;
            (since, percent) = (step.To, step.Percent);
        }
        return percent;
    }

    private static string Key(string source, LimitWindow w) => source + "/" + w.Name;
    private string FilePath() => Path.Combine(dataFolder(), "limit-history.json");

    /// <summary>남긴 기록. 없거나 모양이 다른 것은 뺀다 (다음에 쓸 때 덮인다). 파일이 막혀 못 읽으면 null.</summary>
    private Dictionary<string, Track>? Load()
    {
        try
        {
            if (AtomicFile.ReadAllText(FilePath()) is { } text && JsonSerializer.Deserialize<FileData>(text, Json)?.Windows is { } windows)
                return windows.Where(w => w.Value?.Steps is { Count: > 0 } steps && !steps.Contains(null!)).ToDictionary();
        }
        catch (JsonException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return [];
    }
}
