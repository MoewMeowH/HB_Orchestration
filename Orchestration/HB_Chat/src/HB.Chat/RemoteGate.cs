using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace HB.Chat;

/// <summary>
/// 폰 전용 입구 (보안). Tailscale Serve가 넘겨주는 로컬 포트를 하나 더 열고, 그 포트로 온 요청은 설정한 주소 · 계정 · 지문 로그인(<see cref="RemoteLogin"/>) · 아래에 적은 기능만 받는다.
/// 폰인지는 들어온 포트로 가린다 — Host 같은 머리글은 보내는 쪽이 꾸밀 수 있다. PC 주소는 이 PC에서 바로 온 요청만 받는다.
/// 계정 머리글(<see cref="LoginHeader"/>)은 Serve가 덮어쓰므로 폰에서는 꾸밀 수 없다. 이 PC 안의 프로그램은 꾸밀 수 있지만, 그 프로그램은 PC 주소도 부를 수 있다.
/// 기능은 연 것만 적는다 — 새 처리기 · 새 주소는 저절로 막힌다.
/// </summary>
public sealed class RemoteGate : IPageFilter
{
    internal const string LoginHeader = "Tailscale-User-Login";
    /// <summary>Serve가 넘기는 요청마다 붙이는 머리글 (공개 요청 · 태그 붙은 기기도).</summary>
    internal const string ForwardedHeader = "X-Forwarded-Host";
    internal const string NotOpen = "폰에서는 쓸 수 없는 기능이에요. PC에서 해 주세요.";
    internal const string NeedsLogin = "지문으로 다시 들어와야 해요.";

    /// <summary>폰에서 여는 처리기 (페이지 · 메서드 · 이름).</summary>
    internal static readonly HashSet<(string Page, string Method, string Handler)> OpenHandlers =
    [
        .. Handlers("/Index", "Get", "HomeJson", "SideJson", "SearchJson", "LimitsJson", "SharesJson", "SchedulesJson", "ScheduleNextJson", "TodosJson", "RebuildStopsJson"),
        .. Handlers("/Index", "Post", "Create", "ScheduleSave", "ScheduleSwitch", "SchedulePause", "ScheduleDelete", "ScheduleRun", "Rebuild", "RebuildSeen"),
        .. Handlers("/Room", "Get",
            "ChatJson", "MessagesJson", "FindJson", "RunsJson", "OpinionsJson", "Commands",
            "InfoJson", "SideRunsJson", "SubRoomsJson", "SubWaitsJson", "ConnectionsJson", "RepoPeers", "ChangesJson", "ChangeDiffJson",
            "OutsideChoices", "OutsideGemini", "OutsideAsk", "CanaryJson", "TodosJson",
            "DocsJson", "Doc", "FileJson", "AttachmentsJson", "Attachment", "Shown", "ShownDoc", "Shot", "BrowserFrame"),
        .. Handlers("/Room", "Post",
            "Send", "Interrupt", "Steer", "SteerQueued", "SendNow", "CancelQueued", "SendUnsent", "DropUnsent", "Attach", "FileRefs",
            "Answer", "Approve", "TrustOff", "Stop", "StopTask", "WrapUp", "MarkRead", "LiveHtml",
            "OutsideAsk", "OutsideAskAgain", "OutsideAskStop", "OutsideAskShare", "Canary",
            "Settings", "Rename", "Pin", "PlanNext", "EndRest", "Continue", "Reserve", "Unreserve", "DismissCut", "TodoSet", "TodoTell", "TodoRun", "TodoStop"),
        .. Handlers("/Runs", "Get", "ListJson", "CallJson", "Prompt", "Answer", "Source", "FileJson", "Image"),
        .. Handlers("/Verdicts", "Get", "VerdictsJson"),
        .. Handlers("/Sessions", "Get", "ListJson", "RunJson", "DetailJson", "ChatJson", "AgentsJson", "AgentJson", "MissingJson", "ContextsJson", "ContextJson"),
    ];

    /// <summary>지문으로 들어오기 전에도 주는 것: 화면을 그리는 코드 · 알림을 띄우는 코드 · 앱 정보와 아이콘. 화면 틀은 <see cref="IsOpenBeforeLogin"/>, 자료는 하나도 없다.</summary>
    private static readonly string[] CodePaths = ["/chat.embeds.js", "/chat.util.js", "/v2/token", "/sw.js", "/manifest.webmanifest", "/app-192.png", "/app-512.png"];
    private static readonly PathString[] CodeFolders = ["/v2/assets", "/lib"];

    /// <summary>폰에서 여는 주소 (읽기만). 첫 화면 · 방 · 기록은 <see cref="IsPage"/> — 처리기를 위 표가 다시 가른다.</summary>
    private static readonly string[] OpenPaths = [.. CodePaths, "/push", "/api/appearance", "/api/rooms", "/events"];
    private static readonly PathString[] OpenFolders = [.. CodeFolders, "/events", "/sticker", "/sticker-pack", "/profile-image"];
    /// <summary>폰에서 여는 주소 가운데 보내는 것: 알림 켜기 · 보내 보기 · 끄기 (<see cref="RemotePush"/>).</summary>
    private static readonly string[] OpenPosts = ["/push/on", "/push/check", "/push/off"];

    /// <summary>로그인 주소와 알림 제목(<see cref="RemotePush"/>의 쿠키로 가름)만 두는 곳 — 이 아래는 지문으로 들어오기 전에도 모두 열린다.</summary>
    private static readonly PathString LoginFolder = "/remote";

    private readonly int _port;
    private readonly Uri _address;
    private readonly string _login;
    private readonly CancellationTokenSource _closed = new();

    private RemoteGate(int port, Uri address, string login) => (_port, _address, _login) = (port, address, login);

    internal Uri Address => _address;

    /// <summary>입구를 닫는다 — 이제부터 폰 요청을 받지 않고, 이어져 있던 것도 끊는다. 포트는 앱이 꺼질 때까지 쥐고 있는다.</summary>
    internal void Close() => _closed.Cancel();

    /// <summary>
    /// 설정(Chat:Remote)이 있으면 입구를 더한다. 없으면 null, 설정이 틀렸거나 포트를 쓸 수 없어도 null이고 까닭을 준다 — 앱은 그대로 켠다.
    /// 앱을 만들기 전에 부른다: 만든 뒤 app.Urls에 더하거나 Kestrel Listen을 쓰면 원래 주소가 닫힌다.
    /// </summary>
    public static RemoteGate? Open(WebApplicationBuilder builder, out string? closed)
    {
        closed = null;
        var remote = builder.Configuration.GetSection("Chat:Remote");
        var (portText, addressText, login) = (remote["Port"], remote["Address"], remote["Login"]?.Trim());
        if (string.IsNullOrWhiteSpace(portText) && string.IsNullOrWhiteSpace(addressText) && string.IsNullOrEmpty(login)) return null;

        var urls = builder.Configuration["urls"] ?? "";
        Socket? held = null;
        closed = WhyInvalid(portText, addressText, login, urls, out var port, out var address) ?? Hold(port, out held);
        if (closed is not null) return null;

        // 원래 주소가 앞 — 앱 MCP가 첫 로컬 주소를 쓴다 (TerminalMcp.LoopbackUrl)
        builder.WebHost.UseUrls($"{urls};http://127.0.0.1:{port}");
        builder.Services.Configure<SocketTransportOptions>(o => o.CreateBoundListenSocket = at =>
            at.Equals(held!.LocalEndPoint) ? held : SocketTransportOptions.CreateDefaultBoundListenSocket(at));
        builder.Services.PostConfigure<HostFilteringOptions>(o => o.AllowedHosts = [.. o.AllowedHosts, address!.Host]);
        return new RemoteGate(port, address!, login!);
    }

    /// <summary>설정이 틀린 까닭. 주소는 ts.net만 — 다른 터널은 계정 머리글을 덮어쓰지 않아 누구나 꾸밀 수 있다.</summary>
    internal static string? WhyInvalid(string? portText, string? addressText, string? login, string urls, out int port, out Uri? address)
    {
        address = null;
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
            return "Chat:Remote:Port는 1~65535 사이 숫자여야 해요";
        if (string.IsNullOrWhiteSpace(urls)) return "앱 주소(Urls)가 비어 있으면 폰 입구만 열리게 돼요 — Urls를 적어 주세요";
        var number = port;
        if (urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(u => BindingAddress.Parse(u).Port == number))
            return $"Chat:Remote:Port {port}는 이 앱이 이미 쓰는 포트예요 — 다른 번호로 적어 주세요";
        if (!Uri.TryCreate(addressText?.Trim(), UriKind.Absolute, out address) || address.Scheme != Uri.UriSchemeHttps
            || !address.Host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase) || address.PathAndQuery != "/" || address.UserInfo.Length > 0 || address.Fragment.Length > 0)
            return "Chat:Remote:Address는 https://PC이름.tail이름.ts.net 모양이어야 해요";
        return string.IsNullOrEmpty(login) ? "Chat:Remote:Login에 내 Tailscale 계정을 적어야 해요" : null;
    }

    /// <summary>
    /// 포트를 미리 잡는다 — 못 잡으면 그 까닭. 잡은 소켓은 앱이 켜질 때 그대로 넘긴다: 놓았다가 다시 열면 그 사이 다른 프로그램이 가져갈 수 있고,
    /// 그러면 앱 전체가 켜지지 않는다.
    /// </summary>
    internal static string? Hold(int port, out Socket? held)
    {
        held = null;
        try
        {
            held = SocketTransportOptions.CreateDefaultBoundListenSocket(new IPEndPoint(IPAddress.Loopback, port));
            return null;
        }
        catch (SocketException ex)
        {
            return $"포트 {port}을(를) 열 수 없어요: {ex.Message}";
        }
    }

    /// <summary>폰 입구로 온 요청인지.</summary>
    public bool IsRemote(HttpContext ctx) => ctx.Connection.LocalPort == _port;

    /// <summary>설정에 적은 폰 주소의 호스트 — 입구를 못 열었어도 준다 (같은 설정으로 먼저 켠 앱이 받고 있을 수 있다). 없으면 null.</summary>
    public static string? AddressHost(IConfiguration configuration) =>
        Uri.TryCreate(configuration["Chat:Remote:Address"]?.Trim(), UriKind.Absolute, out var address) ? address.Host : null;

    /// <summary>
    /// 폰으로 보낼 방 신호. 터미널 · '!' 명령 · 옆 질문은 폰에서 막은 기능이라 목록 · 출력도 보내지 않는다 (null이면 안 보냄).
    /// 명령의 시작 · 끝은 부탁한 일이 바뀐 것으로만 알린다 — 그 실행 단추가 잠기고 풀리게.
    /// </summary>
    public static LiveEvent? ForPhone(LiveEvent ev) => ev.Kind is "shell-start" or "shell-end" ? new("todos")
        : ev.Kind.StartsWith("term", StringComparison.Ordinal) || ev.Kind.StartsWith("shell-", StringComparison.Ordinal) || ev.Kind.StartsWith("side-ask", StringComparison.Ordinal)
            ? null : ev with { Terminals = null, Shell = null, SideAsk = null };

    /// <summary>PC 주소로 온 요청을 받지 않는 까닭 — Serve를 PC 포트에 잘못 이으면 계정 확인 없이 모든 기능이 열린다. Host는 꾸밀 수 있어 그것만으로는 못 가린다.</summary>
    private static string? PcRefusal(HttpContext ctx, RemoteGate? remote) =>
        ctx.Request.Headers.ContainsKey(ForwardedHeader) || string.Equals(ctx.Request.Host.Host, remote?._address.Host, StringComparison.OrdinalIgnoreCase)
            ? "PC 주소는 이 PC에서 바로 온 요청만 받아요." : null;

    /// <summary>폰 요청을 받지 않는 까닭 (null이면 받음).</summary>
    private string? Refusal(HttpContext ctx)
    {
        var req = ctx.Request;
        if (_closed.IsCancellationRequested) return "폰 연동을 껐어요.";
        if (!string.Equals(req.Host.Value, _address.Authority, StringComparison.OrdinalIgnoreCase)) return "폰 입구는 설정한 주소로만 열려요.";
        if (!string.Equals(req.Headers[LoginHeader], _login, StringComparison.OrdinalIgnoreCase)) return "설정한 Tailscale 계정만 쓸 수 있어요.";
        return IsOpenPath(req.Path, req.Method) ? null : NotOpen;
    }

    /// <summary>
    /// 다른 문지기보다 먼저 부른다 (입구가 없어도 — PC 주소를 지킨다). 통과한 폰 요청은 https로 표시한다: Serve가 https를 풀어 넘기므로,
    /// 안 하면 같은 출처 검사에서 걸린다. 로그인이 끝나면(시간이 다 됨 · 기기를 끊음) 그 로그인으로 온 요청은 연결째 끊는다 — 열려 있던 실시간 연결로 글이 더 가지 않고,
    /// 보내던 요청의 나머지를 받아 처리하지도 않게.
    /// </summary>
    public static void Use(WebApplication app, RemoteGate? remote)
    {
        var devices = app.Services.GetRequiredService<RemoteDevices>();
        app.Use(async (ctx, next) =>
        {
            var phone = remote?.IsRemote(ctx) == true;
            if ((phone ? remote!.Refusal(ctx) : PcRefusal(ctx, remote)) is { } why)
            {
                await Refuse(ctx, StatusCodes.Status403Forbidden, why);
                return;
            }
            if (phone) ctx.Request.Scheme = Uri.UriSchemeHttps;
            using var closed = phone ? remote!._closed.Token.Register(ctx.Abort) : default;
            if (!phone || IsOpenBeforeLogin(ctx.Request))
            {
                await next();
                return;
            }
            if (devices.Find(ctx.Request.Cookies[RemoteLogin.Cookie]) is not { } ended)
            {
                await Refuse(ctx, StatusCodes.Status401Unauthorized, NeedsLogin);
                return;
            }
            using var cut = ended.Register(ctx.Abort);
            await next();
        });
    }

    private static Task Refuse(HttpContext ctx, int code, string why)
    {
        ctx.Response.StatusCode = code;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        return ctx.Response.WriteAsync(why);
    }

    internal static bool IsOpenPath(PathString path, string method) => IsPage(path) || Under(LoginFolder, path)
        || (IsRead(method) && (OpenPaths.Contains(path.Value, StringComparer.OrdinalIgnoreCase) || OpenFolders.Any(f => Under(f, path))))
        || (HttpMethods.IsPost(method) && OpenPosts.Contains(path.Value, StringComparer.OrdinalIgnoreCase));

    /// <summary>화면 틀(처리기를 부르지 않은 페이지) · 화면 코드 · 로그인 주소.</summary>
    private static bool IsOpenBeforeLogin(HttpRequest req) => Under(LoginFolder, req.Path)
        || (IsRead(req.Method) && ((IsPage(req.Path) && !req.Query.ContainsKey("handler"))
            || CodePaths.Contains(req.Path.Value, StringComparer.OrdinalIgnoreCase) || CodeFolders.Any(f => Under(f, req.Path))));

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
    private static bool Under(PathString folder, PathString path) => path.StartsWithSegments(folder, out var rest) && rest.HasValue;

    /// <summary>처리기 표가 다시 가르는 페이지: 첫 화면 · /Room/{방} · /Runs · /Runs/{호출} · /Verdicts · /Sessions · /Sessions/{세션} — 그 아래 주소는 아니다.</summary>
    private static bool IsPage(PathString path) => path == "/" || path == "/Runs" || path == "/Verdicts" || path == "/Sessions"
        || IsOneUnder("/Room", path) || IsOneUnder("/Runs", path) || IsOneUnder("/Sessions", path);
    private static bool IsOneUnder(PathString folder, PathString path) => path.StartsWithSegments(folder, out var rest) && rest.Value is ['/', _, ..] id && id.LastIndexOf('/') == 0;

    internal static bool IsOpenHandler(string page, string method, string? handler) => OpenHandlers.Contains((page, method, handler ?? ""));

    private static IEnumerable<(string, string, string)> Handlers(string page, string method, params string[] names) => names.Select(n => (page, method, n));

    public void OnPageHandlerSelected(PageHandlerSelectedContext context) { }

    /// <summary>실제로 고른 처리기로 본다 — 주소 글자로 보면 다르게 쓴 주소가 빠져나갈 수 있다.</summary>
    public void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!IsRemote(context.HttpContext)) return;
        if (context.HandlerMethod is { } handler && IsOpenHandler(context.ActionDescriptor.ViewEnginePath, handler.HttpMethod, handler.Name)) return;
        context.Result = new ContentResult { StatusCode = StatusCodes.Status403Forbidden, Content = NotOpen, ContentType = "text/plain; charset=utf-8" };
    }

    public void OnPageHandlerExecuted(PageHandlerExecutedContext context) { }
}

/// <summary>설정 화면에 보일 폰 입구 — 열었으면 Address, 못 열었으면 Closed(까닭), 설정이 없으면 둘 다 null.</summary>
public sealed record RemoteEntrance(string? Address, string? Closed);
