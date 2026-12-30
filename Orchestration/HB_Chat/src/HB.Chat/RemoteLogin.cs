using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace HB.Chat;

/// <summary>
/// 폰 기기의 등록 · 지문 로그인 주소 (/remote/*, 폰 입구로만). 지문 확인은 닷넷에 든 패스키 기능이 하고, 기기 · 로그인은 <see cref="RemoteDevices"/>가 갖는다.
/// 주인은 한 사람이라 사용자 계정은 하나로 고정한다.
/// </summary>
public static class RemoteLogin
{
    /// <summary>__Host- = https · 이 주소에서만 심을 수 있다 (브라우저 규칙).</summary>
    internal const string Cookie = "__Host-hbchat-login";
    private const string OwnerId = "owner";
    /// <summary>지문 창을 띄워 두고 기다리는 시간 (패스키 기본값과 같다).</summary>
    private static readonly TimeSpan WaitLife = TimeSpan.FromMinutes(5);
    /// <summary>띄워 두는 지문 창 수 — 넘으면 오래된 것부터 버린다.</summary>
    internal const int MaxWaiting = 50;

    public static void AddRemoteLogin(this IServiceCollection services, RemoteGate? remote)
    {
        services.AddSingleton(sp => new RemoteDevices(Path.Combine(sp.GetRequiredService<IOptions<ChatOptions>>().Value.DataFolder, "remote-devices.json"), defaultPcName: remote?.Address.Host.Split('.')[0] ?? ""));
        if (remote is null) return;
        services.AddSingleton<RemotePush>();
        services.AddHostedService(sp => sp.GetRequiredService<RemotePush>());
        services.AddIdentityCore<Owner>().AddUserStore<OwnerStore>();
        services.AddScoped<IPasskeyHandler<Owner>, PasskeyHandler<Owner>>();
        var origin = remote.Address.GetLeftPart(UriPartial.Authority);
        services.Configure<IdentityPasskeyOptions>(o =>
        {
            o.ServerDomain = remote.Address.Host;
            o.UserVerificationRequirement = "required"; // 지문 · 얼굴 · 잠금 번호를 꼭 받는다
            o.AuthenticatorAttachment = "platform"; // 등록은 그 기기에 든 열쇠만 (USB 열쇠 · 다른 폰 X). 들어올 때는 DeviceKey.Open의 transports가 정한다
            o.ResidentKeyRequirement = "preferred";
            o.AuthenticatorTimeout = WaitLife;
            o.ValidateOrigin = c => ValueTask.FromResult(!c.CrossOrigin && c.Origin == origin);
        });
    }

    public static void MapRemoteLogin(this WebApplication app, RemoteGate? remote)
    {
        if (remote is null) return;
        var devices = app.Services.GetRequiredService<RemoteDevices>();
        var waiting = new ConcurrentDictionary<string, Waiting>(); // 띄운 지문 창 — 한 번 쓰면 지운다
        var group = app.MapGroup("/remote").AddEndpointFilter(async (context, next) => remote.IsRemote(context.HttpContext) ? await next(context) : Results.NotFound());

        IResult Ask(string? state, string options, string? ticket)
        {
            var now = devices.Clock();
            foreach (var (old, w) in waiting) if (w.Until <= now) waiting.TryRemove(old, out _);
            if (waiting.Count >= MaxWaiting) waiting.TryRemove(waiting.MinBy(w => w.Value.Until).Key, out _);
            var id = RemoteDevices.Secret();
            waiting[id] = new(state!, ticket, now + WaitLife);
            return Results.Json(new { id, options = JsonSerializer.Deserialize<JsonElement>(options) });
        }
        Waiting? Take(string? id) => id is not null && waiting.TryRemove(id, out var w) && w.Until > devices.Clock() ? w : null;
        IResult Enter(HttpContext ctx, string? error, string? cookie)
        {
            if (error is not null) return Refuse(error);
            ctx.Response.Cookies.Append(Cookie, cookie!, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = devices.LoginLife });
            return Results.NoContent();
        }
        IResult NotVerified(PasskeyException why)
        {
            app.Logger.LogWarning("폰의 지문 확인을 받지 않았습니다: {Reason}", why.Message);
            return Refuse("지문을 확인하지 못했어요. 다시 해 주세요.");
        }

        group.MapGet("/state", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { leftMs = (long)devices.Left(ctx.Request.Cookies[Cookie]).TotalMilliseconds, hasDevices = devices.All().Count > 0 });
        });
        group.MapPost("/register", async (Typed body, HttpContext ctx, IPasskeyHandler<Owner> passkeys) =>
        {
            if (devices.CheckCode(body.Code, out var ticket) is { } wrong) return Refuse(wrong);
            var made = await passkeys.MakeCreationOptionsAsync(new() { Id = OwnerId, Name = "HB Chat", DisplayName = "HB Chat" }, ctx);
            return Ask(made.AttestationState, made.CreationOptionsJson, ticket);
        });
        group.MapPost("/register/finish", async (Finished body, HttpContext ctx, IPasskeyHandler<Owner> passkeys) =>
        {
            if (Take(body.Id) is not { Ticket: { } ticket } asked) return Refuse(TooLate);
            var done = await passkeys.PerformAttestationAsync(new() { HttpContext = ctx, CredentialJson = body.Credential, AttestationState = asked.State });
            if (!done.Succeeded) return NotVerified(done.Failure);
            return Enter(ctx, devices.Register(ticket, body.Name, done.Passkey, out var cookie), cookie);
        });
        group.MapPost("/login", async (HttpContext ctx, IPasskeyHandler<Owner> passkeys) =>
        {
            if (devices.All().Count == 0) return Refuse("등록한 기기가 없어요. PC에서 번호를 만들어 이 기기를 등록해 주세요.");
            var made = await passkeys.MakeRequestOptionsAsync(Owner.One, ctx);
            return Ask(made.AssertionState, made.RequestOptionsJson, null);
        });
        group.MapPost("/login/finish", async (Finished body, HttpContext ctx, IPasskeyHandler<Owner> passkeys) =>
        {
            if (Take(body.Id) is not { Ticket: null } asked) return Refuse(TooLate);
            var done = await passkeys.PerformAssertionAsync(new() { HttpContext = ctx, CredentialJson = body.Credential, AssertionState = asked.State });
            if (!done.Succeeded) return NotVerified(done.Failure);
            return Enter(ctx, devices.LogIn(done.Passkey, out var cookie), cookie);
        });
    }

    private const string TooLate = "지문을 기다리던 시간이 지났어요. 다시 해 주세요.";

    private static IResult Refuse(string why) => Results.Text(why, "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);

    /// <param name="Ticket">등록이면 번호의 표, 로그인이면 null.</param>
    private sealed record Waiting(string State, string? Ticket, DateTimeOffset Until);

    private sealed record Typed(string? Code);

    private sealed record Finished(string? Id, string Credential, string? Name);

    private sealed class Owner
    {
        public static readonly Owner One = new();
    }

    /// <summary>패스키 기능이 읽는 자리 — 쓰기는 <see cref="RemoteDevices"/>가 번호 · 로그인과 같이 한다.</summary>
    private sealed class OwnerStore(RemoteDevices devices) : IUserPasskeyStore<Owner>
    {
        public Task<string> GetUserIdAsync(Owner user, CancellationToken ct) => Task.FromResult(OwnerId);
        public Task<string?> GetUserNameAsync(Owner user, CancellationToken ct) => Task.FromResult<string?>(OwnerId);
        public Task<string?> GetNormalizedUserNameAsync(Owner user, CancellationToken ct) => Task.FromResult<string?>(OwnerId);
        public Task<Owner?> FindByIdAsync(string id, CancellationToken ct) => Task.FromResult(id == OwnerId ? Owner.One : null);
        public Task<Owner?> FindByNameAsync(string name, CancellationToken ct) => FindByIdAsync(name, ct);
        public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(Owner user, CancellationToken ct) => Task.FromResult(devices.Keys());
        public Task<UserPasskeyInfo?> FindPasskeyAsync(Owner user, byte[] id, CancellationToken ct) => Task.FromResult(devices.Keys().FirstOrDefault(k => k.CredentialId.AsSpan().SequenceEqual(id)));
        public async Task<Owner?> FindByPasskeyIdAsync(byte[] id, CancellationToken ct) => await FindPasskeyAsync(Owner.One, id, ct) is null ? null : Owner.One;
        public Task AddOrUpdatePasskeyAsync(Owner user, UserPasskeyInfo key, CancellationToken ct) => throw new NotSupportedException();
        public Task RemovePasskeyAsync(Owner user, byte[] id, CancellationToken ct) => throw new NotSupportedException();
        public Task SetUserNameAsync(Owner user, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task SetNormalizedUserNameAsync(Owner user, string? name, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> CreateAsync(Owner user, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> UpdateAsync(Owner user, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(Owner user, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
