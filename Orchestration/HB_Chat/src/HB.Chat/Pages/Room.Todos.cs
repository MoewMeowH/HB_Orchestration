using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>부탁한 일 하나. State는 left · done · skipped, Ran은 명령을 돌렸지만 저절로 체크하지 않은 까닭, Running은 그 명령이 지금 도는 중, Moved는 작업 폴더가 다른 방에서 옮겨 온 명령.</summary>
public sealed record UserTodoJson(int Id, string Text, string? Command, DateTimeOffset At, string State, DateTimeOffset? ClosedAt, string? Ran, bool Running, bool Moved)
{
    internal static UserTodoJson Of(UserTodo t, IReadOnlyList<int> running) => new(t.Id, t.Text, t.Command, t.At, t.State.ToString().ToLowerInvariant(), t.ClosedAt, t.Ran, running.Contains(t.Id), t.Moved);
}

/// <summary>한 방의 부탁한 일. Left는 오래된 것부터, Closed는 방금 끝난 것부터. ToTell은 다음 말에 함께 알릴 수, ShellBusy는 이 방에서 명령이 도는 중(하나씩만 돈다).</summary>
public sealed record RoomTodosJson(IReadOnlyList<UserTodoJson> Left, IReadOnlyList<UserTodoJson> Closed, int ToTell, bool ShellBusy, string? LoadError);

/// <summary>곁칸의 부탁한 일 (모두 보기도 같은 처리기로 바꾼다).</summary>
public sealed partial class RoomModel
{
    public IActionResult OnGetTodosJson(string id, [FromServices] UserTodos todos)
    {
        if (!Load(id)) return NotFound();
        var (all, running) = (todos.Of(id), hub.Shell.Running(id));
        IReadOnlyList<UserTodoJson> Shown(IEnumerable<UserTodo> items) => [.. items.Select(t => UserTodoJson.Of(t, running))];
        return Json(new RoomTodosJson(Shown(all.Where(t => t.State == TodoState.Left)),
            Shown(all.Where(t => t.State != TodoState.Left).OrderByDescending(t => t.ClosedAt)), hub.TodosToTell(id).Count, hub.ShellBusy(id), todos.LoadError));
    }

    public IActionResult OnPostTodoSet(string id, int todo, string? state)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        TodoState? to = state switch { "left" => TodoState.Left, "done" => TodoState.Done, "skipped" => TodoState.Skipped, _ => null };
        if (to is not { } value) return BadRequest("모르는 상태예요.");
        return hub.SetTodo(id, todo, value) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }

    /// <summary>
    /// 부탁한 일의 명령을 돌린다 — 화면은 번호만 보내고, 목록에 적어 둔 명령이 그대로 돈다. 그래서 폰에도 연다
    /// (아무 명령이나 받는 <see cref="OnPostShell"/>은 폰에서 막는다).
    /// </summary>
    public IActionResult OnPostTodoRun(string id, int todo)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        if (RoomPaths.WhyNotRunnable(options.Value, room, out var workspace) is { } blocked) return BadRequest(blocked);
        return hub.RunTodo(id, todo, workspace) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }

    public IActionResult OnPostTodoStop(string id, int todo)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        return hub.StopTodo(id, todo) ? new JsonResult(new { ok = true }) : BadRequest("이 부탁의 명령은 지금 돌고 있지 않아요.");
    }

    /// <summary>체크한 것을 다음 말을 기다리지 않고 지금 지휘자에게 보낸다.</summary>
    public IActionResult OnPostTodoTell(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return hub.TellTodos(id) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }
}
