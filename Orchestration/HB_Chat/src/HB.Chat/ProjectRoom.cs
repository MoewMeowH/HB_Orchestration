namespace HB.Chat;

/// <summary>
/// 프로젝트 (<see cref="Room.ProjectOn"/>): 작업 폴더마다 하나인 총괄 방. 하위 방(작업방)을 열고 글을 보내는 것 가운데 총괄이 가진 것을 넘지 않는 것만 카드 없이 허용한다.
/// 나머지는 카드로 묻는다. 실수로 끝없이 여는 것을 막는 장치이지 보안 경계는 아니다 — 앱 단계 방은 원래 명령을 자유롭게 돌린다.
/// </summary>
public static class ProjectRoom
{
    /// <summary>한 프로젝트에서 함께 일하는 작업방 수.</summary>
    public const int MaxWorking = 3;

    /// <summary>모든 프로젝트를 합쳐 하루에 카드 없이 열고 보내는 수.</summary>
    public const int MaxPerDay = 40;

    /// <summary>Claude 5시간 · 7일 한도를 이만큼 썼으면 카드로 묻는다 (%).</summary>
    public const double LimitPercent = 90;

    /// <summary>총괄 방의 추론 강도이자, 강도를 적지 않은 작업방의 것.</summary>
    public const string Effort = "medium";

    private static readonly string[] Free = ["low", Effort, "high"];

    /// <summary>승인 기록에 남는 말.</summary>
    public const string Label = "허용 (프로젝트 자동)";

    /// <summary>카드 첫 줄에 붙는 까닭 — 답하지 않고 지난 카드도 승인 기록에 까닭이 남게.</summary>
    public static string CardNote(string why) => $" · 프로젝트 카드: {why}";

    /// <summary>이 방 열기를 카드로 물어야 하는 까닭 (수 · 한도는 따로). 없으면 null.</summary>
    public static string? WhyCard(RoomOpenSpec s, Room lead, ChatOptions o) =>
        !s.Sub ? "작업방(하위 방)이 아님"
        : s.Workspace != lead.Workspace ? "다른 작업 폴더"
        : s.Model != lead.Model ? "이 방과 다른 모델"
        : !s.Worktree && s.Level != PermissionLevel.Read ? "새 워크트리가 아님"
        : Heavy(s.Effort) ?? RoomOpen.Check(s, o) ?? RoomOpen.WhyNot(s, lead) ?? RoomRelay.CleanSend(s.Prompt).Error;

    /// <summary>이 하위 방에 글 보내기를 카드로 물어야 하는 까닭 (수 · 한도는 따로). 보낼 수 없는 방은 <see cref="RoomRelay.WhyNotSend"/>가 먼저 거절한다.</summary>
    public static string? WhyCard(Room to, Room lead) =>
        RoomRelay.OnlyIn(to, lead) is { } more ? $"그 방에만 켜진 것이 있음 ({more})" : Heavy(to.Effort);

    private static string? Heavy(string? effort) => Free.Contains(effort) ? null : $"추론 강도가 {RoomEffort.Name(effort)}";

    /// <summary>제목이 없는 작업방의 제목 — 카드 없이 간 첫 말은 앱이 전한 글이라 목록 제목이 되지 않는다.</summary>
    public static string TitleFrom(string prompt) => RoomRelay.OneLine(prompt.Trim().Split('\n')[0].TrimStart('#', ' '));
}
