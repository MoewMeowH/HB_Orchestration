using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HB.Orchestration.Shared;

namespace HB.Chat;

/// <summary>
/// 폰 알림. 승인 · 질문 카드가 뜬 뒤 또는 답이 끝난 뒤 <see cref="Wait"/>가 지나도 답하거나 읽지 않았으면, 알림을 켠 브라우저에 신호를 보낸다.
/// PC를 <see cref="Away"/>만큼 안 만졌고 폰에서 그 방을 보고 있지도 않으면 카드는 기다리지 않고 보낸다.
/// 예약 작업이 알렸거나 못 끝낸 것도 같다 — 답 끝을 받지 않기로 했어도 보낸다 (사용자가 알려 달라고 맡긴 것).
/// 폰에서 누른 "다시 빌드하고 켜기"의 결과는 기다리지 않고 보낸다.
/// 신호에는 내용이 없다 — 신호를 받은 브라우저가 이 PC에서 제목을 받아 가므로(/remote/notices) 구글 같은 푸시 회사에는 방 제목도 가지 않는다.
/// </summary>
public sealed class RemotePush(RemoteDevices devices, RoomStore store, RoomHub hub, RoomList list, ChatTranscripts transcripts, ScheduleRunner schedules, AppRebuild rebuild, ILogger<RemotePush> log) : BackgroundService
{
    /// <summary>알림 제목만 읽는 쿠키 — 지문 로그인이 끝난 뒤에도 제목이 보이게 따로 둔다. 다른 것은 열지 못한다.</summary>
    internal const string Cookie = "__Host-hbchat-notice";
    /// <summary>쿠키를 둘 수 있는 가장 긴 시간 (브라우저 상한).</summary>
    private static readonly TimeSpan CookieLife = TimeSpan.FromDays(400);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    internal const int MaxTries = 3;
    /// <summary>아직 띄우지 않은 알림을 갖고 있는 수 — 넘으면 오래된 것부터 버린다.</summary>
    internal const int MaxKept = 20;
    /// <summary>답 끝 신호를 꺼진 폰에 전하려고 푸시 회사가 갖고 있는 시간. 카드는 카드가 끝날 때까지다.</summary>
    private static readonly TimeSpan EndLife = TimeSpan.FromDays(1);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(10) };

    private readonly Lock _lock = new();
    /// <summary>알림을 켠 브라우저마다 (열쇠 = 알림 쿠키의 해시). 잠금 안에서.</summary>
    private readonly Dictionary<string, Box> _boxes = new(StringComparer.Ordinal);
    /// <summary>이미 본 카드 · 예약 알림 · 방마다 이미 본 답의 끝. <see cref="LookAsync"/>만 쓴다.</summary>
    private readonly HashSet<string> _seenCards = new(StringComparer.Ordinal), _seenSchedules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _seenEnds = new(StringComparer.Ordinal);
    /// <summary>방마다 답이 끝난 뒤에도 백그라운드 작업이 돌던 것을 마지막으로 본 때. <see cref="LookAsync"/>만 쓴다.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastWork = new(StringComparer.Ordinal);
    /// <summary>이미 본 다시 빌드 결과. <see cref="LookAsync"/>만 쓴다.</summary>
    private DateTimeOffset? _seenRebuild;
    /// <summary>폰이 띄워 둔 방 화면 (화면마다 한 줄). 잠금 안에서.</summary>
    private readonly List<string> _watched = [];

    /// <summary>이만큼 그대로면 알린다 — PC에서 보고 있으면 그 안에 답하거나 읽음이 된다.</summary>
    internal TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>PC를 이만큼 안 만졌으면 자리에 없는 것으로 본다.</summary>
    internal static readonly TimeSpan Away = TimeSpan.FromMinutes(1);

    /// <summary>PC의 키보드 · 마우스를 안 만진 시간, 모르면 null (시험이 바꾼다).</summary>
    internal Func<TimeSpan?> PcIdle { get; set; } = IdleTime;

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

        var now = devices.Clock();
        var away = PcIdle() >= Away;
        var rooms = store.All().Where(r => r.DeletedAt is null && !r.Quick).ToList(); // 빠른 질문은 폰에서 열리지 않는다
        foreach (var room in rooms)
            try
            {
                foreach (var n in FindNews(room, now, away))
                    foreach (var push in on.Where(p => n.At >= p.Since && (n.Card is not null || p.Ends))) Keep(push, n);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning("폰 알림에서 방 {Room}을 보지 못했습니다: {Error}", room.Id, ex.Message); } // 다음 차례에 다시 본다
        var alerts = schedules.Alerts;
        _seenSchedules.IntersectWith(alerts.Select(a => a.Id));
        foreach (var a in alerts)
            if (now - a.At >= Wait && _seenSchedules.Add(a.Id))
                foreach (var push in on.Where(p => a.At >= p.Since)) Keep(push, new(a.RoomId, a.Title, a.At, a.At + EndLife, null) { Schedule = a.Id });
        if (rebuild.Result is { } done && done.At != _seenRebuild)
        {
            _seenRebuild = done.At;
            foreach (var push in on.Where(p => done.At >= p.Since)) Keep(push, new(null, done.Title, done.At, done.At + EndLife, null) { Rebuild = true });
        }
        _seenCards.IntersectWith(rooms.SelectMany(r => hub.CardsOf(r.Id)).Select(c => c.Id));
        await Task.WhenAll(on.Select(p => SignalAsync(p, ct)));
    }

    /// <summary>그 방에서 처음 알릴 것들.</summary>
    private IEnumerable<News> FindNews(Room room, DateTimeOffset now, bool away)
    {
        var wait = away && !IsWatched(room) ? TimeSpan.Zero : Wait;
        foreach (var card in hub.CardsOf(room.Id))
            if (now - card.At >= wait && _seenCards.Add(card.Id)) yield return new(room.Id, card.Question ? "질문" : "승인 요청", card.At, card.ExpiresAt, card.Id);
        if (room.Unattended) yield break; // 예약 작업의 끝은 알릴 것이 있을 때만 — ScheduleRunner.Alerts로 온다
        if (hub.RestingTasks(room.Id) > 0) _lastWork[room.Id] = now;
        if (hub.StateOf(room.Id) is not { Now: RoomNow.Idle, LastEnd: { Outcome: not TurnOutcome.Stopped } end }
            || _seenEnds.TryGetValue(room.Id, out var seen) && seen == end.At) yield break;
        var ok = end.Outcome == TurnOutcome.Ok;
        // 백그라운드 작업을 기다리느라 끝난 답은 작업이 끝나면 이어진다 — 이어지지 않으면 그때부터 세어 알린다
        var from = ok && _lastWork.TryGetValue(room.Id, out var work) && work > end.At ? work : end.At;
        if (now - from < Wait) yield break;
        var unread = IsUnread(room, end);
        _seenEnds[room.Id] = end.At;
        if (ok && room.Role == RoomRole.Sub) yield break; // 하위 방의 답은 총괄 방에 보고로 간다
        if (unread) yield return new(room.Id, ok ? "답 끝" : "실패", end.At, end.At + EndLife, null);
    }

    /// <summary>폰이 방 화면을 띄웠다 — 보고 있는 방의 카드로 바로 울리지 않게. 가리거나 닫으면 <see cref="Unwatch"/>.</summary>
    internal void Watch(string roomId)
    {
        lock (_lock) _watched.Add(roomId);
    }

    internal void Unwatch(string roomId)
    {
        lock (_lock) _watched.Remove(roomId);
    }

    /// <summary>폰에서 그 방의 카드를 보고 있는지 — 작업방의 카드는 프로젝트의 총괄 화면에도 뜬다.</summary>
    internal bool IsWatched(Room room)
    {
        var lead = room is { IsSub: true, Lead: { } id } && store.Get(id) is { ProjectOn: true } ? id : null;
        lock (_lock) return _watched.Contains(room.Id) || lead is not null && _watched.Contains(lead);
    }

    /// <summary>끝난 답을 아직 보지 않았는지. 실패는 글 없이 끝나기도 해서 읽을 줄이 없어도 알린다.</summary>
    private bool IsUnread(Room room, TurnEnd end) => end is { Outcome: TurnOutcome.Failed, Seen: false } || list.Summarize(room).Unread > 0;

    /// <summary>띄울 알림. 이제 알릴 것이 아니면 null — 신호가 가는 사이 답했거나 읽었다 · 기한이 지났다 · 답 끝은 받지 않기로 했다.</summary>
    private Notice? Show(RemoteDevices.PushTarget push, News n)
    {
        if (n.Until <= devices.Clock()) return null;
        if (n.Schedule is not null) return ShowSchedule(n, n.Schedule);
        if (n.Rebuild) return rebuild.Result?.At == n.At ? new(n.Kind, "rebuild", "/") : null;
        if (n.RoomId is null) return new(n.Kind, "hello", "/");
        if (store.Get(n.RoomId) is not { DeletedAt: null } room) return null;
        var waits = n.Card is not null ? hub.CardsOf(room.Id).Any(c => c.Id == n.Card)
            : push.Ends && hub.StateOf(room.Id).LastEnd is { } end && end.At == n.At && IsUnread(room, end);
        // 목록은 이름 없는 방에 첫 말을 보이지만, 알림은 로그인이 끝난 뒤에도 뜨므로 대화 글을 싣지 않는다
        return waits ? new($"{n.Kind} · {room.Title ?? transcripts.Read(room.SessionId)?.Title ?? "이름 없는 방"}", room.Id, "/Room/" + room.Id) : null;
    }

    /// <summary>예약 알림 — 제목은 사용자가 붙인 예약 이름까지만. PC에서 그 방을 읽었거나 이어받았거나 지웠으면 null.</summary>
    private Notice? ShowSchedule(News n, string id)
    {
        if (n.RoomId is null) return new(n.Kind, "schedule-" + id, "/?schedule=1"); // 방을 만들기 전에 못 끝냈다
        if (store.Get(n.RoomId) is not { DeletedAt: null, Unattended: true } room) return null;
        return room.ReadUpTo > 0 && list.Summarize(room).Unread == 0 ? null : new(n.Kind, room.Id, "/Room/" + room.Id);
    }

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
        kept = [.. kept.Where(n => Show(push, n) is not null)]; // 방 잠금을 쥐므로 이 잠금 밖에서
        var why = kept.Count == 0 ? null : await PostAsync(push, kept.Max(n => n.Until) - now, urgent: kept.Any(n => n.Card is not null || n.Rebuild), ct);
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
        ask.Headers.Add("Topic", "news"); // 꺼진 폰에 못 전한 신호는 마지막 것 하나만 남긴다
        string why;
        try
        {
            var code = await Send(ask, ct);
            if ((int)code is >= 200 and < 300) return null;
            why = $"푸시 서버가 {(int)code}로 답했어요";
            if (code is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                why = "이 브라우저의 알림 신청이 끝났어요";
                devices.EndPush(push.Hash); // 폰에서 알림을 껐거나 브라우저를 지웠다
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

    /// <summary>브라우저가 받아 갈 알림. 띄웠다고 알려 올 때(<see cref="Shown"/>)까지 갖고 있는다 — 막 깨어난 폰은 답을 받기 전에 끊기기도 한다.</summary>
    internal IReadOnlyList<Notice> Give(RemoteDevices.PushTarget push)
    {
        List<News> kept;
        lock (_lock)
        {
            if (!_boxes.TryGetValue(push.Hash, out var box)) return [];
            kept = box.Given = [.. box.Kept];
        }
        return [.. kept.Select(n => Show(push, n)).OfType<Notice>().Select(n => n with { Pc = devices.PcName })];
    }

    /// <summary>브라우저가 받아 간 것을 띄웠다 — 버린다.</summary>
    internal void Shown(RemoteDevices.PushTarget push)
    {
        lock (_lock)
            if (_boxes.TryGetValue(push.Hash, out var box)) box.Kept.RemoveAll(box.Given.Contains);
    }

    public static void Map(WebApplication app, RemoteGate? remote)
    {
        if (remote is null) return;
        var push = app.Services.GetRequiredService<RemotePush>();
        var devices = app.Services.GetRequiredService<RemoteDevices>();
        RemoteDevices.PushTarget? Mine(HttpContext ctx) => devices.ByPush(ctx.Request.Cookies[Cookie]);
        static IResult Refuse(string why, int code = StatusCodes.Status400BadRequest) => Results.Text(why, "text/plain; charset=utf-8", statusCode: code);
        static IResult NotMine() => Refuse("알림을 켠 브라우저가 아니에요.", StatusCodes.Status401Unauthorized);
        async ValueTask<object?> PhoneOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next) => remote.IsRemote(context.HttpContext) ? await next(context) : Results.NotFound();

        // 신호를 받은 폰이 부른다 — 지문 로그인이 끝난 뒤에도 오므로 알림 쿠키로만 가른다
        var notices = app.MapGroup("/remote/notices").AddEndpointFilter(PhoneOnly);
        notices.MapPost("", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Mine(ctx) is { } mine ? Results.Json(push.Give(mine)) : NotMine();
        });
        notices.MapPost("/shown", (HttpContext ctx) =>
        {
            if (Mine(ctx) is not { } mine) return NotMine();
            push.Shown(mine);
            return Results.NoContent();
        });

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
            if (body.Change && Mine(ctx) is null) return Refuse("알림이 꺼져 있어요. 받으려면 다시 켜 주세요."); // PC에서 끄기 전에 열어 둔 화면
            if (devices.SetPush(ctx.Request.Cookies[RemoteLogin.Cookie], body.Address!, body.Ends, ctx.Request.Cookies[Cookie], out var cookie, body.Name) is { } error) return Refuse(error);
            if (cookie is not null) ctx.Response.Cookies.Append(Cookie, cookie, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = CookieLife });
            return Results.NoContent();
        });
        // 켠 뒤 한 번 보내 본다 — 앞 답의 쿠키를 받은 다음이어야 폰이 제목을 읽는다
        group.MapPost("/check", async (HttpContext ctx) =>
        {
            if (Mine(ctx) is not { } mine) return Refuse("알림이 꺼져 있어요.");
            push.Keep(mine, new(null, "알림을 켰어요", devices.Clock(), devices.Clock() + TimeSpan.FromMinutes(5), null));
            if (await push.SignalAsync(mine, ctx.RequestAborted) is not { } why) return Results.NoContent();
            devices.EndPush(mine.Hash);
            return Refuse("알림을 켜지 못했어요. " + why);
        });
        group.MapPost("/off", (HttpContext ctx) =>
        {
            ctx.Response.Cookies.Delete(Cookie, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
            return Mine(ctx) is { } mine && devices.EndPush(mine.Hash) is { } error ? Refuse(error) : Results.NoContent();
        });
    }

    internal static TimeSpan? IdleTime()
    {
        var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(Math.Max(0, unchecked((int)(GetTickCount() - last.Tick)))) : null;
    }

    private struct LastInput
    {
        public uint Size;
        public uint Tick;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput last);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    /// <param name="RoomId">null이면 켠 뒤 보내 보는 알림이나 <see cref="Rebuild"/>.</param>
    /// <param name="Card">승인 · 질문 카드의 id, 답 끝이면 null.</param>
    private sealed record News(string? RoomId, string Kind, DateTimeOffset At, DateTimeOffset Until, string? Card)
    {
        /// <summary>예약 작업 알림의 id.</summary>
        public string? Schedule { get; init; }
        /// <summary>다시 빌드하고 켠 결과인지 — 누르고 기다리는 것이라 급한 신호로 보낸다.</summary>
        public bool Rebuild { get; init; }
    }

    private sealed class Box
    {
        /// <summary>브라우저가 아직 띄우지 않은 알림 · 그 가운데 마지막으로 준 것.</summary>
        public readonly List<News> Kept = [];
        public List<News> Given = [];
        /// <summary>보내야 할 신호가 있는지 · 못 보낸 횟수 · 다시 보낼 때.</summary>
        public bool Owed;
        public int Tries;
        public DateTimeOffset Next;
    }

    internal sealed record Notice(string Title, string Tag, string Url)
    {
        /// <summary>어느 PC의 알림인지 (제목 아래 줄).</summary>
        public string Pc { get; init; } = "";
    }

    /// <param name="Change">켜는 것이 아니라 받을 것만 바꾼다.</param>
    private sealed record Asked(string? Address, bool Ends, string? Name, bool Change);
}
