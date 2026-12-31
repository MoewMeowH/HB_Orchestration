using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>폰 입구를 연 시험 앱. 요청은 Tailscale Serve가 넘겨주는 모양으로 만든다 (http로 오고, Host는 폰 주소, 계정 머리글이 붙음).</summary>
public sealed class RemoteApp : IDisposable
{
    public const string Host = "pc.tail1234.ts.net";
    public const string Login = "me@example.com";

    public RemoteApp() : this(null) { }

    /// <param name="prepare">앱이 켜지기 전의 데이터 폴더를 채운다.</param>
    internal RemoteApp(Action<string>? prepare)
    {
        Port = FreePort();
        App = Start(prepare, Port, ("Chat:RebuildSignal", RebuildSignal));
        Cookie = SignIn();
    }

    public int Port { get; }
    public ChatApp App { get; }
    /// <summary>데스크톱 앱이 띄운 서버로 — "다시 빌드하고 켜기"가 울리는 신호.</summary>
    internal string RebuildSignal { get; } = FakeDesktop.NewSignal();
    /// <summary>등록하고 들어온 기기의 Cookie 머리글.</summary>
    public string Cookie { get; }

    internal RemoteDevices Devices => App.Services.GetRequiredService<RemoteDevices>();

    internal string SignIn() => $"{RemoteLogin.Cookie}={RemoteDevicesTests.Add(Devices, (byte)(Devices.All().Count + 1))}";

    internal static ChatApp Start(int port, params (string Key, string Value)[] settings) => Start(null, port, settings);

    private static ChatApp Start(Action<string>? prepare, int port, params (string Key, string Value)[] settings) =>
        new(prepare, [("Chat:Remote:Port", port.ToString()), ("Chat:Remote:Address", $"https://{Host}"), ("Chat:Remote:Login", Login), .. settings]);

    /// <summary>비어 있는 포트. Windows가 연결마다 나눠 주는 범위(49152~) 밖에서 고른다 — 안이면 앱이 열기 전에 다른 시험의 연결이 가져갈 수 있다.</summary>
    internal static int FreePort()
    {
        while (true)
        {
            using var probe = new TcpListener(IPAddress.Loopback, Random.Shared.Next(20000, 40000));
            try { probe.Start(); }
            catch (SocketException) { continue; }
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
    }

    public void Dispose() => App.Dispose();
}

public sealed class RemoteGateTests(RemoteApp remote) : IClassFixture<RemoteApp>, IDisposable
{
    /// <summary>폰에서 막기로 정한 처리기 ("페이지 메서드 이름"). 여는 것은 RemoteGate.OpenHandlers에 있다. 설정 · 놀이방은 페이지째 막는다.</summary>
    private static readonly string[] Blocked =
    [
        "/Index Get QuickFoldersJson", "/Index Get SubPickJson", "/Index Get TrashJson",
        "/Index Post DeleteTrash", "/Index Post DismissWorktreeNotice", "/Index Post Project", "/Index Post Quick", "/Index Post Restore",
        "/Room Get AnswerChangesJson", "/Room Get AnswerDiffJson", "/Room Get AttachedJson", "/Room Get BrowserPick", "/Room Get Terminal", "/Room Get Modes", "/Room Get Export", "/Room Get WorkFoldersJson",
        "/Room Post AskRunMode", "/Room Post Chrome", "/Room Post DiffComment", "/Room Post DiffCommentDelete",
        "/Room Post Fork", "/Room Post Launch", "/Room Post McpProbe", "/Room Post McpToggle", "/Room Post ModeRequest", "/Room Post NewSession",
        "/Room Post Peers", "/Room Post Project", "/Room Post QuickDelete", "/Room Post QuickKeep", "/Room Post Redo", "/Room Post Restore", "/Room Post Rnd",
        "/Room Post Shell", "/Room Post ShellStop", "/Room Post SideAsk", "/Room Post SideAskClose", "/Room Post SideAskStop", "/Room Post SlashSetting", "/Room Post StickerPack", "/Room Post SubLink", "/Room Post SubNew",
        "/Room Post SubReports", "/Room Post SubUnlink", "/Room Post SubWake", "/Room Post TerminalClose", "/Room Post TerminalInput",
        "/Room Post TerminalOpen", "/Room Post TerminalResize", "/Room Post TerminalStop", "/Room Post Trash",
        "/Room Post Undo", "/Room Post UndoPreview", "/Room Post Unity", "/Room Post UnityDismiss", "/Room Post UnityFix",
        "/Room Post UnityRecheck",
        "/Runs Post Launch",
    ];
    private static readonly string[] BlockedPages = ["/Settings", "/House"];

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });

    public void Dispose() => _http.Dispose();

    private ChatApp App => remote.App;

    /// <summary>폰에서 온 요청 (login · host를 바꿔 틀린 요청을 만든다. cookie가 비면 지문으로 들어오지 않은 것).</summary>
    private async Task<(HttpStatusCode Code, string Text)> Phone(string url, HttpMethod? method = null, string? login = RemoteApp.Login,
        string host = RemoteApp.Host, string origin = "https://" + RemoteApp.Host, string? token = null, string? cookie = null, params (string Key, string Value)[] form)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, $"http://127.0.0.1:{remote.Port}{url}");
        req.Headers.Host = host;
        if (login is not null) req.Headers.Add(RemoteGate.LoginHeader, login);
        if (cookie != "") req.Headers.Add("Cookie", cookie ?? remote.Cookie);
        if (method == HttpMethod.Post)
        {
            req.Headers.Add("Origin", origin);
            req.Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token ?? ""), .. form.Select(f => KeyValuePair.Create(f.Key, f.Value))]);
        }
        using var res = await _http.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    private async Task<string> PhoneToken() => (string)JsonNode.Parse((await Phone("/v2/token")).Text)!["token"]!;

    [Fact]
    public async Task Phone_ReadsAndPostsOpenFeatures()
    {
        var room = App.Room("폰", ChatApp.User("안녕", 1), ChatApp.Conductor("반가워요", 2));
        foreach (var url in new[] { "/chat.util.js", "/api/appearance", "/api/rooms", "/?handler=SideJson", "/?handler=SearchJson&q=x",
                     $"/Room/{room.Id}?handler=ChatJson", $"/Room/{room.Id}?handler=InfoJson" })
        {
            var (code, text) = await Phone(url);
            Assert.True(code == HttpStatusCode.OK, $"{url}: {code} {text}");
        }
        // 화면을 빌드하지 않은 곳에서는 503 안내가 온다 — 문지기를 지난 것만 본다
        foreach (var url in new[] { "/", "/Room/" + room.Id }) Assert.NotEqual(HttpStatusCode.Forbidden, (await Phone(url)).Code);

        var (posted, why) = await Phone($"/Room/{room.Id}?handler=LiveHtml", HttpMethod.Post, token: await PhoneToken(), form: [("text", "**둘"), ("open", "true")]);
        Assert.True(posted == HttpStatusCode.OK, why);
        Assert.Contains("<strong>둘</strong>", (string)JsonNode.Parse(why)!["tail"]!);
    }

    [Fact]
    public async Task Phone_MakesRoom_AndChangesIt()
    {
        var token = await PhoneToken();
        async Task<string> Done(string url, params (string, string)[] form)
        {
            var (code, text) = await Phone(url, HttpMethod.Post, token: token, form: form);
            Assert.True(code == HttpStatusCode.OK, $"{url}: {code} {text}");
            return text;
        }
        Assert.Equal(HttpStatusCode.OK, (await Phone("/?handler=HomeJson")).Code);
        var made = await Done("/?handler=Create", ("workspace", "ws"), ("level", "Command"), ("model", "opus"), ("title", "폰에서 만든 방"));
        var room = Assert.Single(App.Store.All(), r => r.Title == "폰에서 만든 방");
        Assert.Contains(room.Id, made);
        var at = $"/Room/{room.Id}?handler=";
        await Done(at + "Rename", ("title", "바꾼 이름"));
        await Done(at + "Pin", ("on", "true"));
        await Done(at + "PlanNext", ("on", "true"));
        await Done(at + "EndRest");
        await Done(at + "Settings", ("model", "sonnet"), ("effort", "high"), ("level", "Read"), ("expectedLevel", "Command"));
        room = App.Store.Get(room.Id)!;
        Assert.Equal(("바꾼 이름", true, "sonnet", "high", PermissionLevel.Read), (room.Title, room.Pinned, room.Model, room.Effort, room.Level));
    }

    [Fact]
    public async Task Phone_ReceivesLiveEvents()
    {
        var room = App.Room("폰 신호", ChatApp.User("안녕", 1));
        foreach (var url in new[] { "/events", "/events/" + room.Id })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{remote.Port}{url}");
            req.Headers.Host = RemoteApp.Host;
            req.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
            req.Headers.Add("Cookie", remote.Cookie);
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal((HttpStatusCode.OK, "text/event-stream"), (res.StatusCode, res.Content.Headers.ContentType?.MediaType));
        }
    }

    /// <summary>터미널은 폰에서 막은 기능이다 — 실시간 신호로도 목록 · 출력이 가지 않는다.</summary>
    [Fact]
    public async Task Phone_LiveEvents_LeaveOutTerminals()
    {
        var room = App.Room("폰 터미널", ChatApp.User("안녕", 1));
        var terminals = App.Services.GetRequiredService<Terminals>();
        Assert.Null(terminals.Start(room.Id, "before", "echo before", App.Dir, out _));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var phone = await Listen($"http://127.0.0.1:{remote.Port}/events/{room.Id}", RemoteApp.Host, limit.Token);
        using var pc = await Listen($"{App.BaseAddress}events/{room.Id}", null, limit.Token);
        Assert.Null(terminals.Start(room.Id, "after", "echo after", App.Dir, out _));

        var onPc = await ReadUntil(pc, "term-out", limit.Token);
        Assert.NotNull(onPc[0]["terminals"]); // 첫 신호(snapshot)의 목록
        using (var http = new AppClient(App)) Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=Rename", ("title", "끝"))).Code);
        await ReadUntil(pc, "rooms", limit.Token);
        var onPhone = await ReadUntil(phone, "rooms", limit.Token);
        Assert.Equal("snapshot", (string?)onPhone[0]["kind"]);
        Assert.Null(onPhone[0]["terminals"]);
        Assert.DoesNotContain(onPhone, e => ((string)e["kind"]!).StartsWith("term", StringComparison.Ordinal));
    }

    [Fact]
    public void ForPhone_LeavesOutTerminalsAndShell()
    {
        foreach (var kind in new[] { "term-out", "terminals", "shell-output", "side-ask", "side-ask-delta" }) Assert.Null(RemoteGate.ForPhone(new(kind)));
        // 명령의 시작과 끝은 목록이 바뀐 것으로만 — 안 알리면 부탁한 일의 실행 단추가 잠긴 채 남는다
        Assert.Equal(new("todos"), RemoteGate.ForPhone(new("shell-start") { Shell = new("dir", DateTimeOffset.Now, "비밀") }));
        Assert.Equal(new("todos"), RemoteGate.ForPhone(new("shell-end") { Text = "! dir (종료 0)", Detail = "종료 0", Ok = true }));
        var snapshot = RemoteGate.ForPhone(new("snapshot") { Text = "답", Terminals = [], Shell = new("dir", DateTimeOffset.Now, "비밀"), SideAsk = new("a", [], false, true, null) });
        Assert.Equal(new("snapshot") { Text = "답" }, snapshot);
        Assert.NotNull(RemoteGate.ForPhone(new("outside-ask-delta") { Text = "밖에 묻기는 폰에서도 된다" }));
    }

    /// <summary>부탁한 일의 명령은 폰에서도 번호로 돌리고 멈춘다. 마음대로 쓴 명령은 막혀 있다.</summary>
    [Fact]
    public async Task Phone_RunsTodoByNumber_NotFreeCommand()
    {
        var room = App.Room("폰에서 돌리는 방", ChatApp.User("안녕", 1));
        var todos = App.Services.GetRequiredService<UserTodos>();
        Assert.Null(todos.Apply(room.Id, [new("오래", "ping -n 60 127.0.0.1")], [], DateTimeOffset.Now).Error);
        var (at, token, id) = ($"/Room/{room.Id}?handler=", await PhoneToken(), todos.Of(room.Id)[0].Id.ToString());
        Task<(HttpStatusCode Code, string Text)> Post(string handler, params (string, string)[] form) => Phone(at + handler, HttpMethod.Post, token: token, form: form);

        Assert.Equal(HttpStatusCode.Forbidden, (await Post("Shell", ("command", "echo free"), ("todo", id))).Code);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var phone = await Listen($"http://127.0.0.1:{remote.Port}/events/{room.Id}", RemoteApp.Host, limit.Token);
        Assert.Equal((HttpStatusCode.OK, """{"ok":true}"""), await Post("TodoRun", ("todo", id), ("command", "echo free")));
        Assert.All(await ReadUntil(phone, "todos", limit.Token), e => Assert.DoesNotContain("ping", e.ToJsonString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("ShellStop")).Code); // 무엇이 도는지 보지 않고 끄는 것은 막혀 있다
        Assert.Equal(HttpStatusCode.OK, (await Post("TodoStop", ("todo", id))).Code);
        Assert.All(await ReadUntil(phone, "todos", limit.Token), e => Assert.DoesNotContain("ping", e.ToJsonString()));
        for (; todos.Of(room.Id)[0].Ran is null; await Task.Delay(50, limit.Token)) { }
        Assert.StartsWith("중지했어요", todos.Of(room.Id)[0].Ran);
    }

    private async Task<StreamReader> Listen(string url, string? phoneHost, CancellationToken ct, string? cookie = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (phoneHost is not null)
        {
            req.Headers.Host = phoneHost;
            req.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
            req.Headers.Add("Cookie", cookie ?? remote.Cookie);
        }
        var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        return new(await res.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(ct));
    }

    /// <summary>그 종류가 올 때까지 받은 신호 전부.</summary>
    private static async Task<List<JsonNode>> ReadUntil(StreamReader events, string kind, CancellationToken ct)
    {
        var got = new List<JsonNode>();
        while (got.Count == 0 || (string?)got[^1]["kind"] != kind)
            if (await events.ReadLineAsync(ct) is { } line && line.StartsWith("data: ", StringComparison.Ordinal)) got.Add(JsonNode.Parse(line["data: ".Length..])!);
        return got;
    }

    /// <summary>지문으로 들어오기 전에는 화면 틀 · 화면 코드 · 로그인 주소만 — 연 처리기도 신호도 자료를 주지 않는다.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(RemoteLogin.Cookie + "=0123456789abcdef")]
    public async Task Phone_WithoutLogin_GetsNoData(string cookie)
    {
        var room = App.Room("잠긴 방", ChatApp.User("비밀", 1));
        List<(string Method, string Url)> closed = [("GET", "/api/rooms"), ("GET", "/api/appearance"), ("GET", "/events"), ("GET", "/events/" + room.Id), ("GET", "/sticker/x"),
            ("GET", "/sticker-pack/x/y"), ("GET", "/sticker-pack/x/faces/idle"), ("GET", "/profile-image/x.png"), ("POST", "/"), ("POST", "/Room/" + room.Id), ("GET", "/?handler="), ("GET", "/?HANDLER=SideJson")];
        foreach (var (page, method, name) in RemoteGate.OpenHandlers) closed.Add((method, $"{page switch { "/Index" => "/", "/Room" => "/Room/" + room.Id, _ => page }}?handler={name}"));
        foreach (var (method, url) in closed)
        {
            var got = await Phone(url, new(method.ToUpperInvariant()), token: "x", cookie: cookie);
            Assert.True(got == (HttpStatusCode.Unauthorized, RemoteGate.NeedsLogin), $"{method} {url}: {got}");
        }
        foreach (var url in new[] { "/", "/Room/" + room.Id, "/chat.util.js", "/v2/token" })
        {
            var (code, text) = await Phone(url, cookie: cookie);
            Assert.False(code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url}: {code}");
            Assert.DoesNotContain("잠긴 방", text);
        }
        Assert.Equal("""{"leftMs":0,"hasDevices":true}""", (await Phone("/remote/state", cookie: cookie)).Text);
        var left = (double)JsonNode.Parse((await Phone("/remote/state")).Text)!["leftMs"]!;
        Assert.InRange(left, 1, remote.Devices.LoginLife.TotalMilliseconds);
    }

    /// <summary>기기를 끊거나 시간이 다 되면 열려 있던 실시간 연결도 바로 닫힌다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Phone_LoginEnds_LiveConnectionsClose(bool cut)
    {
        var room = App.Room("끊는 방", ChatApp.User("안녕", 1));
        var life = remote.Devices.LoginLife;
        if (!cut) remote.Devices.LoginLife = TimeSpan.FromSeconds(3);
        var cookie = remote.SignIn();
        remote.Devices.LoginLife = life;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var streams = new List<StreamReader>();
        foreach (var (url, kind) in new[] { ("/events", "hello"), ("/events/" + room.Id, "snapshot") })
        {
            streams.Add(await Listen($"http://127.0.0.1:{remote.Port}{url}", RemoteApp.Host, limit.Token, cookie));
            await ReadUntil(streams[^1], kind, limit.Token);
        }
        if (cut) Assert.Null(remote.Devices.Remove(remote.Devices.All()[^1].Id));
        foreach (var stream in streams)
            using (stream)
                Assert.Null(await Rest(stream, limit.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/api/rooms", cookie: cookie)).Code);
        Assert.Equal(HttpStatusCode.OK, (await Phone("/api/rooms")).Code); // 다른 기기는 그대로
    }

    /// <summary>끊을 때 본문을 아직 보내는 중이던 요청 — 나머지를 보내도 처리기가 돌지 않게 연결째 끊는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Phone_LoginEnds_HalfSentPostIsCut(bool tokenInHeader)
    {
        var room = App.Room("보내던 방");
        var cookie = remote.SignIn();
        using var fresh = new HttpClient(new HttpClientHandler { UseCookies = false });
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{remote.Port}/v2/token");
        ask.Headers.Host = RemoteApp.Host;
        ask.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        using var got = await fresh.SendAsync(ask);
        var token = (string)JsonNode.Parse(await got.Content.ReadAsStringAsync())!["token"]!;
        cookie += "; " + got.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, remote.Port);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST /Room/{room.Id}?handler=MarkRead HTTP/1.1\r\nHost: {RemoteApp.Host}\r\n{RemoteGate.LoginHeader}: {RemoteApp.Login}\r\nCookie: {cookie}\r\n"
            + $"Origin: https://{RemoteApp.Host}\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: 1000\r\nExpect: 100-continue\r\n{(tokenInHeader ? $"RequestVerificationToken: {token}\r\n" : "")}\r\nx=1"));
        using var reader = new StreamReader(stream);
        Assert.Equal("HTTP/1.1 100 Continue", await reader.ReadLineAsync(limit.Token)); // 문지기를 지나 본문을 읽기 시작했다
        Assert.Equal("", await reader.ReadLineAsync(limit.Token));
        Assert.Null(remote.Devices.Remove(remote.Devices.All()[^1].Id));
        string? answer = null;
        try { answer = await reader.ReadLineAsync(limit.Token); }
        catch (IOException) { }
        Assert.Null(answer);
    }

    /// <summary>연결이 닫힐 때까지 읽는다 — 닫히면 null.</summary>
    private static async Task<string?> Rest(StreamReader stream, CancellationToken ct)
    {
        try
        {
            while (await stream.ReadLineAsync(ct) is not null) { }
        }
        catch (IOException) { } // 답을 마치지 않고 끊은 것도 닫힌 것
        return null;
    }

    [Fact]
    public async Task Phone_CannotRegisterWithoutCode()
    {
        async Task<(HttpStatusCode, string)> Send(string url, object body, string origin = "https://" + RemoteApp.Host)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{remote.Port}{url}") { Content = JsonContent.Create(body) };
            req.Headers.Host = RemoteApp.Host;
            req.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
            req.Headers.Add("Origin", origin);
            using var res = await _http.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        var (code, _) = await Send("/remote/register", new { code = "틀림" });
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Null(remote.Devices.NewCode());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("/remote/register", new { code = remote.Devices.Code!.Digits }, "https://evil.example")).Item1);
        var (ok, asked) = await Send("/remote/register", new { code = remote.Devices.Code!.Digits });
        Assert.True(ok == HttpStatusCode.OK, asked);
        var id = (string)JsonNode.Parse(asked)!["id"]!;
        var before = remote.Devices.All().Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("/remote/login/finish", new { id, credential = "{}" })).Item1); // 등록하려던 것으로 들어오기
        foreach (var wrong in new[] { id, "없음" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Send("/remote/register/finish", new { id = wrong, credential = "{}", name = "폰" })).Item1);
        var (again, login) = await Send("/remote/login", new { });
        Assert.True(again == HttpStatusCode.OK, login);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("/remote/login/finish", new { id = (string)JsonNode.Parse(login)!["id"]!, credential = """{"id":"AQ","type":"public-key"}""" })).Item1);
        Assert.Equal(before, remote.Devices.All().Count);

        // 그 기기에 든 열쇠만 찾게 한다 — hybrid가 있으면 등록하지 않은 PC에서 QR로 폰 열쇠를 써 들어올 수 있다
        Assert.All(JsonNode.Parse(login)!["options"]!["allowCredentials"]!.AsArray(), k => Assert.Equal("""["internal"]""", k!["transports"]!.ToJsonString()));

        // 지문 창을 띄우기만 하고 끝내지 않은 것은 쌓이지 않는다
        var first = (string)JsonNode.Parse((await Send("/remote/login", new { })).Item2)!["id"]!;
        for (var i = 0; i < RemoteLogin.MaxWaiting; i++) await Send("/remote/login", new { });
        Assert.Contains("시간이 지났어요", (await Send("/remote/login/finish", new { id = first, credential = "{}" })).Item2);
    }

    /// <summary>등록 시작 · 이름 · 끊기는 PC 설정에서만, 로그인 주소는 폰 입구에서만.</summary>
    [Fact]
    public async Task Pc_ManagesDevices()
    {
        using var http = new AppClient(App);
        var cookie = remote.SignIn();
        var id = remote.Devices.All()[^1].Id;
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemoteCode")).Code);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemoteRename", ("id", id), ("name", "내 폰"))).Code);
        App.Services.GetRequiredService<RemotePush>().Send = (_, _) => Task.FromResult(HttpStatusCode.Created);
        foreach (var name in new[] { "SM-F966N", null })
            Assert.Null(remote.Devices.SetPush(cookie.Split('=')[1], "https://fcm.googleapis.com/fcm/send/" + name, false, null, out _, name));
        var shown = (await http.GetAsync<JsonNode>("/Settings?handler=RemoteJson"))!;
        Assert.Equal("https://" + RemoteApp.Host, (string?)shown["address"]);
        Assert.Equal(remote.Devices.Code!.Digits, (string?)shown["code"]);
        Assert.Equal(("내 폰", true), ((string?)shown["devices"]!.AsArray()[^1]!["name"], (bool)shown["devices"]!.AsArray()[^1]!["backedUp"]!));
        var pushes = shown["devices"]!.AsArray()[^1]!["pushes"]!.AsArray();
        Assert.Equal(["SM-F966N", "이름 없는 기기"], pushes.Select(p => (string?)p!["name"]));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemotePushOff", ("id", (string)pushes[0]!["id"]!))).Code);
        Assert.Null(Assert.Single(remote.Devices.Pushes()).Name);
        Assert.Equal(HttpStatusCode.OK, (await Phone("/api/rooms", cookie: cookie)).Code); // 로그인은 그대로
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemoteRemove", ("id", id))).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Phone("/api/rooms", cookie: cookie)).Code);
        foreach (var handler in new[] { "RemoteJson", "RemoteCode", "RemotePcName", "RemoteRename", "RemoteRemove", "RemotePushOff", "RemotePlanJson", "RemoteLink", "RemoteUnlink" })
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
                Assert.Equal((HttpStatusCode.Forbidden, RemoteGate.NotOpen), await Phone("/Settings?handler=" + handler, method));
        using var pc = await http.Http.GetAsync("/remote/state");
        Assert.Equal(HttpStatusCode.NotFound, pc.StatusCode);
    }

    /// <summary>폰에 놓는 앱 이름에 PC 이름이 들어간다. 앱을 알아보는 값(id · scope)은 그대로여야 이미 놓은 앱과 켜 둔 알림이 이어진다.</summary>
    [Fact]
    public async Task PcName_IsInAppInfo()
    {
        using var http = new AppClient(App);
        async Task<JsonNode> Manifest() => JsonNode.Parse((await Phone("/manifest.webmanifest", cookie: "")).Text)!;
        Assert.Equal(("pc · HB Chat", "pc · HB Chat"), ((string?)(await Manifest())["name"], (string?)(await Manifest())["short_name"]));

        const string Name = "회<사\"&'";
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemotePcName", ("name", Name))).Code);
        var shown = (await http.GetAsync<JsonNode>("/Settings?handler=RemoteJson"))!;
        Assert.Equal((Name, "pc"), ((string?)shown["pcName"], (string?)shown["defaultPcName"]));
        var made = await Manifest();
        Assert.Equal(Name + " · HB Chat", (string?)made["name"]);
        Assert.Equal(("/", "/", "/", 2), ((string?)made["id"], (string?)made["scope"], (string?)made["start_url"], made["icons"]!.AsArray().Count));
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/Settings?handler=RemotePcName", ("name", ""))).Code);
        Assert.Equal("pc · HB Chat", (string?)(await Manifest())["name"]);
    }

    [Theory]
    [InlineData(null, RemoteApp.Host)] // 태그 붙은 기기 · 공개(funnel) 요청에는 계정이 없다
    [InlineData("", RemoteApp.Host)]
    [InlineData("other@example.com", RemoteApp.Host)]
    [InlineData("other@example.com, me@example.com", RemoteApp.Host)]
    [InlineData(RemoteApp.Login, "127.0.0.1")]
    [InlineData(RemoteApp.Login, "localhost")]
    [InlineData(RemoteApp.Login, RemoteApp.Host + ":8443")]
    public async Task Phone_OtherAccountOrAddress_Refused(string? login, string host)
    {
        foreach (var url in new[] { "/", "/chat.util.js", "/?handler=SideJson", "/v2/token", "/events" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Phone(url, login: login, host: host)).Code);
    }

    [Fact]
    public async Task Phone_UnknownHost_Refused() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Phone("/", host: "other.tail1234.ts.net")).Code);

    [Fact]
    public async Task Phone_OtherSitePost_Refused()
    {
        var room = App.Room("폰 다른 출처");
        var token = await PhoneToken();
        foreach (var origin in new[] { "https://evil.example", "http://" + RemoteApp.Host })
            Assert.Equal(HttpStatusCode.Forbidden, (await Phone($"/Room/{room.Id}?handler=MarkRead", HttpMethod.Post, origin: origin, token: token)).Code);
    }

    [Theory]
    [InlineData("/Settings")]
    [InlineData("/settings/")]
    [InlineData("/Settings?handler=GeneralJson")]
    [InlineData("/House/{room}")]
    [InlineData("/house.js")]
    [InlineData("/api/limits/alerts")]
    [InlineData("/api/hotkeys")]
    [InlineData("/api/rebuild/answer")]
    [InlineData("/api/rebuild/result")]
    [InlineData("/mcp/terminal")]
    [InlineData("/MCP/terminal")]
    [InlineData("/Room/{room}/more")]
    [InlineData("/v2/room/{room}")]
    [InlineData("/Index?handler=SideJson")]
    [InlineData("/Index?handler=TrashJson")]
    [InlineData("/?handler=trashjson")]
    [InlineData("/?handler=TrashJson&handler=SideJson")]
    [InlineData("/room/{room}?handler=terminal")]
    [InlineData("/Room/{room}?HANDLER=Terminal")]
    [InlineData("/Room/{room}?handler=Export&handler=ChatJson")]
    public async Task Phone_ClosedAddress_Refused(string url)
    {
        url = url.Replace("{room}", App.Room("막힘").Id);
        Assert.Equal((HttpStatusCode.Forbidden, RemoteGate.NotOpen), await Phone(url));
        var (posted, why) = await Phone(url, HttpMethod.Post, token: await PhoneToken());
        Assert.True(posted is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{posted} {why}");
    }

    /// <summary>HttpClient는 '..'을 보내기 전에 편다 — 그대로 보내서 서버가 보는 주소로 확인한다.</summary>
    [Theory]
    [InlineData("/lib/../mcp/terminal", 403)]
    [InlineData("/lib/%2e%2e/api/limits/alerts", 403)]
    [InlineData("/lib/%2e%2e%2fapi/limits/alerts", 404)]
    [InlineData("/lib/..%5capi/limits/alerts", 404)]
    public async Task Phone_TwistedAddress_NotOpened(string url, int expected)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, remote.Port);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {url} HTTP/1.1\r\nHost: {RemoteApp.Host}\r\n{RemoteGate.LoginHeader}: {RemoteApp.Login}\r\nCookie: {remote.Cookie}\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(stream);
        Assert.Equal($"HTTP/1.1 {expected}", (await reader.ReadLineAsync())?[..12]);
    }

    /// <summary>연 주소라도 처리기 표가 가르지 않는 곳은 읽기만.</summary>
    [Fact]
    public async Task Phone_OpenAddress_OnlyReads()
    {
        var token = await PhoneToken();
        foreach (var url in new[] { "/api/rooms", "/api/appearance", "/events" })
            Assert.Equal((HttpStatusCode.Forbidden, RemoteGate.NotOpen), await Phone(url, HttpMethod.Post, token: token));
    }

    [Fact]
    public async Task Phone_BlockedHandlers_AllRefused()
    {
        var room = App.Room("막힌 처리기");
        var token = await PhoneToken();
        foreach (var parts in Blocked.Select(b => b.Split(' ')))
        {
            var url = $"{(parts[0] == "/Index" ? "/" : "/Room/" + room.Id)}?handler={parts[2]}";
            var got = await Phone(url, new HttpMethod(parts[1].ToUpperInvariant()), token: token);
            Assert.True(got == (HttpStatusCode.Forbidden, RemoteGate.NotOpen), $"{url}: {got}");
        }
    }

    /// <summary>새 처리기를 만들면 폰에서 열지 막을지 정하게 한다. 정하지 않아도 앱에서는 막혀 있다.</summary>
    [Fact]
    public async Task EveryHandler_IsDecidedForPhone()
    {
        var loader = App.Services.GetRequiredService<PageLoader>();
        var pages = App.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<PageActionDescriptor>();
        var all = new HashSet<string>();
        foreach (var page in pages.Where(p => !BlockedPages.Contains(p.ViewEnginePath)))
            foreach (var h in (await loader.LoadAsync(page, EndpointMetadataCollection.Empty)).HandlerMethods.Where(h => h.HttpMethod != "Page")) // 필터 메서드(OnPageHandlerExecuted)를 덮어쓴 것도 처리기로 잡힌다
                all.Add($"{page.ViewEnginePath} {h.HttpMethod} {h.Name}");

        var open = all.Where(h => h.Split(' ') is [var page, var method, var name] && RemoteGate.IsOpenHandler(page, method, name)).ToList();
        Assert.Equal(98, open.Count); // 표에 적었는데 코드에 없는 이름(오타 · 지운 처리기)도 여기서 드러난다
        Assert.Empty(open.Intersect(Blocked));
        Assert.True(all.SetEquals(open.Concat(Blocked)),
            "폰에서 열지 막을지 정하지 않은 처리기 (열면 RemoteGate.OpenHandlers, 막으면 이 파일의 Blocked에 적는다): " + string.Join(", ", all.Except(open).Except(Blocked))
            + " · 코드에 없는 처리기: " + string.Join(", ", Blocked.Except(all)));
        foreach (var page in BlockedPages) Assert.False(RemoteGate.IsOpenPath(page, "GET"), page);
    }

    /// <summary>빠른 질문은 폰의 목록 · 검색에 보내지 않는다.</summary>
    [Fact]
    public async Task Phone_NeverGetsQuickAsks()
    {
        var room = App.Room("폰에 없는 방", ChatApp.User("고래고래", 1));
        App.Store.Update(room.Id, r => r with { Quick = true });
        using var pc = new AppClient(App);
        foreach (var url in new[] { "/api/rooms", "/?handler=SearchJson&q=" + Uri.EscapeDataString("고래고래") })
        {
            Assert.Contains(room.Id, await pc.Http.GetStringAsync(url));
            var (code, text) = await Phone(url);
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.DoesNotContain(room.Id, text);
        }
    }

    /// <summary>주소를 알아도 폰에서는 빠른 질문을 읽거나 말을 보낼 수 없다. 방으로 만들면 열린다.</summary>
    [Fact]
    public async Task Phone_CannotOpenQuickAskByAddress()
    {
        var room = App.Room("폰에 없는 방", ChatApp.User("고래고래", 1));
        var other = App.Room("보통 방");
        App.Store.Update(room.Id, r => r with { Quick = true });
        var token = await PhoneToken();
        foreach (var (page, method, handler) in RemoteGate.OpenHandlers.Where(h => h.Page == "/Room"))
        {
            var got = await Phone($"/Room/{room.Id}?handler={handler}", new HttpMethod(method.ToUpperInvariant()), token: token);
            Assert.True(got.Code == HttpStatusCode.NotFound, $"{page} {method} {handler}: {got}");
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Phone("/events/" + room.Id)).Code);
        // 주소는 다른 방, 폼으로 빠른 질문
        Assert.Equal(HttpStatusCode.NotFound, (await Phone($"/Room/{other.Id}?handler=Rename", HttpMethod.Post, token: token, form: [("id", room.Id), ("title", "바뀜")])).Code);
        Assert.Equal("폰에 없는 방", App.Store.Get(room.Id)!.Title);

        using var pc = new AppClient(App);
        Assert.Contains("\"user:1\"", await pc.Http.GetStringAsync($"/Room/{room.Id}?handler=MessagesJson"));
        App.Store.Update(room.Id, r => r with { Quick = false });
        Assert.Equal(HttpStatusCode.OK, (await Phone($"/Room/{room.Id}?handler=ChatJson")).Code);
    }

    /// <summary>세션 기록으로도 빠른 질문을 읽을 수 없다.</summary>
    [Fact]
    public async Task Phone_NeverGetsQuickAsks_FromSessionRecords()
    {
        var room = App.Room("폰에 없는 방", ChatApp.User("고래고래", 1), ChatApp.Tool("mcp__hb-orchestration__run_mode", new() { ["mode"] = "review_main" }, 2), ChatLines.Result("t2", "runId: fa00000001\n답", 3));
        // 답을 되돌리면 앞 기록이 다른 세션으로 남는다
        var past = SessionRecords.Id(4242);
        SessionRecords.Write(App, past, @"F:\outside", DateTime.UtcNow, ChatApp.User("되돌린 고래고래", 0));
        SessionRecords.Handback(App, past, "q1", "self-reviewer", "빠른 질문의 검토", "넘긴 글", DateTimeOffset.Now.AddHours(-2));
        App.Store.Update(room.Id, r => r with { Quick = true, LastRunAt = DateTimeOffset.Now, PastSessions = [past] });
        await SessionRecords.ReadAllAsync(App);
        using var pc = new AppClient(App);
        foreach (var url in new[] { "/Sessions?handler=ListJson", "/Sessions?handler=RunJson&run=fa00000001", "/Sessions?handler=ContextsJson" })
        {
            Assert.Contains(room.SessionId, await pc.Http.GetStringAsync(url));
            var (code, text) = await Phone(url);
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.DoesNotContain(room.SessionId, text);
            Assert.DoesNotContain(past, text);
        }
        Assert.Contains(past, await pc.Http.GetStringAsync("/Sessions?handler=AgentsJson"));
        Assert.DoesNotContain(past, (await Phone("/Sessions?handler=AgentsJson")).Text);
        foreach (var url in new[] { $"/Sessions/{room.SessionId}?handler=DetailJson", $"/Sessions/{room.SessionId.ToUpperInvariant()}?handler=ChatJson", $"/Sessions?handler=ContextJson&room={room.Id}", $"/Sessions/{past}?handler=ChatJson" })
        {
            await pc.Http.GetStringAsync(url); // PC에서는 열린다
            Assert.Equal(HttpStatusCode.NotFound, (await Phone(url)).Code);
        }

        // 지운 뒤에 기록이나 서브에이전트 결과가 남아도, 앱을 다시 켜도 폰에는 없다
        Assert.Equal("0", (await Phone("/Sessions?handler=MissingJson")).Text);
        App.Store.RemoveWhere(r => r.Id == room.Id);
        foreach (var url in new[] { "/Sessions?handler=ListJson", "/Sessions?handler=AgentsJson" })
        {
            Assert.Contains(past, await pc.Http.GetStringAsync(url));
            Assert.DoesNotContain(past, (await Phone(url)).Text);
        }
        Assert.Equal("0", (await Phone("/Sessions?handler=MissingJson")).Text);
        Assert.Equal(HttpStatusCode.NotFound, (await Phone($"/Sessions/{room.SessionId}?handler=ChatJson")).Code);
        Assert.Superset(new HashSet<string> { past, room.SessionId }, new RoomStore(Path.Combine(App.Dir, "data", "rooms.json")).QuickSessions());
    }

    /// <summary>방 목록을 되살린 뒤에는 어느 세션이 빠른 질문이었는지 믿을 수 없다 — 폰에 세션을 주지 않는다.</summary>
    [Fact]
    public async Task Phone_GetsNoSessions_WhenRoomListIsUntrusted()
    {
        using var broken = new RemoteApp(data => File.WriteAllText(Path.Combine(data, "rooms.json.broken-20270101-000000-000"), "깨진 목록"));
        Assert.NotNull(broken.App.Store.Untrusted);
        SessionRecords.Write(broken.App, SessionRecords.Id(1), @"F:\outside", DateTime.UtcNow, ChatApp.User("고래고래", 0));
        using var tests = new RemoteGateTests(broken);
        using var pc = new AppClient(broken.App);
        foreach (var url in new[] { "/Sessions?handler=ListJson", $"/Sessions/{SessionRecords.Id(1)}?handler=ChatJson", "/Sessions?handler=AgentsJson" })
        {
            await pc.Http.GetStringAsync(url);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await tests.Phone(url)).Code);
        }
    }

    [Fact]
    public async Task Pc_WorksAsBefore()
    {
        using var http = new AppClient(App);
        var room = App.Room("PC");
        foreach (var url in new[] { "/api/rooms", "/?handler=HomeJson", "/Settings?handler=GeneralJson", $"/Room/{room.Id}?handler=Modes", "/Index?handler=SideJson" })
        {
            using var res = await http.Http.GetAsync(url);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{url}: {res.StatusCode}");
        }
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/Room/{room.Id}?handler=Rename", ("title", "바꾼 이름"))).Code);
    }

    /// <summary>PC 포트로 잘못 이어진 Serve: 계정이 맞아도, Host를 PC 주소로 꾸며도 받지 않는다.</summary>
    [Theory]
    [InlineData(RemoteApp.Host, false)]
    [InlineData(RemoteApp.Host + ":5290", false)]
    [InlineData(RemoteApp.Host, true)]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    public async Task Pc_RefusesForwardedRequest(string host, bool forwarded) =>
        Assert.Equal(HttpStatusCode.Forbidden, await PcCode(App, host, forwarded));

    private async Task<HttpStatusCode> PcCode(ChatApp app, string host, bool forwarded)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{app.BaseAddress}api/rooms");
        req.Headers.Host = host;
        req.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        if (forwarded) req.Headers.Add(RemoteGate.ForwardedHeader, host);
        using var res = await _http.SendAsync(req);
        return res.StatusCode;
    }

    [Fact]
    public void Entrance_IsAddedAfterOriginalAddress()
    {
        Assert.Equal(2, App.Addresses.Count);
        Assert.Equal($"http://127.0.0.1:{remote.Port}", App.Addresses[1]);
        var server = App.Services.GetRequiredService<IServer>();
        Assert.Equal(App.Addresses[0], TerminalMcp.LoopbackUrl(server)); // 앱 MCP는 원래 주소로
    }

    /// <summary>지휘자 브라우저 · Chrome은 폰 입구도, 폰 주소도 못 연다 — 열면 사용자인 척 자기 질문에 답하거나 다른 방에 말을 보낼 수 있다.</summary>
    [Fact]
    public void Conductor_CannotOpenPhoneAddress()
    {
        var browser = App.Services.GetRequiredService<AgentBrowser>();
        foreach (var url in new[] { $"http://127.0.0.1:{remote.Port}/", $"https://{RemoteApp.Host}/", $"https://{RemoteApp.Host.ToUpperInvariant()}.:8443/Room/x", $"http://{RemoteApp.Host}/" })
            Assert.True(browser.IsForbidden(new Uri(url)), url);
        Assert.False(browser.IsForbidden(new Uri("https://other.tail1234.ts.net/")));
        Assert.NotNull(ToolGate.ChromeAddressProblem(browser, ClaudeArgs.ChromeNavigateTool, $$"""{"url":"{{RemoteApp.Host}}"}"""));
    }

    [Fact]
    public async Task PortInUse_AppStartsWithoutEntrance()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        using var app = RemoteApp.Start(((IPEndPoint)other.LocalEndpoint).Port);
        await AssertNoEntrance(app);
        // 폰을 받는 앱은 따로 있다 — 여기서 끊었다고 하면 그 폰은 그대로 쓰고 있다
        var devices = app.Services.GetRequiredService<RemoteDevices>();
        RemoteDevicesTests.Add(devices, 1);
        var id = Assert.Single(devices.All()).Id;
        using var http = new AppClient(app);
        foreach (var handler in new[] { "RemoteCode", "RemotePcName", "RemoteRename", "RemoteRemove", "RemotePushOff" })
        {
            var (code, text) = await http.PostAsync("/Settings?handler=" + handler, ("id", id), ("name", "바꾼 이름"));
            Assert.True(code == HttpStatusCode.BadRequest && text.Contains("폰 입구를 연 앱"), $"{handler}: {code} {text}");
        }
        Assert.Equal("폰", Assert.Single(devices.All()).Name);
        // 입구를 못 열었어도 폰 주소는 지휘자에게 막는다 — 같은 설정으로 먼저 켠 앱이 받고 있을 수 있다
        Assert.True(app.Services.GetRequiredService<AgentBrowser>().IsForbidden(new Uri($"https://{RemoteApp.Host}/")));
    }

    /// <summary>설정 화면에서 연동을 끄면 앱을 다시 켜기 전이라도 폰이 바로 막히고, 열려 있던 연결도 끊긴다.</summary>
    [Fact]
    public async Task Unlink_ClosesTheEntranceAtOnce()
    {
        using var other = new RemoteApp();
        using var gate = new RemoteGateTests(other);
        var link = other.App.Services.GetRequiredService<RemoteLink>();
        link.ByHand = false; // 시험 앱은 입구를 설정으로 연다
        new FakeTailscale().On(link);
        Assert.Null(await link.TurnOnAsync("https://" + RemoteApp.Host, RemoteApp.Login));
        Assert.Equal(HttpStatusCode.OK, (await gate.Phone("/api/rooms")).Code);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{other.Port}/events");
        req.Headers.Host = RemoteApp.Host;
        req.Headers.Add(RemoteGate.LoginHeader, RemoteApp.Login);
        req.Headers.Add("Cookie", other.Cookie);
        using var open = await gate._http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);

        Assert.Equal((null, null), await link.TurnOffAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await gate.Phone("/api/rooms")).Code);
        Assert.Equal(HttpStatusCode.Forbidden, (await gate.Phone("/remote/state")).Code);
        var reading = open.Content.ReadAsStringAsync();
        Assert.Same(reading, await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(10)))); // 끊겨서 끝났다
    }

    [Fact]
    public async Task NoSettings_NoEntrance()
    {
        using var app = new ChatApp();
        await AssertNoEntrance(app);
    }

    private async Task AssertNoEntrance(ChatApp app)
    {
        Assert.Single(app.Addresses);
        using var http = new AppClient(app);
        Assert.NotNull(await http.GetAsync<JsonNode>("/?handler=SideJson"));
        Assert.Equal(HttpStatusCode.BadRequest, await PcCode(app, RemoteApp.Host, false));
        Assert.Equal(HttpStatusCode.Forbidden, await PcCode(app, "localhost", true)); // 입구가 없어도 넘겨받은 요청은 안 받는다
    }

    [Theory]
    [InlineData("5390", "https://pc.tail1234.ts.net", "me@example.com", null)]
    [InlineData("5390", "https://pc.tail1234.ts.net:8443/", "me@example.com", null)]
    [InlineData("", "https://pc.tail1234.ts.net", "me@example.com", "Port")]
    [InlineData("0", "https://pc.tail1234.ts.net", "me@example.com", "Port")]
    [InlineData("70000", "https://pc.tail1234.ts.net", "me@example.com", "Port")]
    [InlineData("5290", "https://pc.tail1234.ts.net", "me@example.com", "Port")] // 앱이 쓰는 포트 — PC 화면까지 폰으로 다루게 된다
    [InlineData("5390", "", "me@example.com", "Address")]
    [InlineData("5390", "http://pc.tail1234.ts.net", "me@example.com", "Address")]
    [InlineData("5390", "https://pc.example.com", "me@example.com", "Address")]
    [InlineData("5390", "https://evilts.net", "me@example.com", "Address")]
    [InlineData("5390", "https://pc.tail1234.ts.net/chat", "me@example.com", "Address")]
    [InlineData("5390", "https://pc.tail1234.ts.net", "", "Login")]
    [InlineData("5390", "https://pc.tail1234.ts.net", null, "Login")]
    public void Settings_WrongOnesKeepEntranceClosed(string? port, string? address, string? login, string? wrong)
    {
        var why = RemoteGate.WhyInvalid(port, address, login, "http://localhost:5290", out _, out _);
        if (wrong is null) Assert.Null(why);
        else Assert.StartsWith("Chat:Remote:" + wrong, why);
    }

    /// <summary>앱 주소가 비면 Kestrel 기본 주소가 사라지고 폰 입구만 남는다.</summary>
    [Fact]
    public void NoAppAddress_KeepsEntranceClosed() =>
        Assert.Contains("Urls", RemoteGate.WhyInvalid("5390", "https://pc.tail1234.ts.net", "me@example.com", "", out _, out _));
}
