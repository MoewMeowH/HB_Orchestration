using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>방의 폴더 경로 (우클릭 메뉴의 복사). Work는 이 방이 실제로 일하는 폴더, Root는 등록된 원래 폴더 — 등록이 지워졌으면 둘 다 null.</summary>
public sealed record WorkFoldersJson(string? Work, string? Root);

/// <summary>우클릭 메뉴에서 이 PC의 프로그램으로 열기. 화면은 방과 파일 경로만 말하고, 무엇을 띄울지는 <see cref="Launcher"/>가 정한다.</summary>
public sealed partial class RoomModel
{
    public IActionResult OnGetWorkFoldersJson(string id)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        Room = room;
        return Json(new WorkFoldersJson(FullFolder(WorkspacePath), FullFolder(RoomPaths.ConfigDir(options.Value, room))));
    }

    /// <summary>설정에 적은 경로는 '/'나 끝의 '\'가 섞여 있다 — Windows가 쓰는 모양으로.</summary>
    private static string? FullFolder(string? dir) => dir is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

    /// <param name="what">work(방이 일하는 폴더) · root(등록된 원래 폴더) · terminal(그 폴더에서 터미널) · file(파일 위치) · rider(파일을 그 줄로).</param>
    public async Task<IActionResult> OnPostLaunch(string id, string? what, string? path, int? line, [FromServices] Launcher launcher)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        Room = room;
        if (room.DeletedAt is not null) return BadRequest("휴지통에 있는 방이에요.");
        if (FullFolder(what == "root" ? RoomPaths.ConfigDir(options.Value, room) : WorkspacePath) is not { } folder || !Directory.Exists(folder))
            return BadRequest("작업 폴더를 찾지 못했어요. 폴더나 설정의 등록이 지워졌는지 보세요.");
        try
        {
            Launcher.Call call;
            switch (what)
            {
                case "work" or "root":
                    call = Launcher.OpenFolder(folder);
                    break;
                case "terminal":
                    if (launcher.FindTerminal() is not { } wt) return BadRequest("이 PC에서 Windows 터미널을 찾지 못했어요.");
                    call = Launcher.OpenTerminal(wt, folder);
                    break;
                case "file" or "rider":
                    if (WorkspaceFiles.Inside(folder, path) is not { } file) // 내용을 화면에 내주지 않으니 비밀로 보이는 이름도 연다
                        return BadRequest("작업 폴더에 없는 파일이에요.");
                    if (what == "file") call = Launcher.ShowFile(file.FullName);
                    else if (launcher.FindRider() is { } rider) call = Launcher.OpenRider(rider, folder, file.FullName, line);
                    else return BadRequest("이 PC에서 Rider를 찾지 못했어요.");
                    break;
                default:
                    return BadRequest("무엇을 열지 알 수 없어요.");
            }
            await launcher.Run(call);
        }
        catch (TimeoutException) { return BadRequest("탐색기가 답하지 않아요. 늦게 열릴 수 있으니 조금 기다려 보세요."); }
        catch (Exception ex) // 셸 COM(dynamic)은 실패 모양이 여럿이다 — COM · 바인더 · 캐스트 · 인자 예외
        {
            return BadRequest("Windows가 열지 못했어요: " + ex.Message);
        }
        return new JsonResult(new { ok = true });
    }
}
