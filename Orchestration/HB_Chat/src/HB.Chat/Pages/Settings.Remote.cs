using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>등록한 폰 · 다른 PC 한 줄. BackedUp = 열쇠가 구글 계정 같은 곳에 저장됨.</summary>
public sealed record RemoteDeviceJson(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset LastLoginAt, bool BackedUp, IReadOnlyList<RemotePushJson> Pushes);

/// <summary>그 기기의 열쇠로 들어와 알림을 켠 브라우저 — 구글 계정에 저장된 열쇠는 폰과 다른 PC가 같이 써서 여럿일 수 있다. Ends = 답이 끝난 것도 받는다.</summary>
public sealed record RemotePushJson(string Id, string Name, DateTimeOffset Since, bool Ends);

/// <summary>
/// 설정 "연결" 탭의 폰 절 — Address는 연 폰 주소, Closed는 못 연 까닭 (설정이 없으면 둘 다 null). Code는 지금 쓸 수 있는 등록 번호.
/// ByHand = 설정(Chat:Remote)에 적은 것을 쓴다, Linked = "폰 연동 하기"로 적어 두었다, NeedsRestart = 그것이 켠 뒤에 바뀌었다.
/// PcName = 폰에 보일 이 PC의 이름, DefaultPcName = 비우면 보일 이름.
/// </summary>
public sealed record RemoteJson(string? Address, string? Closed, string? LoadError, string? Code, DateTimeOffset? CodeUntil, int MaxName, IReadOnlyList<RemoteDeviceJson> Devices,
    bool ByHand, bool Linked, bool NeedsRestart, string PcName, string DefaultPcName, int MaxPcName);

/// <summary>"폰 연동 하기"를 누르면 보일 것 — Why가 있으면 할 수 없는 까닭이고 나머지는 비어 있다. Serve = tailscale serve를 새로 건다. Devices = 전에 등록한 기기 수.</summary>
public sealed record RemotePlanJson(string? Why, string? Address, string? Login, int Port, bool Serve, int Devices);

/// <summary>폰 등록 · 끊기. 설정 화면은 폰에서 막혀 있어 이 PC에서만 된다.</summary>
public sealed partial class SettingsModel
{
    public IActionResult OnGetRemoteJson()
    {
        var code = remoteDevices.Code;
        var pushes = remoteDevices.Pushes().ToLookup(p => p.DeviceId, p => new RemotePushJson(p.Hash, p.Name ?? RemoteDevices.NoName, p.Since, p.Ends));
        return Json(new RemoteJson(PhoneAddress, entrance.Closed, remoteDevices.LoadError, code?.Digits, code?.Until, RemoteDevices.MaxName,
            [.. remoteDevices.All().Select(d => new RemoteDeviceJson(d.Id, d.Name, d.CreatedAt, d.LastLoginAt, d.Key.BackedUp, [.. pushes[d.Id]]))],
            remoteLink.ByHand, !remoteLink.ByHand && remoteLink.Saved is not null, remoteLink.NeedsRestart, remoteDevices.PcName, remoteDevices.DefaultPcName, RemoteDevices.MaxPcName));
    }

    public async Task<IActionResult> OnGetRemotePlanJson()
    {
        var (plan, why) = await remoteLink.LookAsync(HttpContext.RequestAborted);
        return Json(new RemotePlanJson(why, plan?.Address, plan?.Login, plan?.Port ?? 0, plan?.Serve ?? false, remoteDevices.All().Count));
    }

    /// <summary>연동하기 — 화면이 보여 준 주소 · 계정을 같이 받아, 그 사이 바뀌었으면 하지 않는다.</summary>
    public async Task<IActionResult> OnPostRemoteLink(string? address, string? login)
    {
        Error = await remoteLink.TurnOnAsync(address, login);
        return Error is null ? RedirectToPage(new { done = "remote-linked" }) : Page();
    }

    public async Task<IActionResult> OnPostRemoteUnlink()
    {
        (Error, LinkNote) = await remoteLink.TurnOffAsync();
        return Error is null ? RedirectToPage(new { done = "remote-unlinked" }) : Page();
    }

    /// <summary>지금 열려 있는 폰 주소 — 연동을 껐으면 앱을 다시 켜기 전이라도 없다.</summary>
    private string? PhoneAddress => remoteLink.NeedsRestart ? null : entrance.Address;

    /// <summary>연동을 끄면서 두고 간 것.</summary>
    private string? LinkNote { get; set; }

    public IActionResult OnPostRemoteCode() => RemoteDone(remoteDevices.NewCode, "remote-code");
    public IActionResult OnPostRemoteRename(string? id, string? name) => RemoteDone(() => remoteDevices.Rename(id, name), "remote-renamed");
    public IActionResult OnPostRemotePcName(string? name) => RemoteDone(() => remoteDevices.NamePc(name), "remote-pc-name");
    public IActionResult OnPostRemoteRemove(string? id) => RemoteDone(() => remoteDevices.Remove(id), "remote-removed");
    public IActionResult OnPostRemotePushOff(string? id) => RemoteDone(() => remoteDevices.EndPush(id), "remote-push-off");

    /// <summary>폰 입구를 연 앱에서만 바꾼다 — 같은 폴더로 켠 다른 앱에서 끊으면 폰을 받는 앱은 모른 채 그대로 들이고, 다음 저장 때 되살린다.</summary>
    private IActionResult RemoteDone(Func<string?> work, string done)
    {
        Error = PhoneAddress is null ? "폰 입구를 연 앱에서 해 주세요." : work();
        return Error is null ? RedirectToPage(new { done }) : Page();
    }
}
