using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>설정 "단축키" 탭. 지금 값은 /api/appearance로 나간다 — 데스크톱 앱과 모든 화면이 같은 것을 듣는다.</summary>
public sealed partial class SettingsModel
{
    private ShortcutStore Shortcuts => HttpContext.RequestServices.GetRequiredService<ShortcutStore>();

    public IActionResult OnPostShortcutSave(string? name, string? keys) =>
        string.IsNullOrEmpty(keys) ? BadRequest("쓸 수 없는 키예요.") : SaveShortcut(name, keys, "shortcut");

    public IActionResult OnPostShortcutOff(string? name) => SaveShortcut(name, "", "shortcut-off");

    public IActionResult OnPostShortcutReset(string? name) => SaveShortcut(name, null, "shortcut-reset");

    /// <summary>새 키를 받는 동안 데스크톱 앱이 전역 단축키를 비켜 준다 — 잡고 있으면 그 키가 화면에 오지 않는다.</summary>
    public IActionResult OnPostShortcutListen(bool on)
    {
        HttpContext.RequestServices.GetRequiredService<HotkeyStatus>().Pause(on);
        hub.TouchAll();
        return RedirectToPage();
    }

    private IActionResult SaveShortcut(string? name, string? keys, string done)
    {
        Error = Shortcuts.Set(name, keys);
        if (Error is not null) return Page();
        hub.ProfilesChanged([]); // 방을 열어 둔 창
        hub.TouchAll();          // 방이 아닌 화면 · 데스크톱 앱
        return RedirectToPage(new { done });
    }
}
