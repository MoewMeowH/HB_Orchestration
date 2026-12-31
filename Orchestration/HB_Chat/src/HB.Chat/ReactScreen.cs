using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;

namespace HB.Chat;

/// <summary>
/// React 화면 (원본 src/HB.Chat.Web, 빌드 결과 wwwroot/v2는 git에 없음). `/` · `/Settings` · `/Room/{id}` · `/Runs` · `/Runs/{호출}` · `/Verdicts` · `/Sessions` · `/Sessions/{세션}`을 그냥 열면 이 화면을 주고,
/// `?handler=…`와 POST는 같은 주소의 Razor 페이지 처리기가 받는다. 화면을 빌드하지 않았으면 빌드하는 방법을 보인다.
/// 스크립트 · 스타일(/v2/assets/…)은 정적 파일이 준다 — /v2/ 전체를 끝점으로 받으면 정적 파일이 비켜 간다.
/// </summary>
public static class ReactScreen
{
    /// <summary>끝점으로 두면 같은 주소의 Razor 페이지와 겹치므로 그 앞에서 가른다.</summary>
    public static void UseReactScreen(this WebApplication app, RemoteGate? remote) => app.Use(async (ctx, next) =>
    {
        var get = HttpMethods.IsGet(ctx.Request.Method);
        if (!(get || HttpMethods.IsHead(ctx.Request.Method)) || ctx.Request.Query.ContainsKey("handler")
            || !IsScreen(ctx.Request.Path, out var room))
        {
            await next();
            return;
        }
        if (app.Environment.WebRootFileProvider.GetFileInfo("v2/index.html") is not { Exists: true } index)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            if (get) await ctx.Response.WriteAsync(NotBuilt);
            return;
        }
        // 없는 방은 404로 답하되 화면은 준다 — "방을 찾지 못했어요"와 방 목록이 보인다
        if (room is not null && (!RoomStore.IsRoomId(room) || ctx.RequestServices.GetRequiredService<RoomStore>().Get(room) is null))
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache"; // 빌드할 때마다 스크립트 이름이 바뀐다
        if (!get) return;
        // 테마를 심어 보낸다 — 스크립트가 물어 온 뒤에 칠하면 밝은 테마에서 어두운 화면이 먼저 보인다. data-remote = 폰 입구로 연 화면 (지문 화면을 거친다), 값은 이 PC의 이름 — 홈 화면에 앱으로 놓을 수 있게 앱 정보도 단다
        using var html = new StreamReader(index.CreateReadStream());
        var theme = ctx.RequestServices.GetRequiredService<ProfileStore>().Theme();
        var phone = remote?.IsRemote(ctx) == true;
        var pc = phone ? $" data-remote=\"{HtmlEncoder.Default.Encode(ctx.RequestServices.GetRequiredService<RemoteDevices>().PcName)}\"" : "";
        await ctx.Response.WriteAsync((await html.ReadToEndAsync()).Replace("<html lang=\"ko\">", $"<html lang=\"ko\" data-theme=\"{theme}\"{pc}>")
            .Replace("</head>", phone ? "<link rel=\"manifest\" href=\"/manifest.webmanifest\"></head>" : "</head>"));
    });

    private const string NotBuilt = """
        <!doctype html>
        <html lang="ko">
        <head><meta charset="utf-8"><title>HB Chat</title>
        <style>body { max-width: 640px; margin: 12vh auto; padding: 0 24px; background: #16181d; color: #e6e8ec; font: 15px/1.7 "Segoe UI", "Malgun Gothic", sans-serif } code { color: #9ecbff }</style></head>
        <body>
        <h1>화면을 아직 빌드하지 않았어요</h1>
        <ol>
        <li>Node.js 24를 깔아 주세요 (nodejs.org).</li>
        <li>앱을 완전히 끄고 탐색기에서 <code>HB_Chat_Desktop.bat</code>이나 <code>HB_Chat.bat</code>으로 다시 켜 주세요. 화면도 같이 빌드해요. 트레이의 "새 판 받고 다시 켜기"는 방금 깐 Node.js를 찾지 못해요.</li>
        </ol>
        <p>화면만 빌드하려면 <code>src\HB.Chat.Web\build.cmd</code>를 돌린 뒤 이 화면을 새로 고쳐 주세요.</p>
        </body>
        </html>
        """;

    public static void MapReactScreen(this WebApplication app, RemoteGate? remote)
    {
        // 홈 화면에 놓는 앱의 정보 — 폰에는 이름만 이 PC의 것으로 바꿔 준다. id · scope가 그대로여야 이미 놓은 앱과 켜 둔 알림이 이어진다
        if (remote is not null)
            app.MapGet("/manifest.webmanifest", async (RemoteDevices devices, HttpContext ctx) =>
            {
                await using var file = app.Environment.WebRootFileProvider.GetFileInfo("manifest.webmanifest").CreateReadStream();
                var manifest = (await JsonNode.ParseAsync(file))!;
                var name = $"{devices.PcName} · HB Chat"; // PC 이름이 앞 — 아이콘 아래에는 앞부분만 보인다
                (manifest["name"], manifest["short_name"]) = (name, name);
                ctx.Response.Headers.CacheControl = "no-cache";
                return Results.Text(manifest.ToJsonString(), "application/manifest+json");
            });
        // POST에 붙일 위조 방지 토큰 (다른 출처는 CORS가 없어 읽지 못한다)
        app.MapGet("/v2/token", (IAntiforgery antiforgery, HttpContext ctx) =>
        {
            var token = antiforgery.GetAndStoreTokens(ctx).RequestToken;
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { token });
        });
    }

    private static bool IsScreen(PathString path, out string? room)
    {
        room = null;
        var parts = (path.Value ?? "").Trim('/').Split('/');
        if (parts.Length == 1) return parts[0].Length == 0 || new[] { "Settings", "Runs", "Verdicts", "Sessions" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        if (parts.Length == 2 && new[] { "Runs", "Sessions" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return true;
        if (parts.Length != 2 || !parts[0].Equals("Room", StringComparison.OrdinalIgnoreCase)) return false;
        room = parts[1];
        return true;
    }
}
