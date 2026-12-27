using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HB.Orchestration.Shared;

namespace HB.Chat;

/// <summary>
/// 폰 알림. 승인 · 질문 카드가 뜬 뒤 또는 답이 끝난 뒤 <see cref="Wait"/>가 지나도 답하거나 읽지 않았으면, 알림을 켠 브라우저에 신호를 보낸다.
/// 신호에는 내용이 없다 — 신호를 받은 브라우저가 이 PC에서 제목을 받아 가므로(/remote/notices) 구글 같은 푸시 회사에는 방 제목도 가지 않는다.
/// </summary>
public sealed class RemotePush(RemoteDevices devices, RoomStore store, RoomHub hub, RoomList list, ChatTranscripts transcripts, ILogger<RemotePush> log) : BackgroundService
{
    /// <summary>알림 제목만 읽는 쿠키 — 지문 로그인이 끝난 뒤에도 제목이 보이게 따로 둔다. 다른 것은 열지 못한다.</summary>
    internal const string Cookie = "__Host-hbchat-notice";
    /// <summary>쿠키를 둘 수 있는 가장 긴 시간 (브라우저 상한).</summary>
    private static readonly TimeSpan CookieLife = TimeSpan.FromDays(400);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    internal const int MaxTries = 3;
    /// <summary>아직 받아 가지 않은 알림을 갖고 있는 수 — 넘으면 오래된 것부터 버린다.</summary>
    internal const int MaxKept = 20;
    /// <summary>답 끝 신호를 꺼진 폰에 전하려고 푸시 회사가 갖고 있는 시간. 카드는 카드가 끝날 때까지다.</summary>
    private static readonly TimeSpan EndLife = TimeSpan.FromDays(1);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(10) };

    private readonly Lock _lock = new();
    /// <summary>알림을 켠 브라우저마다 (열쇠 = 알림 쿠키의 해시). 잠금 안에서.</summary>
    private readonly Dictionary<string, Box> _boxes = new(StringComparer.Ordinal);
    /// <summary>이미 본 카드 · 방마다 이미 본 답의 끝. <see cref="LookAsync"/>만 쓴다.</summary>
    private readonly HashSet<string> _seenCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _seenEnds = new(StringComparer.Ordinal);

    /// <summary>이만큼 그대로면 알린다 — PC에서 보고 있으면 그 안에 답하거나 읽음이 된다.</summary>
    internal TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>신호 보내기 (시험이 바꾼다).</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpStatusCode>> Send { get; set; } = async (ask, ct) =>
    {
        using var res = await Http.SendAsync(ask, ct);
        return res.StatusCode;
    };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { await LookAsync(stop); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning("폰 알림을 보지 못했습니다: {Error}", ex.Message); }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>새로 알릴 것을 찾아 신호를 보낸다. 한 번에 하나만 돈다.</summary>
    internal async Task LookAsync(CancellationToken ct)
    {
        IReadOnlyList<RemoteDevices.PushTarget> on;
        lock (_lock)
        {
            on = devices.Pushes();
            foreach (var gone in _boxes.Keys.Except(on.Select(p => p.Hash)).ToList()) _boxes.Remove(gone);
        }
        if (on.Count == 0) return;

        var news = FindNews(devices.Clock());
        foreach (var push in on)
        {
            foreach (var n in news.Where(n => n.At >= push.Since && (n.Card is not null || push.Ends))) Keep(push, n);
            await SignalAsync(push, ct);
        }
    }

    private List<News> FindNews(DateTimeOffset now)
    {
        var news = new List<News>();
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var room in store.All().Where(r => r.DeletedAt is null))
        {
            foreach (var card in hub.CardsOf(room.Id))
            {
                open.Add(card.Id);
                if (now - card.At >= Wait && _seenCards.Add(card.Id)) news.Add(new(room.Id, card.Question ? "질문" : "승인 요청", card.At, card.ExpiresAt, card.Id));
            }
            if (hub.StateOf(room.Id) is not { Now: RoomNow.Idle, LastEnd: { Outcome: not TurnOutcome.Stopped } end } || now - end.At < Wait
                || _seenEnds.TryGetValue(room.Id, out var seen) && seen == end.At) continue;
            _seenEnds[room.Id] = end.At;
            if (IsUnread(room)) news.Add(new(room.Id, end.Outcome == TurnOutcome.Ok ? "답 끝" : "실패", end.At, end.At + EndLife, null));
        }
        _seenCards.IntersectWith(open);
        return news;
    }

    /// <summary>읽지 않은 답이 있는지. 실패는 글 없이 끝나기도 한다 — 그때는 읽을 것이 없어 안 읽음이 0이라 실패한 것만으로 알린다.</summary>
    private bool IsUnread(Room room) => list.Summarize(room) is var s
        && (s.Unread > 0 || s.Failed && transcripts.Read(room.SessionId)?.Entries.LastOrDefault()?.Speaker != ChatSpeaker.Conductor);

    /// <summary>아직 알릴 것인지 — 신호가 가는 사이 답했거나 읽었으면 아니다.</summary>
    private bool StillWaits(News n) => n.RoomId is null || store.Get(n.RoomId) is { DeletedAt: null } room
        && (n.Card is not null ? hub.CardsOf(room.Id).Any(c => c.Id == n.Card) : hub.StateOf(room.Id).LastEnd?.At == n.At && IsUnread(room));

    private void Keep(RemoteDevices.PushTarget push, News n)
    {
        lock (_lock)
        {
            if (!_boxes.TryGetValue(push.Hash, out var box)) _boxes[push.Hash] = box = new();
            box.Kept.Add(n);
            if (box.Kept.Count > MaxKept) box.Kept.RemoveAt(0);
            (box.Owed, box.Tries, box.Next) = (true, 0, DateTimeOffset.MinValue);
        }
    }

    /// <summary>보낼 신호가 있으면 보낸다. 못 보냈으면 잠시 뒤 다시 한다 (PC가 막 깨어나 망이 붙지 않은 때). 못 보낸 까닭(null이면 보냈거나 보낼 것이 없음).</summary>
    private async Task<string?> SignalAsync(RemoteDevices.PushTarget push, CancellationToken ct)
    {
        var now = devices.Clock();
        List<News> kept;
        lock (_lock)
        {
            if (!_boxes.TryGetValue(push.Hash, out var box) || !box.Owed || box.Next > now) return null;
            box.Owed = false; // 보내는 사이 새 알림이 오면 다시 켜진다
            kept = [.. box.Kept];
        }
        kept = [.. kept.Where(n => n.Until > now && StillWaits(n))]; // 방 잠금을 쥐므로 이 잠금 밖에서
        var why = kept.Count == 0 ? null : await PostAsync(push, kept.Max(n => n.Until) - now, urgent: kept.Any(n => n.Card is not null), ct);
        lock (_lock)
        {
            if (why is not null && _boxes.TryGetValue(push.Hash, out var box) && !box.Owed && ++box.Tries < MaxTries) (box.Owed, box.Next) = (true, now + RetryAfter);
        }
        return why;
    }

    private async Task<string?> PostAsync(RemoteDevices.PushTarget push, TimeSpan life, bool urgent, CancellationToken ct)
    {
        if (devices.PushKey(out var key) is { } error) return error;
        using var ask = new HttpRequestMessage(HttpMethod.Post, push.Address);
        ask.Headers.TryAddWithoutValidation("Authorization", Authorization(key!, new(push.Address), devices.Clock()));
        ask.Headers.Add("TTL", ((long)life.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        ask.Headers.Add("Urgency", urgent ? "high" : "normal");
        string why;
        try
        {
            var code = await Send(ask, ct);
            if ((int)code is >= 200 and < 300) return null;
            why = $"푸시 서버가 {(int)code}로 답했어요";
            if (code is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                why = "이 브라우저의 알림 신청이 끝났어요";
                devices.EndPush(push); // 폰에서 알림을 껐거나 브라우저를 지웠다
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            why = ex is HttpRequestException ? $"푸시 서버에 닿지 못했어요: {ex.Message}" : "푸시 서버가 답하지 않아요";
        }
        log.LogWarning("폰 알림을 보내지 못했습니다 ({Device}): {Reason}", devices.All().FirstOrDefault(d => d.Id == push.DeviceId)?.Name, why);
        return why;
    }

    /// <summary>푸시 서버에 내는 서명 (VAPID, RFC 8292): 어느 서버에 · 언제까지. 보내는 사람 연락처는 적지 않는다.</summary>
    internal static string Authorization(byte[] key, Uri address, DateTimeOffset now)
    {
        using var ec = ECDsa.Create();
        ec.ImportPkcs8PrivateKey(key, out _);
        var claims = JsonSerializer.SerializeToUtf8Bytes(new { aud = address.GetLeftPart(UriPartial.Authority), exp = now.AddHours(12).ToUnixTimeSeconds() });
        var text = $"{Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8)}.{Base64Url.EncodeToString(claims)}";
        return $"vapid t={text}.{Base64Url.EncodeToString(ec.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256))}, k={PublicKey(ec)}";
    }

    /// <summary>브라우저가 알림을 신청할 때 넣는 공개 열쇠 (점 하나, 65바이트).</summary>
    private static string PublicKey(ECDsa ec) => ec.ExportParameters(false).Q is var q ? Base64Url.EncodeToString([4, .. q.X!, .. q.Y!]) : "";

    /// <summary>브라우저 회사의 푸시 서버인지 (구글 · 모질라 · 마이크로소프트) — 폰이 준 주소로 PC가 요청을 보내므로 다른 곳은 받지 않는다.</summary>
    internal static bool IsPushServer(string? address) => address is { Length: <= 2000 } && Uri.TryCreate(address, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0
        && (u.Host == "fcm.googleapis.com" || u.Host.EndsWith(".push.services.mozilla.com", StringComparison.Ordinal) || u.Host.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    /// <summary>브라우저가 받아 갈 알림 — 주고 나면 버린다. 그 사이 답했거나 읽은 것은 뺀다.</summary>
    internal IReadOnlyList<Notice> Take(string hash)
    {
        List<News> kept;
        lock (_lock)
        {
            if (!_boxes.TryGetValue(hash, out var box)) return [];
            kept = [.. box.Kept];
            box.Kept.Clear();
        }
        return [.. kept.Where(StillWaits).Select(n => n.RoomId is null ? new Notice(n.Kind, "hello", "/")
            : new Notice($"{n.Kind} · {list.Summarize(store.Get(n.RoomId)!).Title}", n.RoomId, "/Room/" + n.RoomId))];
    }

    public static void Map(WebApplication app, RemoteGate? remote)
    {
        if (remote is null) return;
        var push = app.Services.GetRequiredService<RemotePush>();
        var devices = app.Services.GetRequiredService<RemoteDevices>();
        RemoteDevices.PushTarget? Mine(HttpContext ctx) => devices.ByPush(ctx.Request.Cookies[Cookie]);
        static IResult Refuse(string why, int code = StatusCodes.Status400BadRequest) => Results.Text(why, "text/plain; charset=utf-8", statusCode: code);
        async ValueTask<object?> PhoneOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next) => remote.IsRemote(context.HttpContext) ? await next(context) : Results.NotFound();

        // 신호를 받은 폰이 부른다 — 지문 로그인이 끝난 뒤에도 오므로 알림 쿠키로만 가른다
        app.MapPost("/remote/notices", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Mine(ctx) is { } mine ? Results.Json(push.Take(mine.Hash)) : Refuse("알림을 켠 브라우저가 아니에요.", StatusCodes.Status401Unauthorized);
        }).AddEndpointFilter(PhoneOnly);

        // 아래는 지문으로 들어온 기기만 (RemoteGate)
        var group = app.MapGroup("/push").AddEndpointFilter(PhoneOnly);
        group.MapGet("", (HttpContext ctx) =>
        {
            if (devices.PushKey(out var key) is { } error) return Refuse(error);
            using var ec = ECDsa.Create();
            ec.ImportPkcs8PrivateKey(key, out _);
            ctx.Response.Headers.CacheControl = "no-store";
            var mine = Mine(ctx);
            return Results.Json(new { key = PublicKey(ec), on = mine is not null, ends = mine?.Ends ?? true });
        });
        group.MapPost("/on", (Asked body, HttpContext ctx) =>
        {
            if (!IsPushServer(body.Address)) return Refuse("이 브라우저의 알림 서버는 쓸 수 없어요. Chrome · Edge · Firefox로 열어 주세요.");
            if (devices.SetPush(ctx.Request.Cookies[RemoteLogin.Cookie], body.Address!, body.Ends, ctx.Request.Cookies[Cookie], out var cookie) is { } error) return Refuse(error);
            if (cookie is not null) ctx.Response.Cookies.Append(Cookie, cookie, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = CookieLife });
            return Results.NoContent();
        });
        // 켠 뒤 한 번 보내 본다 — 앞 답의 쿠키를 받은 다음이어야 폰이 제목을 읽는다
        group.MapPost("/check", async (HttpContext ctx) =>
        {
            if (Mine(ctx) is not { } mine) return Refuse("알림이 꺼져 있어요.");
            push.Keep(mine, new(null, "알림을 켰어요", devices.Clock(), devices.Clock() + TimeSpan.FromMinutes(5), null));
            if (await push.SignalAsync(mine, ctx.RequestAborted) is not { } why) return Results.NoContent();
            devices.EndPush(mine);
            return Refuse("알림을 켜지 못했어요. " + why);
        });
        group.MapPost("/off", (HttpContext ctx) =>
        {
            ctx.Response.Cookies.Delete(Cookie, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
            return Mine(ctx) is { } mine && devices.EndPush(mine) is { } error ? Refuse(error) : Results.NoContent();
        });
    }

    /// <param name="RoomId">null이면 켠 뒤 보내 보는 알림.</param>
    /// <param name="Card">승인 · 질문 카드의 id, 답 끝이면 null.</param>
    private sealed record News(string? RoomId, string Kind, DateTimeOffset At, DateTimeOffset Until, string? Card);

    private sealed class Box
    {
        /// <summary>기기가 아직 받아 가지 않은 알림.</summary>
        public readonly List<News> Kept = [];
        /// <summary>보내야 할 신호가 있는지 · 못 보낸 횟수 · 다시 보낼 때.</summary>
        public bool Owed;
        public int Tries;
        public DateTimeOffset Next;
    }

    internal sealed record Notice(string Title, string Tag, string Url);

    private sealed record Asked(string? Address, bool Ends);
}
