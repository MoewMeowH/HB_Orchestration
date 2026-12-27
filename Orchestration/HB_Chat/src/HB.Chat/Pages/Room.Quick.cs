using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HB.Chat.Pages;

/// <summary>방에 있는 첨부 하나 — 화면이 입력칸에 붙일 것.</summary>
public sealed record AttachedJson(string Name, string Path, string Url, bool Image);

/// <summary>빠른 질문을 지웠다 — Left는 지우지 못하고 남은 세션 기록의 경로.</summary>
public sealed record QuickDeletedJson(IReadOnlyList<string> Left);

/// <summary>빠른 질문의 처리기.</summary>
public sealed partial class RoomModel
{
    /// <summary>빠른 질문은 폰에 없는 방이다 — 목록에서 빼도 주소를 알면 열리므로 처리기마다 받은 방으로 막는다.</summary>
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (context.HandlerArguments.TryGetValue("id", out var id) && id is string room && store.Get(room) is { Quick: true }
            && HttpContext.RequestServices.GetService<RemoteGate>()?.IsRemote(HttpContext) == true) context.Result = NotFound();
    }

    /// <summary>방으로 만들기: 목록에 보이는 보통 방이 된다. 대화 · 첨부 · 권한은 그대로.</summary>
    public IActionResult OnPostQuickKeep(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        var gone = false; // 지우는 중이면 방으로 만들었다고 하지 않는다
        var done = Change(id, r => (gone = r.DeletedAt is not null) ? r : r with { Quick = false }, "방으로 만들지 못했어요");
        return gone ? BadRequest("휴지통에 있는 방이에요.") : done;
    }

    /// <summary>빠른 질문을 바로 지운다 (휴지통을 거치지 않는다). left = 지우지 못하고 남은 세션 기록.</summary>
    public IActionResult OnPostQuickDelete(string id, [FromServices] RoomRemover remover)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        try
        {
            return remover.DeleteQuick(id, out var left) is { } error ? BadRequest(error) : new JsonResult(new QuickDeletedJson(left), JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return BadRequest($"지우지 못했어요: {ex.Message}");
        }
    }

    /// <summary>데스크톱이 올린 첨부를 이름으로 찾는다 — 화면 주소로는 이름만 받고, 경로는 그 방 첨부 폴더에서 찾은 것을 준다.</summary>
    public IActionResult OnGetAttachedJson(string id, string? name)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        if (Attachments.Resolve(Attachments.Folder(options.Value.DataFolder, id), name) is not { } path) return NotFound();
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new AttachedJson(name!, path, $"/Room/{id}?handler=Attachment&name={Uri.EscapeDataString(name!)}", Attachments.IsImage(name!)), JsonSerializerOptions.Web);
    }
}
