using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>빠른 질문을 열 수 있는 작업 폴더 이름 — 맨 앞이 마지막에 본 방의 폴더.</summary>
public sealed record QuickFoldersJson(IReadOnlyList<string> Folders);

/// <summary>빠른 질문 만들기 (데스크톱 단축키).</summary>
public sealed partial class IndexModel
{
    /// <param name="room">마지막에 본 방. 모르면(앱을 막 켬) 마지막에 답한 방으로 친다.</param>
    public IActionResult OnGetQuickFoldersJson(string? room)
    {
        var last = (room is null ? null : store.Get(room)) ?? store.All().Where(r => r.DeletedAt is null).MaxBy(r => r.LastRunAt);
        return Json(new QuickFoldersJson([.. options.Value.AllWorkspaces.Select(w => w.Name).OrderByDescending(name => name == last?.Workspace)]));
    }

    /// <summary>빠른 질문을 연다. 같은 폴더에 아직 말을 보내지 않은 것이 있으면 그것 — 여러 번 눌러도 빈 방이 쌓이지 않게.</summary>
    public IActionResult OnPostQuick(string workspace)
    {
        var o = options.Value;
        if (o.WorkspacePath(workspace) is null) Error = "허용 목록에 없는 작업 폴더예요.";
        else
        {
            try
            {
                if (store.All().FirstOrDefault(r => IsBlankQuick(r, workspace)) is { } blank) return Redirect($"/Room/{blank.Id}");
                var room = store.Create(workspace, PermissionLevel.Read, o.DefaultModel, null, shape: r => r with { Quick = true });
                hub.Touch(room.Id);
                return Redirect($"/Room/{room.Id}");
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Error = ex.Message;
            }
        }
        return Page();
    }

    /// <summary>처음 만든 그대로인 빠른 질문 — 권한이나 모델을 바꾼 것은 새 빠른 질문으로 쓰지 않는다.</summary>
    private bool IsBlankQuick(Room r, string workspace) =>
        r is { Quick: true, DeletedAt: null, LastRunAt: null, RunStartedAt: null, LastError: null, Level: PermissionLevel.Read } && r.Workspace == workspace
        && r.Model == options.Value.DefaultModel && !hub.IsBusy(r.Id) && transcripts.Size(r.SessionId) is null;
}
