using System.Text.Json;
using System.Text.Json.Serialization;

namespace HB.Chat;

[JsonConverter(typeof(JsonStringEnumConverter<ScheduleOutcome>))]
public enum ScheduleOutcome
{
    Running,
    /// <summary>끝까지 했고 알릴 것이 없다.</summary>
    Quiet,
    /// <summary>끝까지 했고 지휘자가 알렸다.</summary>
    Alert,
    /// <summary>못 끝냈다.</summary>
    Failed,
    /// <summary>돌지 않았다 (한도 · 하루 상한 · 앞 번이 아직 돎).</summary>
    Skipped,
    /// <summary>도는 중에 사용자가 이어받거나 멈췄다.</summary>
    Taken,
}

/// <summary>예약이 한 번 돈 기록. Text는 알린 글 · 못 끝낸 까닭 · 건너뛴 까닭, Blocked는 사람이 없어 거절된 일의 수, Times는 이어진 건너뜀을 접은 수.</summary>
public sealed record ScheduleRun(string Id, DateTimeOffset At, ScheduleOutcome Outcome)
{
    public DateTimeOffset? EndedAt { get; init; }
    public string? RoomId { get; init; }
    public string? Text { get; init; }
    public int Blocked { get; init; }
    public int Times { get; init; } = 1;
}

/// <summary>사용자가 고르는 칸.</summary>
public sealed record ScheduleSpec(string Name, string Task, string? Notify, ScheduleWhen When, string Workspace, PermissionLevel Level, string Model, string? Effort);

public sealed record Schedule(string Id, ScheduleSpec Spec, bool On, DateTimeOffset NextAt)
{
    /// <summary>최근 것이 맨 앞.</summary>
    public IReadOnlyList<ScheduleRun> Runs { get; init; } = [];

    [JsonIgnore]
    public ScheduleRun? Running => Runs.FirstOrDefault(r => r.Outcome == ScheduleOutcome.Running);
}

/// <summary>
/// 예약 작업 목록과 기록 (데이터 폴더 schedules.json). 읽지 못한 파일은 덮지 않고, 그동안 아무것도 돌리지 않는다 (<see cref="LoadError"/>).
/// 다른 PC에서 쓴 파일(백업을 되살림)이면 모두 멈춘 채 시작한다 — 두 PC에서 함께 돌지 않게.
/// </summary>
public sealed class ScheduleStore
{
    public const int MaxRuns = 20;
    public const int MaxSchedules = 50;
    public const int MaxNameChars = 60;
    public const int MaxTaskChars = 8_000;
    public const int MaxNotifyChars = 500;
    public const int MaxTextChars = 1_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new PermissionLevelConverter() },
    };

    private readonly Lock _lock = new();
    private readonly JsonFile<ScheduleFile> _file;
    private readonly string _pc;
    private ScheduleFile _now;

    public string? LoadError { get; }

    public ScheduleStore(string path, string? pc = null)
    {
        _file = new(path, Json, version: 1);
        _pc = pc ?? Environment.MachineName;
        var read = _file.Read(patient: true);
        LoadError = read.Error;
        var file = read.Value ?? new ScheduleFile { Pc = _pc };
        if (LoadError is null && (file.Items ?? []).Any(s => s?.Spec is null || !ScheduleTimes.Valid(s.Spec.When) || s.Runs?.Any(r => r is null) == true)) LoadError = "알 수 없는 예약이 들어 있어요";
        FromOtherPc = read.Value is not null && file.Pc != _pc;
        _now = LoadError is not null ? new ScheduleFile() : file with
        {
            Paused = file.Paused || FromOtherPc, Pc = _pc,
            Items = [.. (file.Items ?? []).Select(s => s with { Runs = s.Runs ?? [] })],
        };
    }

    /// <summary>다른 PC에서 쓰던 목록이라 멈춘 채 시작했다.</summary>
    public bool FromOtherPc { get; private set; }

    public bool Paused { get { lock (_lock) return _now.Paused; } }

    public IReadOnlyList<Schedule> All() { lock (_lock) return _now.Items!; }

    public Schedule? Get(string id) => All().FirstOrDefault(s => s.Id == id);

    /// <summary>그날 돌린 수 (모든 예약).</summary>
    public int StartedOn(DateTimeOffset now) { lock (_lock) return _now.Day == DayOf(now) ? _now.Started : 0; }

    /// <summary>만들거나(id null) 고친다. 오류 문구, 되면 null.</summary>
    public string? Save(string? id, ScheduleSpec spec, DateTimeOffset now) => Change(file =>
    {
        if (id is null)
        {
            if (file.Items!.Count >= MaxSchedules) return (file, $"예약은 {MaxSchedules}개까지 만들 수 있어요.");
            var made = new Schedule(Guid.NewGuid().ToString("N")[..10], spec, true, ScheduleTimes.Next(spec.When, now));
            return (file with { Items = [.. file.Items, made] }, null);
        }
        return Edit(file, id, s => s with { Spec = spec, NextAt = SameWhen(s.Spec.When, spec.When) ? s.NextAt : ScheduleTimes.Next(spec.When, now) });
    });

    public string? Switch(string id, bool on, DateTimeOffset now) => Change(file => Edit(file, id, s => s with { On = on, NextAt = on ? ScheduleTimes.Next(s.Spec.When, now) : s.NextAt }));

    /// <summary>모두 멈추기 · 다시 켜기. 멈춘 동안 지나간 때는 돌지 않는다.</summary>
    public string? Pause(bool on, DateTimeOffset now)
    {
        var error = Change(file => (file with { Paused = on, Items = on ? file.Items : [.. file.Items!.Select(s => s with { NextAt = ScheduleTimes.Next(s.Spec.When, now) })] }, null));
        if (error is null) FromOtherPc = false;
        return error;
    }

    public string? Delete(string id) => Change(file =>
        file.Items!.FirstOrDefault(s => s.Id == id) is not { } found ? (file, Gone)
        : found.Running is not null ? (file, "지금 도는 중이에요 — 끝난 뒤에 지우세요.")
        : (file with { Items = [.. file.Items!.Where(s => s != found)] }, null));

    /// <summary>"도는 중" 기록과 다음 때를 남긴다 — 남긴 뒤에만 돌린다. 앱이 도중에 꺼져도 같은 때에 두 번 돌지 않게.</summary>
    /// <param name="keepNext">지금 한 번 돌리기 — 꺼 두었거나 때가 아니어도 돌고, 다음 때는 그대로.</param>
    /// <returns>Schedule은 저장한 때의 예약 — 부르는 쪽이 읽은 뒤에 고쳤을 수 있다.</returns>
    public (Schedule? Schedule, ScheduleRun? Run, string? Error) Claim(string id, DateTimeOffset now, bool keepNext = false)
    {
        var run = new ScheduleRun(Guid.NewGuid().ToString("N")[..10], now, ScheduleOutcome.Running);
        Schedule? claimed = null;
        var error = Change(file =>
        {
            if (file.Items!.Any(s => s.Running is not null)) return (file, "다른 예약이 도는 중이에요 — 끝난 뒤에 다시 하세요.");
            claimed = file.Items!.FirstOrDefault(s => s.Id == id);
            if (!keepNext && (file.Paused || claimed is { On: false } || claimed?.NextAt > now)) return (file, "그사이 끄거나 때를 바꿨어요.");
            var day = DayOf(now);
            return Edit(file with { Day = day, Started = (file.Day == day ? file.Started : 0) + 1 }, id,
                s => Add(keepNext ? s : s with { NextAt = ScheduleTimes.Next(s.Spec.When, now) }, run));
        });
        return error is null ? (claimed, run, null) : (null, null, error);
    }

    /// <summary>돌지 않고 다음 때로 넘긴다. 이어진 건너뜀은 한 줄로 접는다 — 볼 만한 기록이 밀려나지 않게.</summary>
    public string? Skip(string id, string why, DateTimeOffset now) => Change(file => Edit(file, id, s =>
    {
        var last = s.Runs.FirstOrDefault() is { Outcome: ScheduleOutcome.Skipped } skipped ? skipped : null;
        var next = s with { NextAt = ScheduleTimes.Next(s.Spec.When, now), Runs = last is null ? s.Runs : [.. s.Runs.Skip(1)] };
        return Add(next, new ScheduleRun(last?.Id ?? Guid.NewGuid().ToString("N")[..10], now, ScheduleOutcome.Skipped) { Text = why, Times = (last?.Times ?? 0) + 1 });
    }));

    /// <summary>도는 기록을 고친다 (방 · 알릴 글 · 끝). 없는 기록이면 오류 문구.</summary>
    public string? Update(string runId, Func<ScheduleRun, ScheduleRun> change) => Change(file =>
        file.Items!.FirstOrDefault(s => s.Runs.Any(r => r.Id == runId)) is { } found
            ? Edit(file, found.Id, s => s with { Runs = [.. s.Runs.Select(r => r.Id == runId ? change(r) : r)] })
            : (file, Gone));

    /// <summary>다음 때가 이상한 예약(시계가 크게 틀렸다가 고쳐짐)을 다시 계산한다.</summary>
    public void FixClock(DateTimeOffset now)
    {
        if (LoadError is not null || All().All(s => ScheduleTimes.Plausible(s.Spec.When, s.NextAt, now))) return;
        Change(file => (file with
        {
            Items = [.. file.Items!.Select(s => ScheduleTimes.Plausible(s.Spec.When, s.NextAt, now) ? s : s with { NextAt = ScheduleTimes.Next(s.Spec.When, now) })],
        }, null));
    }

    public const string Gone = "없는 예약이에요.";

    private static Schedule Add(Schedule s, ScheduleRun run) => s with { Runs = [run, .. s.Runs.Take(MaxRuns - 1)] };

    private static (ScheduleFile File, string? Error) Edit(ScheduleFile file, string id, Func<Schedule, Schedule> change) =>
        file.Items!.Any(s => s.Id == id) ? (file with { Items = [.. file.Items!.Select(s => s.Id == id ? change(s) : s)] }, null) : (file, Gone);

    private static bool SameWhen(ScheduleWhen a, ScheduleWhen b) => ScheduleTimes.Text(a) == ScheduleTimes.Text(b);

    private static string DayOf(DateTimeOffset now) => now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private string? Change(Func<ScheduleFile, (ScheduleFile File, string? Error)> change)
    {
        lock (_lock)
        {
            if (LoadError is not null) return _file.Refusal(LoadError);
            var (next, error) = change(_now);
            if ((error ?? _file.TryWrite(next)) is { } failed) return failed;
            _now = next;
            return null;
        }
    }

    private sealed record ScheduleFile
    {
        public int Version { get; init; } = 1;
        public string? Pc { get; init; }
        public bool Paused { get; init; }
        /// <summary>오늘 돌린 수와 그 날짜.</summary>
        public string? Day { get; init; }
        public int Started { get; init; }
        public IReadOnlyList<Schedule>? Items { get; init; } = [];
    }
}
