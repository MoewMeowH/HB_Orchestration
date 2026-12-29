namespace HB.Chat;

/// <summary>
/// 부탁한 일(<see cref="UserTodos"/>)을 방에 잇기: 사용자가 목록에서 체크한 것을 그 방의 다음 말 끝에 한 줄로 알리거나("지금 알리기"면 바로 말로),
/// 화면에서 돌린 명령이 끝나면 같은 명령의 부탁을 체크한다. 알린 것은 세션 기록에 들어간 것이 확인된 때만 알린 것으로 적는다.
/// </summary>
public sealed partial class RoomHub
{
    /// <summary>없으면 부탁한 일을 다루지 않는다 (시험).</summary>
    public UserTodos? Todos { get; init; }

    /// <summary>"지금 알리기"를 한 줄로 세운다 — 두 번 눌러도 같은 것을 두 번 보내지 않게.</summary>
    private readonly Lock _tellGate = new();

    /// <summary>아직 지휘자에게 알리지 않은 것 — 기다리는 "지금 알리기"나 지금 턴에 실린 것은 뺀다.</summary>
    public IReadOnlyList<UserTodo> TodosToTell(string roomId)
    {
        if (Todos is null) return [];
        HashSet<TodoTold> carried = [];
        if (_rooms.TryGetValue(roomId, out var live))
            lock (live.Gate) carried = [.. live.Pending.SelectMany(p => p.Todos ?? []), .. live.Todos ?? []];
        return [.. Todos.Of(roomId).Where(t => t.State != t.Known && !carried.Contains(new(t.Id, t.State)))];
    }

    /// <summary>사용자가 목록에서 바꿨다. 까닭, 되면 null.</summary>
    public string? SetTodo(string roomId, int id, TodoState state)
    {
        if (Todos!.Set(roomId, id, state, DateTimeOffset.Now) is { } error) return error;
        TodosChanged(roomId);
        return null;
    }

    /// <summary>부탁한 일에 적어 둔 명령을 '!' 명령처럼 돌린다. 까닭, 되면 null.</summary>
    public string? RunTodo(string roomId, int id, string workspace) => Todos!.Of(roomId).FirstOrDefault(t => t.Id == id) switch
    {
        null => "이 방의 부탁이 아니에요.",
        { State: not TodoState.Left } => "이미 끝난 부탁이에요.",
        { Command: null } => "명령이 없는 부탁이에요.",
        { Command: var command } => RunShell(roomId, command, workspace),
    };

    /// <summary>도는 것이 이 부탁의 명령이면 끈다.</summary>
    public bool StopTodo(string roomId, int id) => Shell.Stop(roomId, id);

    /// <summary>체크한 것을 다음 말을 기다리지 않고 지금 보낸다. 답하는 중이면 기다리는 말로. 까닭, 되면 null.</summary>
    public string? TellTodos(string roomId)
    {
        lock (_tellGate)
        {
            var items = TodosToTell(roomId);
            if (items.Count == 0) return "알릴 것이 없어요.";
            if (Enqueue(roomId, UserTodos.TellText(items), interrupt: false, todos: Told(items)) is { } error) return error;
        }
        TodosChanged(roomId);
        return null;
    }

    /// <summary>열린 화면이 목록을 다시 받게 한다. 방 잠금 밖에서 부른다.</summary>
    internal void TodosChanged(string roomId)
    {
        Post(roomId, () => new LiveEvent("todos"));
        Touch(roomId);
    }

    /// <summary>/clear로 대화를 새로 시작한 방에 부탁한 일을 옮긴다.</summary>
    public void MoveTodos(string oldId, string freshId)
    {
        if (Todos?.Move(oldId, freshId) is { } error) Notice(_rooms.GetOrAdd(freshId, id => new Live(id, this)), "부탁한 일을 옮기지 못했어요 — 이전 방에 남아 있어요: " + error);
        else TodosChanged(oldId);
    }

    /// <summary>지휘자가 일을 이어받을 새 방을 열었다 — 남은 부탁을 그 방으로. 도구 답에 붙일 글 (옮긴 것이 없으면 빈 글).</summary>
    public string HandOverTodos(string fromId, string toId)
    {
        if (Todos is null) return "";
        string? Folder(string id) => store.Get(id) is { } room ? RoomPaths.WorkDir(options.Value, room) : null;
        var (count, error) = Todos.HandOver(fromId, toId, !string.Equals(Folder(fromId), Folder(toId), StringComparison.OrdinalIgnoreCase));
        if (error is not null) return " 부탁한 일은 옮기지 못해 이 방에 남았습니다: " + error;
        if (count == 0) return "";
        TodosChanged(fromId);
        TodosChanged(toId);
        return $" 남은 부탁한 일 {count}개도 그 방으로 옮겼습니다.";
    }

    IReadOnlyList<int> IShellRooms.TodosOf(string roomId, string command) =>
        [.. Todos?.Of(roomId).Where(t => t.State == TodoState.Left && t.Command == command.Trim()).Select(t => t.Id) ?? []];

    string? IShellRooms.Finish(string roomId, IReadOnlyList<int> started, string command, string? note, string result)
    {
        IReadOnlyList<UserTodo> changed = [];
        if (Todos is not null)
        {
            (changed, var error) = Todos.Ran(roomId, started, command, note, DateTimeOffset.Now);
            if (error is not null)
            {
                ((IShellRooms)this).Notice(roomId, "부탁한 일에 결과를 적지 못했어요: " + error);
                changed = [];
            }
        }
        // 체크한 것은 결과 말에 실어 그 말이 기록에 들어간 뒤에 알린 것으로 적는다 — 결과 말이 지워지면 다음 말이 알린다.
        // 옮겨 간 방의 지휘자는 결과를 받지 않으니 거기서는 알릴 것으로 남는다
        var done = note is null ? changed.Where(t => t.RoomId == roomId).Select(t => new TodoTold(t.Id, TodoState.Done)).ToList() : [];
        var why = Enqueue(roomId, result, interrupt: false, todos: done.Count > 0 ? done : null, shell: true);
        foreach (var id in changed.Select(t => t.RoomId).Distinct()) TodosChanged(id);
        return why;
    }

    /// <summary>답을 되돌렸다 — 걷어낸 대화에서 알린 것을 다시 알릴 것으로 (되살리면 한 번 더 알리게 되지만 잃지는 않는다).</summary>
    private void UntellTodos(Live live, DateTimeOffset since)
    {
        if (Todos?.Untell(live.Id, since) is not { Changed: true } lost) return;
        if (lost.Error is not null) Notice(live, "부탁한 일에서 체크한 것을 다시 알리도록 적지 못했어요: " + lost.Error);
        else TodosChanged(live.Id);
    }

    private static IReadOnlyList<TodoTold> Told(IEnumerable<UserTodo> items) => [.. items.Select(t => new TodoTold(t.Id, t.State))];

    /// <summary>사용자가 쓴 말 끝에 체크한 것을 한 줄로 붙이고, 이 턴에 실었다고 적는다. '/' 명령과 앱이 쓴 말(보고 · 총괄 방 글 등)에는 붙이지 않는다.</summary>
    private string WithTodos(Live live, string text)
    {
        if (text.TrimStart().StartsWith('/') || RoomRelay.Speaker(text) is not null) return text;
        List<UserTodo> items;
        lock (_tellGate) // 고르고 싣는 사이 "지금 알리기"가 같은 것을 고르지 않게
        {
            items = [.. TodosToTell(live.Id).Take(UserTodos.MaxTold)];
            if (items.Count == 0) return text;
            lock (live.Gate) live.Todos = [.. live.Todos ?? [], .. Told(items)];
        }
        return text.TrimEnd() + "\n\n" + UserTodos.Line(items);
    }

    /// <summary>턴이 끝났다: 실은 것이 기록에 들어갔으면 알린 것으로 적고, 아니면 다음 말에 다시 싣게 놓아준다.</summary>
    /// <param name="crashed">앱 내부 오류로 끝난 턴 — 지휘자가 받았는지 결과로는 알 수 없다.</param>
    private void SettleTodos(Live live, RunResult result, bool crashed)
    {
        IReadOnlyList<TodoTold>? told;
        bool logged;
        lock (live.Gate)
        {
            (told, live.Todos) = (live.Todos, null);
            logged = live.TurnLogged || !crashed && !result.NotStarted && !result.Cancelled;
        }
        if (told is null) return;
        if (logged) MarkTold(live, told);
        else TodosChanged(live.Id);
    }

    private void MarkTold(Live live, IReadOnlyList<TodoTold> told)
    {
        if (Todos!.Told(live.Id, told, DateTimeOffset.Now) is { } error) Notice(live, "부탁한 일을 알린 것으로 적지 못했어요 — 같은 것을 다시 알릴 수 있어요: " + error);
        TodosChanged(live.Id);
    }
}
