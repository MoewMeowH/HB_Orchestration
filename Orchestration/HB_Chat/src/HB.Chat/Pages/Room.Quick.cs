using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>방에 있는 첨부 하나 — 화면이 입력칸에 붙일 것.</summary>
public sealed record AttachedJson(string Name, string Path, string Url, bool Image);

/// <summary>빠른 질문의 처리기.</summary>
public sealed partial class RoomModel
{
    /// <summary>방으로 만들기: 목록에 보이는 보통 방이 된다. 대화 · 첨부 · 권한은 그대로.</summary>
    public IActionResult OnPostQuickKeep(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        if (room.DeletedAt is not null) return BadRequest("휴지통에 있는 방이에요.");
        return Change(id, r => r with { Quick = false }, "방으로 만들지 못했어요");
    }

    /// <summary>빠른 질문을 바로 지운다 (휴지통을 거치지 않는다).</summary>
    public IActionResult OnPostQuickDelete(string id, [FromServices] RoomRemover remover)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        try
        {
            return remover.DeleteQuick(id) is { } error ? BadRequest(error) : new JsonResult(new { ok = true });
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
