using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>옆 질문 (<see cref="SideAsks"/>). 답은 side-ask 알림으로 온다.</summary>
public sealed partial class RoomModel
{
    /// <param name="ask">이어 물을 옆 질문. 없으면 새로 묻는다. 받으면 그 id를 돌려준다 — 화면이 알림보다 먼저 닫을 수 있게.</param>
    public IActionResult OnPostSideAsk(string id, string? text, string? ask)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        return hub.AskSide(id, text, ask) is { } error ? BadRequest(error) : new JsonResult(new { ok = true, ask = hub.SideAsks.Snapshot(id)?.Id });
    }

    public async Task<IActionResult> OnPostSideAskStop(string id, string? ask)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        await hub.StopSideAsk(id, ask);
        return new JsonResult(new { ok = true });
    }

    public IActionResult OnPostSideAskClose(string id, string? ask)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        hub.CloseSideAsk(id, ask ?? "");
        return new JsonResult(new { ok = true });
    }
}
