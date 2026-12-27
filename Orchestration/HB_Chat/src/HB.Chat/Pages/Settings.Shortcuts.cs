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

    private IActionResult SaveShortcut(string? name, string? keys, string done)
    {
        Error = Shortcuts.Set(name, keys);
        if (Error is not null) return Page();
        hub.ProfilesChanged([]); // 방을 열어 둔 창
        hub.TouchAll();          // 방이 아닌 화면 · 데스크톱 앱
        return RedirectToPage(new { done });
    }
}
