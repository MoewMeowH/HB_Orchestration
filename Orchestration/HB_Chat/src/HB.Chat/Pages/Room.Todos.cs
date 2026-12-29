using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>부탁한 일 하나. State는 left · done · skipped, Ran은 명령을 돌렸지만 저절로 체크하지 않은 까닭, Moved는 작업 폴더가 다른 방에서 옮겨 온 명령.</summary>
public sealed record UserTodoJson(int Id, string Text, string? Command, DateTimeOffset At, string State, DateTimeOffset? ClosedAt, string? Ran, bool Moved)
{
    internal static UserTodoJson Of(UserTodo t) => new(t.Id, t.Text, t.Command, t.At, t.State.ToString().ToLowerInvariant(), t.ClosedAt, t.Ran, t.Moved);
}

/// <summary>한 방의 부탁한 일. Left는 오래된 것부터, Closed는 방금 끝난 것부터. ToTell은 다음 말에 함께 알릴 수, ShellBusy는 이 방에서 명령이 도는 중(하나씩만 돈다).</summary>
public sealed record RoomTodosJson(IReadOnlyList<UserTodoJson> Left, IReadOnlyList<UserTodoJson> Closed, int ToTell, bool ShellBusy, string? LoadError);

/// <summary>곁칸의 부탁한 일. 명령은 '!' 명령과 같은 길(OnPostShell)로 돈다.</summary>
public sealed partial class RoomModel
{
    public IActionResult OnGetTodosJson(string id, [FromServices] UserTodos todos)
    {
        if (!Load(id)) return NotFound();
        var all = todos.Of(id);
        return Json(new RoomTodosJson([.. all.Where(t => t.State == TodoState.Left).Select(UserTodoJson.Of)],
            [.. all.Where(t => t.State != TodoState.Left).OrderByDescending(t => t.ClosedAt).Select(UserTodoJson.Of)], hub.TodosToTell(id).Count, hub.ShellBusy(id), todos.LoadError));
    }

    public IActionResult OnPostTodoSet(string id, int todo, string? state)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        TodoState? to = state switch { "left" => TodoState.Left, "done" => TodoState.Done, "skipped" => TodoState.Skipped, _ => null };
        if (to is not { } value) return BadRequest("모르는 상태예요.");
        return hub.SetTodo(id, todo, value) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }

    /// <summary>체크한 것을 다음 말을 기다리지 않고 지금 지휘자에게 보낸다.</summary>
    public IActionResult OnPostTodoTell(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return hub.TellTodos(id) is { } why ? BadRequest(why) : new JsonResult(new { ok = true });
    }
}
