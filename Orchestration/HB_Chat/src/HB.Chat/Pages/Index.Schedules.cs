using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>예약이 한 번 돈 기록. Outcome은 <see cref="ScheduleOutcome"/> 이름, RoomId는 볼 수 있는 방 (지워졌거나 만들지 못했으면 null).</summary>
public sealed record ScheduleRunJson(string Id, DateTimeOffset At, DateTimeOffset? EndedAt, string Outcome, string? RoomId, string? Text, int Blocked, int Times);

/// <summary>예약 하나. Kind · Time · Days · Hours는 고치기 칸, WhenText는 보일 글. Problem은 지금 그대로는 돌 수 없는 까닭 (없어진 폴더 · 모델).</summary>
public sealed record ScheduleJson(string Id, string Name, string Task, string? Notify, string Kind, string? Time, IReadOnlyList<int>? Days, int? Hours, string WhenText,
    string Workspace, string Level, string LevelName, string Model, string? Effort, bool On, DateTimeOffset NextAt, string? Problem, IReadOnlyList<ScheduleRunJson> Runs);

/// <summary>예약 작업 화면. LoadError는 파일을 읽지 못해 아무것도 돌지 않는 까닭.</summary>
public sealed record SchedulesJson(IReadOnlyList<ScheduleJson> Items, bool Paused, bool FromOtherPc, string? LoadError, IReadOnlyList<int> HourSteps);

/// <summary>고르는 중인 때의 다음 차례. 덜 골랐으면 Error.</summary>
public sealed record ScheduleNextJson(DateTimeOffset? NextAt, string? Error);

/// <summary>예약 작업 화면의 처리기.</summary>
public sealed partial class IndexModel
{
    public IActionResult OnGetSchedulesJson([FromServices] ScheduleStore schedules) =>
        Json(new SchedulesJson([.. schedules.All().Select(ToJson)], schedules.Paused, schedules.FromOtherPc, schedules.LoadError, ScheduleTimes.HourSteps));

    private ScheduleJson ToJson(Schedule s) => new(s.Id, s.Spec.Name, s.Spec.Task, s.Spec.Notify, s.Spec.When.Kind.ToString(), s.Spec.When.At, s.Spec.When.Days, s.Spec.When.Hours, ScheduleTimes.Text(s.Spec.When),
        s.Spec.Workspace, s.Spec.Level.ToString(), RoomRules.LevelName(s.Spec.Level), s.Spec.Model, s.Spec.Effort, s.On, s.NextAt, ScheduleRunner.Check(s.Spec, options.Value),
        [.. s.Runs.Select(r => new ScheduleRunJson(r.Id, r.At, r.EndedAt, r.Outcome.ToString(), r.RoomId is { } room && store.Get(room) is not null ? room : null, r.Text, r.Blocked, r.Times))]);

    public IActionResult OnGetScheduleNextJson(string? kind, string? time, int[]? days, int? hours)
    {
        var (when, error) = ScheduleTimes.Clean(kind, time, days, hours);
        return Json(new ScheduleNextJson(when is null ? null : ScheduleTimes.Next(when, DateTimeOffset.Now), error));
    }

    /// <summary>만들거나(id 없음) 고친다.</summary>
    public IActionResult OnPostScheduleSave([FromServices] ScheduleStore schedules, string? id, string? name, string? task, string? notify, string? kind, string? time, int[]? days, int? hours,
        string? workspace, PermissionLevel level, string? model, string? effort)
    {
        var (when, error) = ScheduleTimes.Clean(kind, time, days, hours);
        var (cleanEffort, effortError) = RoomEffort.Clean(effort);
        if ((error ?? effortError) is { } bad) return Answer(bad);
        var spec = new ScheduleSpec((name ?? "").Trim(), (task ?? "").Trim(), string.IsNullOrWhiteSpace(notify) ? null : notify.Trim(), when!, workspace ?? "", level, model ?? "", cleanEffort);
        return Answer(ScheduleRunner.Check(spec, options.Value) ?? schedules.Save(string.IsNullOrEmpty(id) ? null : id, spec, DateTimeOffset.Now));
    }

    public IActionResult OnPostScheduleSwitch([FromServices] ScheduleStore schedules, string id, bool on) => Answer(schedules.Switch(id, on, DateTimeOffset.Now));

    /// <summary>모두 멈추기 · 다시 켜기 — 새로 시작하는 것만 막는다. 지금 도는 것은 끝까지 돈다.</summary>
    public IActionResult OnPostSchedulePause([FromServices] ScheduleStore schedules, bool on) => Answer(schedules.Pause(on, DateTimeOffset.Now));

    public IActionResult OnPostScheduleDelete([FromServices] ScheduleRunner runner, string id) => Answer(runner.Delete(id, DateTimeOffset.Now));

    public IActionResult OnPostScheduleRun([FromServices] ScheduleRunner runner, string id) => Answer(runner.RunNow(id, DateTimeOffset.Now));

    private IActionResult Answer(string? error)
    {
        Error = error;
        if (error is not null) return Page();
        hub.TouchAll(); // 다른 탭 · 폰의 예약 화면도 다시 받는다
        return Redirect("/?schedule=1");
    }
}
