using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>부탁이 남았거나 알릴 것이 있는 방 하나.</summary>
public sealed record TodoRoomJson(string Id, string Title, string Workspace, IReadOnlyList<UserTodoJson> Left, int ToTell, bool ShellBusy);

/// <summary>모든 방의 남은 부탁. LoadError는 파일을 읽지 못한 까닭.</summary>
public sealed record AllTodosJson(IReadOnlyList<TodoRoomJson> Rooms, string? LoadError);

public sealed partial class IndexModel
{
    /// <summary>부탁이 남았거나 체크한 것을 아직 알리지 않은 방만, 가장 최근에 부탁한 방부터. 휴지통 방은 빼고, 폰에는 빠른 질문도 뺀다.</summary>
    public IActionResult OnGetTodosJson([FromServices] UserTodos todos, [FromServices] RemoteGate? remote = null)
    {
        var quick = remote?.IsRemote(HttpContext) != true;
        return Json(new AllTodosJson([.. todos.All().Where(t => t.State == TodoState.Left || t.State != t.Known).GroupBy(t => t.RoomId)
            .Select(g => (Room: store.Get(g.Key), Items: g.ToList(), ToTell: hub.TodosToTell(g.Key).Count))
            .Where(g => g.Room is { DeletedAt: null } room && (quick || !room.Quick) && (g.ToTell > 0 || g.Items.Exists(t => t.State == TodoState.Left)))
            .OrderByDescending(g => g.Items.Max(t => t.At))
            .Select(g => new TodoRoomJson(g.Room!.Id, TitleOf(g.Room), g.Room.Workspace, [.. g.Items.Where(t => t.State == TodoState.Left).Select(t => UserTodoJson.Of(t, hub.Shell.Running(g.Room.Id)))], g.ToTell, hub.ShellBusy(g.Room.Id)))], todos.LoadError));
    }
}
