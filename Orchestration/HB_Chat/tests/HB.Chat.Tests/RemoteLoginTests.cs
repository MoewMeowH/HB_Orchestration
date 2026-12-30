using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using HB.Chat;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>폰 입구를 연 앱 + Tailscale Serve를 흉내 낸 https 창구 + 그 주소를 창구로 보내는 브라우저 (지문은 https에서만 된다).</summary>
public sealed class RemoteScreen : IAsyncLifetime
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private WebApplication? _serve;

    public RemoteApp Remote { get; } = new();
    public ChatBrowser Browser { get; private set; } = new();

    public async Task InitializeAsync()
    {
        if (AgentBrowser.FindInstalled() is null) return;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + RemoteApp.Host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(RemoteApp.Host);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(2));
        var cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null); // Windows의 TLS는 메모리에만 있는 열쇠를 받지 않는다

        var builder = WebApplication.CreateEmptyBuilder(new()); // 앱의 appsettings(받을 주소 목록)를 읽지 않게
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => { l.Protocols = HttpProtocols.Http1; l.UseHttps(cert); }));
        _serve = builder.Build();
        _serve.Run(Forward);
        await _serve.StartAsync();
        var spki = Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
        Browser = new() { Arguments = [$"--host-resolver-rules=MAP {RemoteApp.Host}:443 127.0.0.1:{new Uri(_serve.Urls.First()).Port}", "--ignore-certificate-errors-spki-list=" + spki] };
        await Browser.InitializeAsync();
    }

    private async Task Forward(HttpContext ctx)
    {
        using var ask = new HttpRequestMessage(new(ctx.Request.Method), $"http://127.0.0.1:{Remote.Port}{ctx.Request.Path}{ctx.Request.QueryString}");
        if (ctx.Request.ContentLength > 0) ask.Content = new StreamContent(ctx.Request.Body);
        foreach (var (name, values) in ctx.Request.Headers)
            if (name != "Connection" && !ask.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values)) ask.Content?.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
        ask.Headers.Add("X-Forwarded-Host", RemoteApp.Host);
        ask.Headers.Add("X-Forwarded-Proto", "https");
        ask.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        try
        {
            using var got = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
            ctx.Response.StatusCode = (int)got.StatusCode;
            foreach (var (name, values) in got.Headers.Concat(got.Content.Headers))
                if (name != "Transfer-Encoding") ctx.Response.Headers[name] = values.ToArray();
            await using var body = await got.Content.ReadAsStreamAsync(ctx.RequestAborted);
            var buffer = new byte[16384];
            for (int n; (n = await body.ReadAsync(buffer, ctx.RequestAborted)) > 0;)
            {
                await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n), ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            ctx.Abort(); // 앱이 끊으면 폰 쪽도 끊긴다
        }
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        if (_serve is not null) await _serve.DisposeAsync();
        _http.Dispose();
        Remote.Dispose();
    }
}

/// <summary>폰의 번호 등록 · 지문 화면과 PC 설정의 폰 절 — 브라우저의 가상 지문으로 끝까지.</summary>
public sealed class RemoteLoginTests(RemoteScreen screen) : IClassFixture<RemoteScreen>
{
    private const string Fingerprint = ".gate > .btn.primary";
    private RemoteDevices Devices => screen.Remote.Devices;

    private async Task<ChatPage> PhoneAsync(string path, string ready)
    {
        var phone = await screen.Browser.OpenAsync(new($"https://{RemoteApp.Host}{path}"), 384, 800, ready);
        await phone.FingerprintAsync();
        return phone;
    }

    private static async Task RegisterAsync(ChatPage phone, string code)
    {
        await phone.EvalAsync($$"""
            (() => {
              const box = document.querySelector("#gate-code");
              Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(box, {{JsonSerializer.Serialize(code)}});
              box.dispatchEvent(new Event("input", { bubbles: true }));
              box.form.requestSubmit();
            })()
            """);
    }

    private void RemoveAll()
    {
        foreach (var d in Devices.All()) Assert.Null(Devices.Remove(d.Id));
    }

    [ReactFact]
    public async Task Phone_RegistersWithCode_UntilPcCutsIt()
    {
        RemoveAll();
        await using var pc = await screen.Browser.OpenAsync(screen.Remote.App.NewUrl("/Settings#phone"), 1100, 800, "#phone .btn");
        await pc.EvalAsync("document.querySelector('#phone .btn').click()");
        await pc.WaitForAsync("document.querySelector('#phone .pair-code')", "등록 번호");
        var code = await pc.EvalAsync<string>("document.querySelector('#phone .pair-code').textContent");
        Assert.Matches("^[0-9]{4} [0-9]{4}$", code);

        await using var phone = await PhoneAsync("/", "#gate-code");
        Assert.False(await phone.EvalAsync<bool>($"!!document.querySelector('{Fingerprint}')")); // 등록한 기기가 없으면 번호 칸만
        await RegisterAsync(phone, code == "0000 0000" ? "1111 1111" : "0000 0000");
        await phone.WaitForAsync("document.querySelector('.gate .error-line')?.textContent.includes('4번 더')", "틀린 번호의 까닭");
        await RegisterAsync(phone, code);
        await phone.WaitForAsync("document.querySelector('.app .sidebar') && !document.querySelector('.gate')", "등록하면 바로 들어옴");
        await phone.EvalAsync("location.reload()");
        await phone.WaitForAsync("document.readyState === 'complete' && document.querySelector('.app .sidebar')", "새로 고쳐도 그대로");

        await pc.WaitForAsync("document.querySelector('#phone [data-device] .badge') && !document.querySelector('#phone .pair-code')", "PC 목록에 기기가 뜨고 번호는 사라짐");
        Assert.Equal("Windows", Assert.Single(Devices.All()).Name);
        await pc.EvalAsync("window.confirm = () => true");
        await pc.EvalAsync("document.querySelector('#phone [data-device] .btn.danger').click()");
        await phone.WaitForAsync("document.querySelector('#gate-code') && !document.querySelector('.app')", "끊으면 폰이 저절로 지문 화면으로");
        await pc.WaitForAsync("!document.querySelector('#phone [data-device]')", "PC 목록에서 빠짐");
        pc.AssertNoErrors();
    }

    [ReactFact]
    public async Task Phone_LoginEnds_FingerprintReturnsToTheSameRoom()
    {
        RemoveAll();
        var room = screen.Remote.App.Room("폰에서 보던 방", ChatApp.User("질문", 0), ChatApp.Conductor("답", 1));
        Assert.Null(Devices.NewCode());
        await using var phone = await PhoneAsync($"/Room/{room.Id}", "#gate-code");
        var life = Devices.LoginLife;
        try
        {
            Devices.LoginLife = TimeSpan.FromSeconds(6);
            await RegisterAsync(phone, Devices.Code!.Digits);
            await phone.WaitForAsync("document.querySelector('.app .composer textarea')", "들어옴");
            await phone.EvalAsync("""
                (() => {
                  const box = document.querySelector(".composer textarea");
                  Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value").set.call(box, "쓰던 글");
                  box.dispatchEvent(new Event("input", { bubbles: true }));
                })()
                """);
            await phone.WaitForAsync($"document.querySelector('{Fingerprint}')", "시간이 다 되면 지문 화면");
        }
        finally { Devices.LoginLife = life; }

        await phone.FingerprintPassesAsync(false);
        await phone.EvalAsync($"document.querySelector('{Fingerprint}').click()");
        await phone.WaitForAsync("document.querySelector('.gate .error-line')?.textContent.includes('다시 눌러')", "지문이 틀림");
        await phone.FingerprintPassesAsync(true);
        Assert.Null(Devices.NewCode());
        await RegisterAsync(phone, Devices.Code!.Digits);
        await phone.WaitForAsync("document.querySelector('.gate .error-line')?.textContent.includes('이미 등록')", "등록한 기기에서 또 등록");
        await phone.EvalAsync($"document.querySelector('{Fingerprint}').click()");
        await phone.WaitForAsync("document.querySelector('.composer textarea')?.value === '쓰던 글'", "보던 방으로 돌아오고 쓰던 글이 남음");
        Assert.Equal($"/Room/{room.Id}", await phone.EvalAsync<string>("location.pathname"));

        Assert.Single(Devices.All());
    }

    /// <summary>PC 설정에서 붙인 이름이 폰의 지문 화면 · 방 목록에 보인다. PC 화면은 그대로다.</summary>
    [ReactFact]
    public async Task PcName_ShowsOnPhoneOnly()
    {
        const string Name = "회<사\"&' 가나다라마"; // 가장 긴 이름
        static async Task Shot(ChatPage page, string name)
        {
            if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name + ".png"));
        }
        RemoveAll();
        Assert.Null(Devices.NewCode());
        await using var pc = await screen.Browser.OpenAsync(screen.Remote.App.NewUrl("/Settings#phone"), 1100, 800, "#pc-name");
        Assert.Equal("pc", await pc.EvalAsync<string>("document.querySelector('#pc-name').value"));
        try
        {
            await pc.EvalAsync("document.querySelector('#pc-name').form.requestSubmit()"); // 고치지 않고 Enter — 기본 이름이 정한 이름으로 굳지 않는다
            await ReactScreenTests.TypeAsync(pc, "#pc-name", Name);
            await pc.EvalAsync("document.querySelector('#pc-name').form.requestSubmit()");
            await pc.WaitForAsync($"document.querySelector('#phone').textContent.includes('이 PC의 이름을 바꿨어요') && !document.querySelector('#pc-name ~ .btn')", "저장함");
            Assert.Equal(Name, Devices.PcName);
            await Shot(pc, "pc-name-settings");

            await using var phone = await PhoneAsync("/", "#gate-code");
            Assert.Equal("HB Chat · " + Name, await phone.EvalAsync<string>("document.querySelector('.gate h1').textContent"));
            Assert.Equal("HB Chat · " + Name, await phone.EvalAsync<string>("document.title"));
            await Shot(phone, "pc-name-gate");
            await RegisterAsync(phone, Devices.Code!.Digits);
            await phone.WaitForAsync("document.querySelector('.brand')", "방 목록");
            Assert.Equal("HB Chat · " + Name, await phone.EvalAsync<string>("document.querySelector('.brand').textContent"));
            Assert.Equal("방 목록 · HB Chat · " + Name, await phone.EvalAsync<string>("document.title"));
            Assert.True(await phone.EvalAsync<bool>("(h => h.scrollWidth <= h.clientWidth && h.querySelector('.new-room').getBoundingClientRect().height < 40)(document.querySelector('.side-head'))")); // 긴 이름이 '새 방' 단추를 밀어내지 않는다
            await Shot(phone, "pc-name-list");
            phone.AssertNoErrors();

            await ReactScreenTests.TypeAsync(pc, "#pc-name", "");
            await pc.EvalAsync("document.querySelector('#pc-name').form.requestSubmit()");
            await pc.WaitForAsync("document.querySelector('#pc-name').value === 'pc'", "비우면 폰 주소의 앞부분");
            await using var home = await screen.Browser.OpenAsync(screen.Remote.App.NewUrl("/"), 1100, 800, ".brand");
            Assert.Equal("HB Chat", await home.EvalAsync<string>("document.querySelector('.brand').textContent"));
        }
        finally { Assert.Null(Devices.NamePc(null)); }
        pc.AssertNoErrors();
    }

    /// <summary>폰이 PC에 닿지 않는 동안에도 시간이 다 되면 닫히고, 들어온 것을 확인하지 못했으면 까닭을 보인다.</summary>
    [ReactFact]
    public async Task Phone_Unreachable_StillLocksAndTellsWhy()
    {
        const string Again = ".gate > .error-line + .btn";
        const string Unreachable = "document.querySelector('.gate .error-line')?.textContent.includes('닿지 못했어요')";
        RemoveAll();
        Assert.Null(Devices.NewCode());
        await using var phone = await PhoneAsync("/", "#gate-code");
        var life = Devices.LoginLife;
        try
        {
            Devices.LoginLife = TimeSpan.FromSeconds(4);
            await RegisterAsync(phone, Devices.Code!.Digits);
            await phone.WaitForAsync("document.querySelector('.app .sidebar')", "들어옴");
            await phone.EvalAsync("window.realFetch = window.fetch; window.fetch = () => Promise.reject(new TypeError('offline'))");
            await phone.WaitForAsync($"document.querySelector('{Fingerprint}') && !document.querySelector('.app')", "물어보지 못해도 시간이 다 되면 닫힘");
        }
        finally { Devices.LoginLife = life; }
        await phone.EvalAsync($"document.querySelector('{Fingerprint}').click()");
        await phone.WaitForAsync(Unreachable, "닿지 못한 까닭");

        // 지문은 됐는데 들어왔는지 묻는 것만 실패
        await phone.EvalAsync("window.fetch = (u, o) => String(u).startsWith('/remote/state') ? Promise.reject(new TypeError('offline')) : window.realFetch(u, o)");
        await phone.EvalAsync($"document.querySelector('{Fingerprint}').click()");
        await phone.WaitForAsync($"document.querySelector('{Again}') && {Unreachable}", "들어왔는지 묻지 못한 까닭과 다시 단추");
        await phone.EvalAsync($"window.fetch = window.realFetch; document.querySelector('{Again}').click()");
        await phone.WaitForAsync("document.querySelector('.app .sidebar')", "다시 물으면 들어와 있다");

        // 겹쳐 물었을 때 늦게 온 앞 답은 버린다
        await phone.EvalAsync("""
            (() => {
              let n = 0;
              window.fetch = (u, o) => !String(u).startsWith("/remote/state") || ++n > 1 ? window.realFetch(u, o)
                : new Promise((done) => setTimeout(() => { done(Response.json({ leftMs: 0, hasDevices: true })); setTimeout(() => { window.lateAnswered = true; }, 200); }, 800));
              dispatchEvent(new Event("hbchat-login-needed"));
              dispatchEvent(new Event("hbchat-login-needed"));
            })()
            """);
        await phone.WaitForAsync("window.lateAnswered", "늦은 답이 옴");
        Assert.False(await phone.EvalAsync<bool>("!!document.querySelector('.gate')"));
    }

    /// <summary>폰에서 알림을 켜고, 신호가 오면 PC에서 받은 제목이 뜬다. 푸시 회사에 신청하는 것만 가짜다.</summary>
    [ReactFact]
    public async Task Phone_TurnsNoticesOn_AndSeesWhatWaits()
    {
        const string Origin = "https://" + RemoteApp.Host;
        const string Button = ".side-foot > .btn", Label = ".side-foot > .menu > .btn";
        RemoveAll();
        Assert.Null(Devices.NewCode());
        var push = screen.Remote.App.Services.GetRequiredService<RemotePush>();
        using var signals = new SemaphoreSlim(0);
        push.Send = (_, _) => { signals.Release(); return Task.FromResult(HttpStatusCode.Created); };
        push.Wait = TimeSpan.Zero;

        await using var phone = await PhoneAsync("/", "#gate-code");
        Assert.True(await phone.EvalAsync<bool>("!!document.querySelector('link[rel=manifest]')"));
        await phone.AllowNoticesAsync(Origin);
        await RegisterAsync(phone, Devices.Code!.Digits);
        await phone.WaitForAsync($"document.querySelector('{Button}')?.textContent === '알림 켜기'", "알림 켜기 단추");
        await phone.EvalAsync("""
            (() => {
              let one = null;
              PushManager.prototype.getSubscription = async () => one;
              PushManager.prototype.subscribe = async (options) => { window.asked = options; return one = { endpoint: "https://fcm.googleapis.com/fcm/send/test", unsubscribe: async () => { one = null; return true; } }; };
            })()
            """);
        await phone.EvalAsync($"document.querySelector('{Button}').click()");
        await phone.WaitForAsync($"document.querySelector('{Label}')?.textContent === '알림 켬'", "켜짐");
        Assert.True(await phone.EvalAsync<bool>("window.asked.userVisibleOnly && window.asked.applicationServerKey.length === 87"));
        Assert.True(await signals.WaitAsync(0)); // 켠 뒤 한 번 보내 본다
        await phone.PushAsync(Origin);
        await NoticeAsync(phone, "알림을 켰어요");
        Assert.Equal("pc", await phone.EvalAsync<string>("navigator.serviceWorker.getRegistration().then((r) => r.getNotifications()).then((all) => all[0].body)")); // 어느 PC인지

        var hub = screen.Remote.App.Services.GetRequiredService<RoomHub>();
        var room = screen.Remote.App.Store.Create("ws", PermissionLevel.Command, "opus", "기다리는 방");
        hub.Send(room.Id, "approve please");
        Assert.True(await signals.WaitAsync(ChatPage.TurnWait));
        await phone.PushAsync(Origin, times: 4); // 꺼져 있던 폰에 몰려온 신호 — 뒤의 것은 새로 띄울 것이 없다
        await NoticeAsync(phone, "승인 요청 · 기다리는 방");
        await Task.Delay(1000);
        Assert.DoesNotContain("그 사이", await ShownAsync(phone));
        await phone.EvalAsync($"navigator.serviceWorker.dispatchEvent(new MessageEvent('message', {{ data: '/Room/{room.Id}' }}))"); // 알림을 누르면 서비스 워커가 보내는 것
        await phone.WaitForAsync("location.pathname.startsWith('/Room/') && document.querySelector('.approve-card')", "누르면 그 방의 카드");
        hub.Stop(room.Id);

        await phone.EvalAsync("history.back()");
        await phone.WaitForAsync($"document.querySelector('{Label}')", "방 목록");
        await phone.EvalAsync($"document.querySelector('{Label}').click()");
        await phone.WaitForAsync("document.querySelector('.side-foot .menu-items')", "고르기");
        await phone.EvalAsync("[...document.querySelectorAll('.side-foot .menu-items button')].find((b) => b.textContent === '승인 · 질문만 받기').click()");
        await phone.WaitForAsync($"document.querySelector('{Label}')?.textContent.includes('질문만')", "답 끝은 받지 않음");
        Assert.False(Assert.Single(Devices.Pushes()).Ends);
        await phone.EvalAsync($"document.querySelector('{Label}').click()");
        await phone.WaitForAsync("document.querySelector('.side-foot .menu-items')", "고르기");
        await phone.EvalAsync("[...document.querySelectorAll('.side-foot .menu-items button')].find((b) => b.textContent === '알림 끄기').click()");
        await phone.WaitForAsync($"document.querySelector('{Button}')?.textContent === '알림 켜기'", "꺼짐");
        Assert.Empty(Devices.Pushes());
        phone.AssertNoErrors();
        await phone.PushAsync(Origin); // 끈 뒤 늦게 온 신호 — PC가 제목을 주지 않는다
        await NoticeAsync(phone, "이 기기의 알림이 꺼졌어요");

        // PC의 기기 목록에서 끄기 — 로그인은 그대로
        await phone.EvalAsync($"document.querySelector('{Button}').click()");
        await phone.WaitForAsync($"document.querySelector('{Label}')?.textContent === '알림 켬'", "다시 켜짐");
        await using var pc = await screen.Browser.OpenAsync(screen.Remote.App.NewUrl("/Settings#phone"), 1100, 800, "#phone .push-to .btn");
        Assert.StartsWith("알림 켬 · Windows · ", await pc.EvalAsync<string>("document.querySelector('#phone .push-to .note').textContent"));
        await pc.EvalAsync("document.querySelector('#phone .push-to .btn').click()");
        await pc.WaitForAsync("document.querySelector('#phone [data-device]') && !document.querySelector('#phone .push-to')", "알림 줄만 빠짐");
        Assert.Empty(Devices.Pushes());
        pc.AssertNoErrors();
        await phone.EvalAsync($"document.querySelector('{Label}').click()"); // 끄기 전에 열어 둔 화면
        await phone.WaitForAsync("document.querySelector('.side-foot .menu-items')", "고르기");
        await phone.EvalAsync("[...document.querySelectorAll('.side-foot .menu-items button')].find((b) => b.textContent === '승인 · 질문만 받기').click()");
        await phone.WaitForAsync($"document.querySelector('{Button}')?.textContent === '알림 켜기' && document.querySelector('.side-foot > .error-line')?.textContent.includes('알림이 꺼져 있어요')", "들어와 있고 알림은 꺼진 채");
        Assert.Empty(Devices.Pushes());
    }

    /// <summary>이 제목의 알림이 떠 있을 때까지.</summary>
    private static async Task NoticeAsync(ChatPage phone, string title)
    {
        var shown = "";
        for (var until = DateTime.UtcNow.AddSeconds(30); !shown.Split('|').Contains(title); await Task.Delay(50))
        {
            Assert.True(DateTime.UtcNow < until, $"\"{title}\" 알림이 뜨지 않음. 떠 있는 것: {shown}");
            shown = await ShownAsync(phone);
        }
    }

    /// <summary>떠 있는 알림의 제목들.</summary>
    private static Task<string> ShownAsync(ChatPage phone) =>
        phone.EvalAsync<string>("navigator.serviceWorker.getRegistration().then((r) => r.getNotifications()).then((all) => all.map((n) => n.title).join('|'))");
}
