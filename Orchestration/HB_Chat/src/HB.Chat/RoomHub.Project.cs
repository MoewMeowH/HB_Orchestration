namespace HB.Chat;

/// <summary>프로젝트 스위치와, 카드 없이 열고 보내는 수 세기 (<see cref="ProjectRoom"/>).</summary>
public sealed partial class RoomHub
{
    /// <summary>켜기 · 세기를 한 줄로 세운다. 이 안에서 방 Gate를 잡으므로, 방 Gate를 잡은 채로 잡지 않는다.</summary>
    private readonly Lock _projectGate = new();

    /// <summary><see cref="_projectStarts"/>만 지킨다 — 실행 토큰을 거둘 때(방 Gate 안일 수 있다)도 잡아, 이 안에서는 다른 잠금을 잡지 않는다.</summary>
    private readonly Lock _projectStartsGate = new();

    /// <summary>
    /// 카드 없이 허용했지만 아직 일을 시작하지 않은 것: 열 방의 값(<see cref="RoomOpenSpec"/>)이나 보낼 방 id. 한 답에서 여러 방을 함께 열면
    /// 판정은 모두 방이 생기기 전에 끝나므로, 이것도 함께 일하는 수에 센다. 도구가 불리지 않고 버려진 것은 표처럼 <see cref="RoomOpenTicketLife"/> 뒤에 지난다.
    /// </summary>
    private readonly List<(string Lead, object What, DateTimeOffset At)> _projectStarts = [];

    /// <summary>그 작업 폴더의 프로젝트 방.</summary>
    public Room? ProjectOf(string workspace) => store.All().FirstOrDefault(r => r is { ProjectOn: true, DeletedAt: null } && ProjectRoom.SameFolder(workspace, r));

    /// <summary>그 작업 폴더의 프로젝트 방 — 없으면 만든다. 두 창에서 함께 눌러도 하나다.</summary>
    public Room OpenProject(string workspace, string model)
    {
        lock (_projectGate)
            return ProjectOf(workspace) ?? store.Create(workspace, PermissionLevel.App, model, workspace + " 프로젝트", effort: ProjectRoom.Effort, shape: r => r with { Project = true });
    }

    /// <summary>프로젝트를 켜고 끈다. 작업 폴더마다 하나라, 이미 있으면 켜지 않는다. 까닭, 되면 null.</summary>
    public string? SetProject(string roomId, bool on)
    {
        string? why = null;
        try
        {
            lock (_projectGate) // 두 방을 동시에 켜지 못하게
            {
                if (on && store.Get(roomId) is { } room && ProjectOf(room.Workspace) is { } other && other.Id != roomId) return $"이 작업 폴더에는 이미 프로젝트 방이 있어요: '{RoomRelay.OneLine(TitleOf(other))}'. 그 방에서 끄고 다시 켜세요.";
                store.Update(roomId, r =>
                {
                    if (!on) return r with { Project = false };
                    if (r is { CanProject: true, DeletedAt: null }) return r with { Project = true, Effort = ProjectRoom.Effort };
                    why = "프로젝트는 앱 단계의 보통 방에서만 켤 수 있어요 (하위 방 · 예약 방 · 빠른 질문 · 워크트리 방 · RND 사이클을 켠 방은 안 돼요).";
                    return r;
                });
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "프로젝트를 바꾸지 못했어요: " + ex.Message;
        }
        if (why is null) Touch(roomId);
        return why;
    }

    /// <summary>카드 없이 여는 것(값)이나 보내는 것(방 id) 하나를 센다. 함께 일하는 방이 찼거나 한도 · 오늘 몫을 다 썼으면 세지 않고 까닭.</summary>
    internal string? TakeProject(string leadId, object what)
    {
        lock (_projectGate)
        {
            var now = RoomOpenClock();
            List<object> starts;
            lock (_projectStartsGate) // 도는 방보다 먼저 본다 — 그사이 시작하면 두 번 셀 뿐 빠지지 않는다
            {
                _projectStarts.RemoveAll(s => now - s.At > RoomOpenTicketLife);
                starts = [.. _projectStarts.Where(s => s.Lead == leadId).Select(s => s.What)];
            }
            var rooms = SubRooms(leadId).Select(r => r.Id).Where(id => IsBusy(id) || HasRestingTasks(id)).Union(starts.OfType<string>()).ToList();
            var working = rooms.Count + starts.OfType<RoomOpenSpec>().Count();
            // 이미 일하는 방에 더 보내는 것은 수를 늘리지 않는다
            if (working >= ProjectRoom.MaxWorking && !(what is string to && rooms.Contains(to))) return $"작업방 {working}개가 이미 일하는 중";
            if ((ClaudeFull(ProjectRoom.LimitPercent, now) ?? DailyCalls.Take(Path.Combine(options.Value.DataFolder, "project.json"), ProjectRoom.MaxPerDay, now)) is { } why) return why;
            lock (_projectStartsGate) _projectStarts.Add((leadId, what, now));
            return null;
        }
    }

    /// <summary>센 것이 시작했거나 실패했다 — 이제 그 방이 일하는지로 센다.</summary>
    internal void ProjectStarted(string leadId, object what)
    {
        lock (_projectStartsGate)
            if (_projectStarts.FindIndex(s => s.Lead == leadId && s.What.Equals(what)) is >= 0 and var at) _projectStarts.RemoveAt(at);
    }

    /// <summary>Claude 5시간 · 7일 한도를 그만큼(%) 썼거나 읽지 못했으면 그 까닭. 카드 없이 도는 일을 시작하기 전에 본다.</summary>
    private string? ClaudeFull(double percent, DateTimeOffset now) =>
        Limits?.Claude() is null ? "Claude 한도를 읽지 못함"
        : Limits.ClaudeFull(percent, now) is { } full ? $"Claude {full.Label} 한도 {Math.Floor(full.Percent!.Value)}%"
        : null;
}
