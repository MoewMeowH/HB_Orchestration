using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>등록한 폰 · 다른 PC 한 줄. BackedUp = 열쇠가 구글 계정 같은 곳에 저장됨.</summary>
public sealed record RemoteDeviceJson(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset LastLoginAt, bool BackedUp);

/// <summary>설정 "연결" 탭의 폰 절 — Address는 연 폰 주소, Closed는 못 연 까닭 (설정이 없으면 둘 다 null). Code는 지금 쓸 수 있는 등록 번호.</summary>
public sealed record RemoteJson(string? Address, string? Closed, string? LoadError, string? Code, DateTimeOffset? CodeUntil, int MaxName, IReadOnlyList<RemoteDeviceJson> Devices);

/// <summary>폰 등록 · 끊기. 설정 화면은 폰에서 막혀 있어 이 PC에서만 된다.</summary>
public sealed partial class SettingsModel
{
    public IActionResult OnGetRemoteJson()
    {
        var code = remoteDevices.Code;
        return Json(new RemoteJson(entrance.Address, entrance.Closed, remoteDevices.LoadError, code?.Digits, code?.Until, RemoteDevices.MaxName,
            [.. remoteDevices.All().Select(d => new RemoteDeviceJson(d.Id, d.Name, d.CreatedAt, d.LastLoginAt, d.Key.BackedUp))]));
    }

    public IActionResult OnPostRemoteCode() => RemoteDone(remoteDevices.NewCode(), "remote-code");
    public IActionResult OnPostRemoteRename(string? id, string? name) => RemoteDone(remoteDevices.Rename(id, name), "remote-renamed");
    public IActionResult OnPostRemoteRemove(string? id) => RemoteDone(remoteDevices.Remove(id), "remote-removed");

    private IActionResult RemoteDone(string? error, string done)
    {
        Error = error;
        return error is null ? RedirectToPage(new { done }) : Page();
    }
}
