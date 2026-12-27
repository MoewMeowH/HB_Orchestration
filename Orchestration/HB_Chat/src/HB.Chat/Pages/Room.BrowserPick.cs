using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>곁칸 브라우저 화면에서 요소 고르기 (<see cref="AgentBrowser.PickAsync"/>). 페이지를 누르지 않고 읽기만 한다.</summary>
public sealed partial class RoomModel
{
    /// <param name="x">화면 왼쪽에서의 자리 (0~1). x · y가 없으면 고르기를 켠 것 — 곁칸 그림을 새로 오게만 한다.</param>
    /// <param name="press">누름. 아니면 가리키기만 한 것이라 이름과 자리만 준다.</param>
    public async Task<IActionResult> OnGetBrowserPick(string id, double? x, double? y, bool press, CancellationToken ct)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        if (room.DeletedAt is not null) return BadRequest("휴지통에 있는 방이에요.");
        if (!ClaudeArgs.RunsCommands(room.Level)) return BadRequest("명령을 쓸 수 있는 방에서만 고를 수 있어요.");
        if (x is null && y is null)
        {
            browser.Freshen(id);
            return Json(new BrowserPickJson(null, []));
        }
        if (x is not (>= 0 and <= 1) || y is not (>= 0 and <= 1)) return BadRequest("화면 밖이에요.");
        return Json(await browser.PickAsync(id, x.Value, y.Value, press, ct));
    }
}
