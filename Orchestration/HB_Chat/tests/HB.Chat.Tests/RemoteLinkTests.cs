using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>가짜 tailscale: 돌린 명령을 적고, serve 설정을 진짜처럼 바꾼다 (같은 포트 · 경로는 말없이 덮는다).</summary>
internal sealed class FakeTailscale
{
    /// <summary>쓰지 않는 포트로 바꿔 끼운다 — 5390은 이 PC의 진짜 폰 입구가 쓰고 있을 수 있다.</summary>
    public int Port { get; } = RemoteApp.FreePort();
    public string Ours => $"http://127.0.0.1:{Port}";
    public string ServeCall => "serve --bg --https=443 " + Ours;

    public List<string> Calls { get; } = [];
    public string State { get; set; } = "Running";
    public string Host { get; set; } = RemoteApp.Host;
    public string Login { get; set; } = RemoteApp.Login;
    public string Tags { get; set; } = "null";
    /// <summary>443의 경로 → 넘길 곳.</summary>
    public Dictionary<string, string> Handlers { get; } = [];
    /// <summary>serve 상태를 통째로 이 글로 답한다.</summary>
    public string? ServeJson { get; set; }
    public string? StatusJson { get; set; }
    /// <summary>serve를 걸 때 하는 일 (기본: 걸고 0).</summary>
    public Func<(int?, string)>? OnServe { get; set; }
    public Func<(int?, string)>? OnOff { get; set; }
    public (int?, string)? OnRead { get; set; }

    /// <summary>상태를 바꾼 명령만.</summary>
    public IEnumerable<string> Changes => Calls.Where(c => !c.Contains("status"));

    public (int?, string) Set()
    {
        Handlers["/"] = Ours;
        return (0, "");
    }

    public RemoteLink On(RemoteLink link)
    {
        link.Port = Port;
        link.Exe = () => @"C:\fake\tailscale.exe";
        link.Run = (command, _, _) => Task.FromResult(Answer(command));
        return link;
    }

    private (int?, string) Answer(CliTools.Command command)
    {
        var call = string.Join(' ', command.Args);
        Calls.Add(call);
        switch (call)
        {
            case "status --json --peers=false":
                return OnRead ?? (0, StatusJson ?? $$$"""{"BackendState":"{{{State}}}","Self":{"UserID":7,"DNSName":"{{{Host}}}.","Tags":{{{Tags}}}},"User":{"7":{"LoginName":"{{{Login}}}"}} }""" + "\nWarning: client version != tailscaled server version");
            case "serve status --json":
                return OnRead ?? (0, ServeJson ?? (Handlers.Count == 0 ? "{}" : JsonSerializer.Serialize(new
                {
                    TCP = new Dictionary<string, object> { ["443"] = new { HTTPS = true } },
                    Web = new Dictionary<string, object> { [Host + ":443"] = new { Handlers = Handlers.ToDictionary(h => h.Key, h => new { Proxy = h.Value }) } },
                })));
            case "serve --https=443 --set-path=/ off":
                if (OnOff is not null) return OnOff();
                Handlers.Remove("/");
                return (0, "");
            case var serve when serve == ServeCall: return OnServe?.Invoke() ?? Set();
            default: throw new InvalidOperationException("모르는 명령: " + call);
        }
    }
}

/// <summary>화면에서 누르기 — 앱마다 가짜 tailscale.</summary>
public sealed class ReactRemoteLinkTests(ChatBrowser browser) : IClassFixture<ChatBrowser>
{
    private const string Card = "document.querySelector('#phone')";

    private static FakeTailscale Fake(ChatApp app)
    {
        var tail = new FakeTailscale();
        tail.On(app.Services.GetRequiredService<RemoteLink>());
        return tail;
    }

    private async Task<ChatPage> OpenAsync(ChatApp app, int width = 1280)
    {
        var page = await browser.OpenAsync(app.NewUrl("/Settings#phone"), width, 900, "#phone .btn");
        await page.EvalAsync("(() => { window.asked = []; window.confirm = (t) => { asked.push(t); return true; }; })()");
        return page;
    }

    /// <summary>할 일을 먼저 보이고, 누르기 전에는 아무것도 바꾸지 않는다. 연동한 뒤와 끈 뒤에는 다시 켜라고 말한다.</summary>
    [ReactFact]
    public async Task Link_ShowsThePlan_ThenLinks_ThenUnlinks()
    {
        using var app = new ChatApp();
        var tail = Fake(app);
        await using var page = await OpenAsync(app);
        await ClickAsync(page, "#phone .btn.primary");
        await page.WaitForAsync("document.querySelector('.link-plan')", "할 일");
        var plan = await page.EvalAsync<string>("document.querySelector('.link-plan').textContent");
        Assert.All(["https://" + RemoteApp.Host, RemoteApp.Login, $"포트 {tail.Port}"], part => Assert.Contains(part, plan));
        Assert.True(await page.EvalAsync<bool>("document.activeElement === document.querySelector('.link-plan')"));
        await ShotAsync(page, "연동-확인");

        await ClickAsync(page, ".link-plan .btn:not(.primary)");
        await page.WaitForAsync("!document.querySelector('.link-plan')", "그만두기");
        Assert.Empty(tail.Changes);

        await ClickAsync(page, "#phone .btn.primary");
        await page.WaitForAsync("document.querySelector('.link-plan')", "다시");
        await ClickAsync(page, ".link-plan .btn.primary");
        await page.WaitForAsync($"{Card}.textContent.includes('연동해 뒀어요') && {Card}.querySelector('.badge').textContent === '다시 켜기 필요' && [...document.querySelectorAll('.tile')].some(t => t.textContent.includes('다시 켜기 필요'))", "연동함");
        Assert.Equal([tail.ServeCall], tail.Changes);
        await ShotAsync(page, "연동-함");

        await ClickAsync(page, "#phone .btn.danger");
        await page.WaitForAsync($"{Card}.textContent.includes('연동을 껐어요') || {Card}.querySelector('.link-plan, .btn.primary')", "끔");
        Assert.Equal(1, await page.EvalAsync<int>("asked.length"));
        Assert.Empty(tail.Handlers);
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task Link_SaysWhyNot()
    {
        using var app = new ChatApp();
        await using var page = await OpenAsync(app, 390);
        await ClickAsync(page, "#phone .btn.primary");
        await page.WaitForAsync($"{Card}.querySelector('[role=alert]')?.textContent.includes('깔려 있지 않아요')", "안 깔림");

        // 걸지 못하면 까닭을 말하고 처음으로 돌아간다
        var tail = Fake(app);
        tail.OnServe = () => (0, "Serve is not enabled on your tailnet.");
        await ClickAsync(page, "#phone .btn.primary");
        await page.WaitForAsync("document.querySelector('.link-plan')", "할 일");
        Assert.True(await page.EvalAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await ShotAsync(page, "연동-확인-390");
        await ClickAsync(page, ".link-plan .btn.primary");
        await page.WaitForAsync($"{Card}.textContent.includes('Serve is not enabled') && !document.querySelector('.link-plan') && {Card}.querySelector('.btn.primary')", "실패");
        await ShotAsync(page, "연동-실패-390");
        Assert.Null(app.Services.GetRequiredService<RemoteLink>().Saved);

        // 이미 이어져 있던 것은 끌 때 두고 갔다고 말한다
        (tail.OnServe, _) = (null, tail.Set());
        await ClickAsync(page, "#phone .btn.primary");
        await page.WaitForAsync("document.querySelector('.link-plan')?.textContent.includes('그대로 써요')", "그대로 씀");
        await ClickAsync(page, ".link-plan .btn.primary");
        await page.WaitForAsync($"{Card}.querySelector('.btn.danger')", "연동함");
        await ClickAsync(page, "#phone .btn.danger");
        await page.WaitForAsync($"{Card}.querySelector('.ok.note')?.textContent.startsWith('연동을 껐어요. tailscale serve는') && {Card}.querySelector('.btn.primary')", "끔");
        Assert.NotEmpty(tail.Handlers);
    }

    private static Task ShotAsync(ChatPage page, string name) =>
        Environment.GetEnvironmentVariable("HB_LINK_SHOTS") is { Length: > 0 } folder ? page.ScreenshotAsync(Path.Combine(folder, name + ".png")) : Task.CompletedTask;
}

/// <summary>설정 화면의 "폰 연동 하기" — 가짜 tailscale로. 진짜 tailscale은 부르지 않는다.</summary>
public sealed class RemoteLinkTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-link-").FullName;
    private readonly FakeTailscale _tail = new();
    private const string Address = "https://" + RemoteApp.Host;

    private string File_ => Path.Combine(_dir, "remote.json");
    private RemoteLink New(bool byHand = false) => _tail.On(new(File_, byHand, "http://localhost:5290"));
    private static Task<string?> On(RemoteLink link) => link.TurnOnAsync(Address, RemoteApp.Login);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task On_SavesAndServes_ThenOffUndoesBoth()
    {
        var link = New();
        Assert.Equal((new RemoteLink.Plan(Address, RemoteApp.Login, _tail.Port, true), null), await link.LookAsync(default));
        Assert.Empty(_tail.Changes); // 보기만 할 때는 아무것도 바꾸지 않는다
        Assert.False(File.Exists(File_));

        Assert.Null(await On(link));
        Assert.Equal([_tail.ServeCall], _tail.Changes);
        Assert.True(link.NeedsRestart);

        var restarted = New();
        Assert.Equal((new RemoteLink.Link(_tail.Port, Address, RemoteApp.Login, true), false), (restarted.Saved, restarted.NeedsRestart));
        Assert.Equal((null, null), await restarted.TurnOffAsync());
        Assert.Empty(_tail.Handlers);
        Assert.True(restarted.NeedsRestart);
        Assert.Contains("다시 켠 뒤", await On(restarted)); // 옛 입구가 아직 열려 있다
        Assert.Null(New().Saved);
    }

    /// <summary>serve는 있던 것을 말없이 덮는다 — 443에 무엇이든 있으면 걸지 않는다.</summary>
    [Theory]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:3000"}}}}}""")]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:443":{"Handlers":{"/":{"Path":"C:/files"}}}}}""")]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:443":{"Handlers":{"/other":{"Proxy":"http://127.0.0.1:3000"}}}}}""")]
    [InlineData("""{"TCP":{"443":{"TCPForward":"127.0.0.1:22"}}}""")]
    [InlineData("""{"Foreground":{"abc":{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:3000"}}}}}}}""")]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:443":{"Handlers":{"/":{"Proxy":"OURS"}}}},"AllowFunnel":{"pc.tail1234.ts.net:443":true}}""")] // 인터넷에 열려 있다
    public async Task On_LeavesOthersServeAlone(string serve)
    {
        _tail.ServeJson = serve.Replace("OURS", _tail.Ours);
        Assert.Contains("이미 다른 데 쓰고", await On(New()));
        Assert.Empty(_tail.Changes);
        Assert.False(File.Exists(File_));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"TCP":{"8443":{"HTTPS":true}},"Web":{"pc.tail1234.ts.net:8443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:3000"}}}}}""")] // 다른 포트
    public async Task Look_OtherPortsDoNotMatter(string serve)
    {
        _tail.ServeJson = serve;
        Assert.True((await New().LookAsync(default)).Plan!.Serve);
    }

    /// <summary>이미 우리 포트로 걸려 있으면 적기만 하고, 끌 때도 두고 간다.</summary>
    [Fact]
    public async Task On_AlreadyOurs_SavesOnly_AndOffLeavesIt()
    {
        _tail.Set();
        var link = New();
        Assert.False((await link.LookAsync(default)).Plan!.Serve);
        Assert.Null(await On(link));
        var (error, note) = await link.TurnOffAsync();
        Assert.Null(error);
        Assert.Contains("그대로 뒀어요", note);
        Assert.Empty(_tail.Changes);
        Assert.Null(New().Saved);
    }

    /// <summary>0으로 끝났는데 안 걸림 · 끝나지 않음 · 실패 — 모두 적은 것까지 되돌린다.</summary>
    [Theory]
    [InlineData(0, "")]
    [InlineData(null, "시간 제한(30초) 안에 끝나지 않아 끝냈어요.")]
    [InlineData(1, "access denied")]
    public async Task On_NotServed_RollsBack(int? code, string output)
    {
        _tail.OnServe = () => (code, output);
        var link = New();
        var why = await On(link);
        Assert.StartsWith("tailscale serve를 걸지 못했어요", why);
        Assert.Contains(output, why);
        Assert.Contains("HTTPS 인증서", why);
        Assert.Equal((null, false), (link.Saved, link.NeedsRestart));
        Assert.Null(New().Saved);
        Assert.Empty(_tail.Handlers);
    }

    /// <summary>끝나지 않아 끊었어도 걸렸으면 된 것이다 — 종료 코드가 아니라 상태로 본다.</summary>
    [Fact]
    public async Task On_ServedThoughNeverEnded_IsDone()
    {
        _tail.OnServe = () => (null, _tail.Set().Item2);
        var link = New();
        Assert.Null(await On(link));
        Assert.NotNull(link.Saved);
    }

    /// <summary>거는 사이 다른 경로가 끼어들면 우리 것만 되돌린다.</summary>
    [Fact]
    public async Task On_SomeoneElseCameIn_TakesOnlyOursBack()
    {
        _tail.OnServe = () => { _tail.Handlers["/other"] = "http://127.0.0.1:3000"; return _tail.Set(); };
        Assert.NotNull(await On(New()));
        Assert.Equal(["/other"], _tail.Handlers.Keys);
        Assert.Null(New().Saved);
    }

    [Fact]
    public async Task On_CannotTellAfterwards_SaysSo()
    {
        _tail.OnServe = () => { _tail.OnRead = (1, "x"); return (0, ""); };
        Assert.Contains("걸렸는지도 확인하지 못했어요", await On(New()));
        Assert.Null(New().Saved);
    }

    [Fact]
    public async Task On_OnlyWhatWasShown()
    {
        _tail.Login = "other@example.com";
        Assert.Contains("바뀌었어요", await On(New()));
        _tail.Login = RemoteApp.Login;
        _tail.Host = "pc-2.tail1234.ts.net";
        Assert.Contains("바뀌었어요", await On(New()));
        Assert.Contains("바뀌었어요", await New().TurnOnAsync(null, null));
        Assert.Empty(_tail.Changes);
    }

    [Theory]
    [InlineData("NeedsLogin", "로그인되어 있지 않아요")]
    [InlineData("Stopped", "꺼져 있어요")]
    [InlineData("NeedsMachineAuth", "승인하지 않았어요")]
    [InlineData("Starting", "준비되지 않았어요")]
    public async Task Look_SaysWhatIsMissing(string state, string why)
    {
        _tail.State = state;
        Assert.Contains(why, (await New().LookAsync(default)).Why);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"BackendState":"Running","Self":{"UserID":7,"DNSName":"pc.tail1234.ts.net."},"User":{}}""")]
    [InlineData("""{"BackendState":"Running","Self":{"UserID":7,"DNSName":3},"User":{"7":{"LoginName":"me@example.com"}}}""")]
    public async Task Look_StrangeStatus_Stops(string status)
    {
        _tail.StatusJson = status;
        Assert.Contains("알아보지 못했어요 (tailscale status)", (await New().LookAsync(default)).Why);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"TCP":[]}""")]
    [InlineData("""{"Web":{"pc.tail1234.ts.net:443":3}}""")]
    public async Task On_StrangeServeStatus_Stops(string serve)
    {
        _tail.ServeJson = serve;
        Assert.Contains("알아보지 못했어요 (tailscale serve status)", await On(New()));
        Assert.Empty(_tail.Changes);
    }

    [Fact]
    public async Task Look_PortTaken_Stops()
    {
        using var other = new System.Net.Sockets.TcpListener(IPAddress.Loopback, _tail.Port);
        other.Start();
        Assert.Contains("다른 프로그램이 쓰는 중", await On(New()));
        Assert.Empty(_tail.Changes);
    }

    [Fact]
    public async Task Look_OtherReasons()
    {
        async Task<string?> Why(RemoteLink link) => (await link.LookAsync(default)).Why;
        Assert.Contains("설정 파일", await Why(New(byHand: true)));
        var none = New();
        none.Exe = () => null;
        Assert.Contains("깔려 있지 않아요", await Why(none));
        _tail.Tags = """["tag:server"]""";
        Assert.Contains("태그", await Why(New()));
        _tail.Tags = "null";
        _tail.Login = "tagged-devices";
        Assert.Contains("계정을 알아내지", await Why(New()));
        _tail.Login = RemoteApp.Login;
        _tail.Host = "";
        Assert.Contains("MagicDNS", await Why(New()));
        _tail.Host = "pc.example.com";
        Assert.Contains("ts.net", await Why(New()));
        _tail.Host = RemoteApp.Host;
        Assert.Contains("이미 쓰는 포트", await Why(_tail.On(new(File_, false, $"http://localhost:{_tail.Port}"))));
        _tail.OnRead = (1, "failed to connect to local tailscaled");
        Assert.Contains("답하지 않아요", await Why(New()));
        Assert.Empty(_tail.Changes);
    }

    /// <summary>그 사이 남이 바꾼 것 · 다른 주소에 건 것은 건드리지 않는다. 끄지 못했으면 켜진 채로 두고 말한다.</summary>
    [Fact]
    public async Task Off_OnlyOurs_AndKeepsTheRecordWhenItFails()
    {
        var link = New();
        Assert.Contains("없어요", (await link.TurnOffAsync()).Error);
        Assert.Null(await On(link));
        _tail.OnOff = () => (1, "access denied");
        Assert.Contains("access denied", (await link.TurnOffAsync()).Error);
        _tail.State = "Stopped";
        Assert.Contains("꺼져 있어요", (await link.TurnOffAsync()).Error);
        Assert.NotNull(New().Saved);

        (_tail.State, _tail.OnOff) = ("Running", null);
        _tail.Calls.Clear();
        _tail.Handlers["/"] = "http://127.0.0.1:3000";
        Assert.Contains("건드리지 않았어요", (await link.TurnOffAsync()).Note);
        _tail.Handlers.Clear();
        Assert.Null(await On(link = New()));
        _tail.Calls.Clear();
        _tail.Host = "pc-2.tail1234.ts.net";
        Assert.Contains("주소가 달라", (await link.TurnOffAsync()).Note);
        Assert.Empty(_tail.Changes);

        // 같은 443에 사용자가 더한 다른 경로는 남는다
        _tail.Host = RemoteApp.Host;
        _tail.Handlers.Clear();
        Assert.Null(await On(link = New()));
        _tail.Handlers["/other"] = "http://127.0.0.1:3000";
        Assert.Equal((null, null), await link.TurnOffAsync());
        Assert.Equal(["/other"], _tail.Handlers.Keys);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"version":2,"link":null}""")]
    [InlineData("""{"version":1,"link":{"port":5390}}""")]
    public async Task UnreadableFile_IsNotOverwritten(string text)
    {
        File.WriteAllText(File_, text);
        var link = New();
        Assert.NotNull(link.LoadError);
        Assert.Contains("쓰지 않아요", await On(link));
        Assert.Contains("쓰지 않아요", (await link.TurnOffAsync()).Error);
        Assert.Equal(text, File.ReadAllText(File_));
        Assert.Empty(_tail.Changes);
    }
}
