using System.Globalization;
using Microsoft.Extensions.Options;

namespace HB.Chat;

/// <summary>사용자에게 울릴 예약 알림. Id는 그 기록의 것, RoomId가 없으면 방을 만들기 전에 끝난 것.</summary>
public sealed record ScheduleAlert(string Id, string Name, string Text, DateTimeOffset At, string? RoomId, bool Failed)
{
    public string Title => $"{(Failed ? "예약 못 끝냄" : "예약 알림")} · {Name}";
}

/// <summary>
/// 예약 작업을 돌린다: 때가 되면 새 방을 열어 시킬 일을 보내고, 끝나면 기록하고, 지휘자가 알렸거나 못 끝냈으면 사용자에게 알린다.
/// 한 번에 하나만 돌고, "도는 중" 기록을 저장한 뒤에만 보낸다 — 앱이 도중에 꺼져도 같은 일을 두 번 하지 않는다.
/// </summary>
public sealed class ScheduleRunner(ScheduleStore schedules, RoomStore rooms, RoomHub hub, IOptions<ChatOptions> options, ILogger<ScheduleRunner> log)
{
    /// <summary>하루에 이만큼 돌렸으면 저절로 돌지 않는다 (모든 예약 — 지금 한 번 돌리기도 센다).</summary>
    public const int MaxPerDay = 24;

    /// <summary>5시간 · 7일 한도를 이만큼 썼으면 저절로 돌지 않는다.</summary>
    public const double LimitPercent = 90;

    /// <summary>한 번에 도는 시간. PC가 자는 동안은 세지 않는다.</summary>
    internal TimeSpan MaxRun { get; init; } = TimeSpan.FromHours(1);
    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    private const int MaxAlerts = 20;

    private readonly Lock _gate = new();
    /// <summary>이 앱이 지켜보는 "도는 중" 기록 — 여기 없는 것은 앞에 켠 앱이 남긴 것이다.</summary>
    private readonly HashSet<string> _watched = [];
    private readonly List<ScheduleAlert> _alerts = [];
    private readonly CancellationTokenSource _closing = new();

    /// <summary>앱을 켠 뒤의 알림 (오래된 것부터).</summary>
    public IReadOnlyList<ScheduleAlert> Alerts { get { lock (_gate) return [.. _alerts]; } }

    /// <summary>사용자가 고른 칸의 문제. 없으면 null — 저장할 때와 돌기 직전에 본다.</summary>
    public static string? Check(ScheduleSpec s, ChatOptions o) =>
        string.IsNullOrWhiteSpace(s.Name) ? "이름을 적어 주세요."
        : s.Name.Length > ScheduleStore.MaxNameChars ? $"이름은 {ScheduleStore.MaxNameChars}자까지예요."
        : s.Name.Any(char.IsControl) ? "이름에 줄바꿈 · 제어 문자를 넣을 수 없어요."
        : string.IsNullOrWhiteSpace(s.Task) ? "시킬 일을 적어 주세요."
        : s.Task.Length > ScheduleStore.MaxTaskChars ? $"시킬 일은 {ScheduleStore.MaxTaskChars:N0}자까지예요."
        : s.Notify is { Length: > ScheduleStore.MaxNotifyChars } ? $"언제 알릴지는 {ScheduleStore.MaxNotifyChars}자까지예요."
        : (RoomRelay.AppLine(s.Task) ?? RoomRelay.AppLine(s.Notify ?? "")) is { } line ? $"앱이 붙이는 줄({line})을 넣을 수 없어요 — 글로 풀어 적으세요."
        : o.WorkspacePath(s.Workspace) is null ? "허용 목록에 없는 작업 폴더예요."
        : s.Level is not (PermissionLevel.Read or PermissionLevel.App) ? "예약 작업의 권한은 읽기 · 앱 가운데 하나예요."
        : !o.ModelList.Contains(s.Model, StringComparer.Ordinal) ? "허용 목록에 없는 모델이에요."
        : RoomEffort.Clean(s.Effort).Error;

    /// <summary>예약 방의 첫 말.</summary>
    internal static string Prompt(ScheduleSpec s) =>
        $"{RoomRelay.ScheduleHead} {RoomRelay.OneLine(s.Name)}\n"
        + "이 말은 사용자가 정해 둔 때에 앱이 보냈다. 지금 사용자는 자리에 없어 질문과 승인은 바로 거절된다. "
        + "거절된 일은 다른 도구나 명령으로 돌아가서 하지 않는다. 할 수 있는 데까지만 하고 끝낸다.\n"
        + $"알릴 기준: {(string.IsNullOrWhiteSpace(s.Notify) ? "사용자가 알아야 하거나 해야 할 것이 있을 때만." : s.Notify.Trim())}\n"
        + $"알릴 것이 있으면 {ScheduleTools.NotifyTool} 도구를 한 번 부르고, 없으면 부르지 않고 끝낸다. 시킨 일을 하지 못했으면(도구가 없거나 거절됨 등) 기준과 상관없이 그것을 알린다.\n\n"
        + s.Task.Trim();

    /// <summary>앱을 켤 때: 도는 도중 앱이 꺼진 것을 못 끝냄으로 적고 알린다 (다시 돌리지 않는다).</summary>
    public void Recover(DateTimeOffset now)
    {
        CloseOrphans(now);
        Sweep(now);
    }

    /// <summary>때가 된 예약을 돌린다. 다른 예약이 도는 동안에는 차례를 기다리고, 같은 예약이 아직 돌면 건너뛴다.</summary>
    public void Tick(DateTimeOffset now)
    {
        CloseOrphans(now);
        if (schedules.LoadError is not null || schedules.Paused) return;
        schedules.FixClock(now);
        foreach (var due in schedules.All().Where(s => s.On && s.NextAt <= now).OrderBy(s => s.NextAt).ToList())
        {
            if (due.Running is not null) Skip(due, "앞에 돌린 것이 아직 끝나지 않음", now);
            else if (schedules.All().Any(s => s.Running is not null)) continue;
            else if (WhyNot(now) is { } why) Skip(due, why, now);
            else if (hub.StartsHeld) return;
            else if (Start(due, now, byHand: false) is { } error) log.LogWarning("예약 작업 '{Name}'을 돌리지 못했습니다: {Error}", due.Spec.Name, error);
        }
    }

    /// <summary>지금 한 번 돌리기 — 꺼 두었거나 모두 멈췄어도 돌고, 한도 · 하루 수로 막지 않는다. 까닭, 되면 null.</summary>
    public string? RunNow(string id, DateTimeOffset now) =>
        schedules.Get(id) is not { } found ? ScheduleStore.Gone
        : hub.StartsHeld ? RoomHub.StartsHeldError
        : Start(found, now, byHand: true);

    public string? Delete(string id, DateTimeOffset now)
    {
        if (schedules.Delete(id) is { } error) return error;
        Sweep(now);
        return null;
    }

    /// <summary>지휘자가 남긴 알림 — 작업이 끝날 때 한 번 울린다. 까닭, 되면 null.</summary>
    public string? Notify(string roomId, string text)
    {
        if (rooms.Get(roomId) is not { Schedule: { } mark }) return "예약 작업 방에서만 쓸 수 있습니다.";
        if (mark.Taken) return "사용자가 이 방에서 말하고 있습니다 — 알리지 말고 답에 쓰세요.";
        text = RoomRelay.BreakTags(RoomRelay.Printable(text)).Trim();
        if (text.Length == 0) return "알릴 글이 비었습니다.";
        string? bad = "이 예약 작업은 이미 끝났습니다.";
        var error = schedules.Update(mark.RunId, r =>
        {
            if (r.Outcome != ScheduleOutcome.Running) return r;
            var whole = r.Text is null ? text : r.Text + "\n" + text;
            bad = whole.Length > ScheduleStore.MaxTextChars ? $"알릴 글이 너무 깁니다 (모두 {whole.Length:N0}자, 상한 {ScheduleStore.MaxTextChars:N0}자) — 줄여서 다시 부르세요." : null;
            return bad is null ? r with { Text = whole } : r;
        });
        return bad ?? error;
    }

    /// <summary>앱을 끄는 중 — 지켜보기를 그만둔다. 도는 기록은 그대로 두어 다음에 켤 때 못 끝냄으로 적는다.</summary>
    public void Close() => _closing.Cancel();

    private void Skip(Schedule s, string why, DateTimeOffset now)
    {
        if (schedules.Skip(s.Id, why, now) is { } error) log.LogWarning("예약 작업 '{Name}'을 건너뛴 것을 저장하지 못했습니다: {Error}", s.Spec.Name, error);
        else
        {
            Sweep(now);
            hub.TouchAll();
        }
    }

    private string? WhyNot(DateTimeOffset now) =>
        hub.Limits?.Claude()?.Windows.FirstOrDefault(w => w.Name is "five_hour" or "seven_day" && w.Percent >= LimitPercent && w.ResetsAt > now) is { } full
            ? $"{full.Label} 한도 {Math.Floor(full.Percent!.Value)}%"
        : schedules.StartedOn(now) >= MaxPerDay ? $"오늘 {MaxPerDay}번을 다 돌림"
        : null;

    private string? Start(Schedule s, DateTimeOffset now, bool byHand)
    {
        ScheduleRun run;
        lock (_gate)
        {
            var (latest, claimed, error) = schedules.Claim(s.Id, now, keepNext: byHand);
            if (claimed is null) return error;
            (s, run) = (latest!, claimed);
            _watched.Add(run.Id);
        }
        _ = Task.Run(() => RunAsync(s, run));
        return null;
    }

    private async Task RunAsync(Schedule s, ScheduleRun run)
    {
        string? roomId = null;
        try
        {
            ScheduleOutcome outcome;
            string? why;
            try { (outcome, why) = await WorkAsync(s, run, id => roomId = id); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (roomId is not null) hub.Stop(roomId);
                (outcome, why) = (ScheduleOutcome.Failed, ex.Message);
            }
            var logged = false;
            while (End(run.Id, s.Spec.Name, roomId, outcome, why, DateTimeOffset.Now) is { } error)
            {
                if (!logged) log.LogWarning("예약 작업 '{Name}'의 끝을 저장하지 못했습니다 — 다시 해 봅니다: {Error}", s.Spec.Name, error);
                logged = true;
                await Task.Delay(Poll, _closing.Token);
            }
            Sweep(DateTimeOffset.Now);
        }
        catch (OperationCanceledException) { }
        finally { lock (_gate) _watched.Remove(run.Id); }
    }

    private async Task<(ScheduleOutcome Outcome, string? Why)> WorkAsync(Schedule s, ScheduleRun run, Action<string> opened)
    {
        if (Check(s.Spec, options.Value) is { } bad) return (ScheduleOutcome.Failed, bad);
        var room = rooms.Create(s.Spec.Workspace, s.Spec.Level, s.Spec.Model, $"{s.Spec.Name} · {run.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)}", effort: s.Spec.Effort,
            shape: r => r with { AskRunMode = true, Schedule = new ScheduleMark(s.Id, run.Id) });
        opened(room.Id);
        schedules.Update(run.Id, r => r with { RoomId = room.Id }); // 못 적어도 돈다 — 끝을 적을 때 다시 적는다
        if (hub.StartScheduled(room.Id, Prompt(s.Spec)) is { } error) return (ScheduleOutcome.Failed, error);
        hub.TouchAll();

        var idle = 0;
        for (var ran = TimeSpan.Zero; ; ran += Poll)
        {
            await Task.Delay(Poll, _closing.Token);
            if (rooms.Get(room.Id) is not { DeletedAt: null } now) return (ScheduleOutcome.Taken, "도는 중에 방을 지움");
            if (!now.Unattended) return (ScheduleOutcome.Taken, "도는 중에 이어받음");
            // 백그라운드 작업이 끝나면 지휘자가 스스로 다시 답한다 — 그 답까지 끝나야 끝이다
            if (hub.IsBusy(room.Id) || hub.HasProcess(room.Id))
            {
                idle = 0;
                if (ran < MaxRun) continue;
                hub.Stop(room.Id);
                return (ScheduleOutcome.Failed, $"{(MaxRun.TotalHours >= 1 ? $"{MaxRun.TotalHours:0}시간" : $"{MaxRun.TotalSeconds:0}초")}이 넘어 멈춤");
            }
            if (++idle < 2) continue; // 쉬는 실행이 닫히며 남긴 답이 있으면 곧 다시 돈다
            var exit = hub.LastExit(room.Id);
            return hub.StateOf(room.Id).LastEnd?.Outcome switch
            {
                // 답은 끝났지만 백그라운드 작업을 기다리다 끊겼다 — 그 뒤의 답을 받지 못했으니 조용히 끝난 것이 아니다
                TurnOutcome.Ok when exit is { ClosedBy: "stop" } or { ClosedBy: "wrapup", Left.Count: > 0 } => (ScheduleOutcome.Taken, "도는 중에 멈춤"),
                TurnOutcome.Ok when exit is { ClosedBy: "settings" } or { Left.Count: > 0 } => (ScheduleOutcome.Failed, "백그라운드 작업을 기다리다 실행이 끊겨 결과를 받지 못함"),
                TurnOutcome.Failed => (ScheduleOutcome.Failed, now.LastError ?? "실행이 실패함"),
                TurnOutcome.Ok when now.McpStatus.All(m => m.Name != TerminalMcp.Server || m.Status != "connected") =>
                    (ScheduleOutcome.Failed, "알리기 도구가 붙지 않아 알릴 것이 있었는지 알 수 없음"),
                TurnOutcome.Ok => (ScheduleOutcome.Quiet, null),
                _ => (ScheduleOutcome.Taken, "도는 중에 멈춤"),
            };
        }
    }

    /// <summary>끝을 저장하고, 볼 것이 있으면 방을 목록에 꺼내고 알린다. Quiet인데 지휘자가 남긴 글이나 부탁한 일이 있으면 Alert다. 저장하지 못한 까닭, 되면 null.</summary>
    private string? End(string runId, string name, string? roomId, ScheduleOutcome outcome, string? why, DateTimeOffset now)
    {
        if (schedules.All().SelectMany(s => s.Runs).FirstOrDefault(r => r.Id == runId) is not { } running) return null;
        // 사용자에게 부탁한 것이 남았으면 볼 것이 있는 것이다 — 숨은 방과 함께 묻히거나 지워지지 않게
        var asked = outcome == ScheduleOutcome.Quiet && roomId is not null ? hub.Todos?.Of(roomId).Count(t => t.State == TodoState.Left) ?? 0 : 0;
        var said = running.Text ?? (asked > 0 ? $"부탁한 일 {asked}개를 남겼어요." : null);
        // 방을 먼저 꺼낸다 — 끝부터 적으면 꺼내지 못한 방이 숨은 채로 남는다
        if (roomId is not null && (outcome == ScheduleOutcome.Failed || outcome == ScheduleOutcome.Quiet && said is not null))
            try { rooms.Update(roomId, r => r with { Schedule = r.Schedule is { } mark ? mark with { Shown = true } : null }); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return "방을 목록에 꺼내지 못함: " + ex.Message; }
        ScheduleRun? ended = null;
        var error = schedules.Update(runId, r =>
        {
            var left = r.Text ?? said;
            var kind = outcome == ScheduleOutcome.Quiet && left is not null ? ScheduleOutcome.Alert : outcome;
            var text = kind == ScheduleOutcome.Failed && r.Text is not null ? $"{why}\n끝나기 전에 남긴 알림: {r.Text}" : why ?? left;
            return ended = r with
            {
                Outcome = kind, EndedAt = now, RoomId = roomId, Blocked = roomId is null ? 0 : hub.RefusedIn(roomId),
                Text = text is { Length: > ScheduleStore.MaxTextChars } ? text[..ScheduleStore.MaxTextChars] + "…" : text,
            };
        });
        if (error == ScheduleStore.Gone) return null;
        if (error is not null) return error;
        if (ended!.Outcome is ScheduleOutcome.Alert or ScheduleOutcome.Failed)
            lock (_gate)
            {
                _alerts.Add(new ScheduleAlert(runId, name, ended.Text ?? "", now, roomId, ended.Outcome == ScheduleOutcome.Failed));
                if (_alerts.Count > MaxAlerts) _alerts.RemoveAt(0);
            }
        hub.TouchAll();
        return null;
    }

    /// <summary>앞에 켠 앱이 "도는 중"으로 남긴 기록을 끝낸다.</summary>
    private void CloseOrphans(DateTimeOffset now)
    {
        List<(Schedule Schedule, ScheduleRun Run)> left;
        lock (_gate) left = [.. schedules.All().Where(s => s.Running is { } run && !_watched.Contains(run.Id)).Select(s => (s, s.Running!))];
        foreach (var (schedule, run) in left)
        {
            var room = rooms.All().FirstOrDefault(r => r.Schedule?.RunId == run.Id);
            var error = room is { Unattended: false } ? End(run.Id, schedule.Spec.Name, room.Id, ScheduleOutcome.Taken, "도는 중에 이어받음", now)
                : End(run.Id, schedule.Spec.Name, room?.Id, ScheduleOutcome.Failed, "도는 중에 앱이 꺼짐", now);
            if (error is not null) log.LogWarning("끊긴 예약 작업 '{Name}'을 적지 못했습니다: {Error}", schedule.Spec.Name, error);
        }
    }

    /// <summary>기록에서 밀려났거나 예약이 지워진 조용한 방을 휴지통에 넣는다 — 목록에 나온 적 있는 방은 사용자의 것이라 두고 간다.</summary>
    private void Sweep(DateTimeOffset now)
    {
        if (schedules.LoadError is not null) return;
        var hidden = rooms.All().Where(r => r is { OffList: true, DeletedAt: null }).ToList(); // 기록보다 먼저 읽는다 — 그사이 막 연 방을 밀려난 것으로 보지 않게
        var kept = schedules.All().SelectMany(s => s.Runs).Select(r => r.Id).ToHashSet();
        foreach (var room in hidden.Where(r => !kept.Contains(r.Schedule!.RunId)))
            try { rooms.Update(room.Id, r => r.OffList ? r with { DeletedAt = now } : r); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                log.LogWarning("지난 예약 작업 방 {Room}을 휴지통에 넣지 못했습니다: {Error}", room.Id, ex.Message);
            }
    }
}

/// <summary>30초마다 때가 된 예약 작업을 돌린다.</summary>
public sealed class ScheduleWorker(ScheduleRunner runner, ILogger<ScheduleWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var closing = stop.Register(runner.Close);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { runner.Tick(DateTimeOffset.Now); }
                catch (Exception ex) { log.LogWarning("예약 작업을 돌리지 못했습니다: {Error}", ex.Message); }
        }
        catch (OperationCanceledException) { }
    }
}
