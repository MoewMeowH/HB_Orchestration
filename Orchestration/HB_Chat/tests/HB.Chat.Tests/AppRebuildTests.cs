using System.Net;
using System.Net.Http.Json;
using HB.Chat;
using HB.Chat.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>데스크톱 앱 노릇: 신호를 만들어 두고, 울리면 답한다.</summary>
internal sealed class FakeDesktop : IDisposable
{
    private readonly ChatApp _app;
    private readonly EventWaitHandle _signal;
    private readonly RegisteredWaitHandle _wait;
    private int _asked;

    /// <summary>마지막 답을 서버가 어떻게 받았는지.</summary>
    public HttpStatusCode? Answered { get; private set; }

    /// <param name="error">못 하는 까닭. null이면 시작했다고 답한다.</param>
    /// <param name="answers">false면 신호만 받고 답하지 않는다.</param>
    public FakeDesktop(ChatApp app, string signal, string? error = null, bool answers = true)
    {
        _app = app;
        _signal = new(false, EventResetMode.AutoReset, signal);
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) =>
        {
            Interlocked.Increment(ref _asked);
            if (answers) _ = AnswerAsync(error);
        }, null, -1, false);
    }

    private async Task AnswerAsync(string? error) => Answered = await TellAsync("answer", new { error });

    public int Asked => _asked;

    public static string NewSignal() => @"Local\hb_test_rebuild_" + Guid.NewGuid().ToString("N");

    public Task<HttpStatusCode> TellAsync(string what, object body) => TellAsync(_app, what, body, _app.BaseAddress.GetLeftPart(UriPartial.Authority));

    public static async Task<HttpStatusCode> TellAsync(ChatApp app, string what, object body, string? origin)
    {
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/rebuild/" + what) { Content = JsonContent.Create(body) };
        if (origin is not null) req.Headers.Add("Origin", origin);
        using var res = await http.SendAsync(req);
        return res.StatusCode;
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _signal.Dispose();
    }
}

/// <summary>폰의 "다시 빌드하고 켜기": 데스크톱 앱에 신호를 울려 답을 받고, 다시 켜진 뒤의 결과를 볼 때까지 들고 있는다.</summary>
public sealed class AppRebuildTests
{
    private static async Task<RebuildJson?> SideAsync(AppClient client) => (await client.GetAsync<SideJson>("/?handler=SideJson")).Rebuild;
    private static Task<(HttpStatusCode Code, string Text)> AskAsync(AppClient client, params int[] counts) =>
        client.PostAsync("/?handler=Rebuild", [.. counts.Select(c => ("counts", c.ToString()))]);
    private static Task<RebuildStopsJson> StopsAsync(AppClient client) => client.GetAsync<RebuildStopsJson>("/?handler=RebuildStopsJson");

    /// <summary>데스크톱 앱 없이 켠 서버는 자기를 다시 켤 것이 없다 — 단추도 없고, 눌러도 까닭만 준다.</summary>
    [Fact]
    public async Task WithoutDesktop_NoButton()
    {
        using var app = new ChatApp();
        using var client = new AppClient(app);
        Assert.Null(await SideAsync(client));
        var (code, why) = await AskAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Contains("데스크톱 앱", why);
    }

    [Fact]
    public async Task Ask_ThenResult_StaysUntilSeen()
    {
        var signal = FakeDesktop.NewSignal();
        using var app = new ChatApp(("Chat:RebuildSignal", signal));
        using var client = new AppClient(app);
        app.Services.GetRequiredService<AppRebuild>().AnswerTime = TimeSpan.FromSeconds(2);
        var side = (await SideAsync(client))!;
        Assert.Null(side.Result);
        Assert.InRange(side.Started, DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now);
        var none = await StopsAsync(client);
        Assert.Null(none.Text);
        Assert.All(none.Counts, c => Assert.Equal(0, c));

        // 신호를 준 데스크톱 앱이 이미 끝났다
        Assert.Contains("답하지 않아요", (await AskAsync(client)).Text);
        using (var silent = new FakeDesktop(app, signal, answers: false))
        {
            // 답을 기다리는 동안 또 누르면 두 번 울리지 않는다
            var first = AskAsync(client);
            for (var until = DateTime.UtcNow.AddSeconds(10); silent.Asked == 0; await Task.Delay(10)) Assert.True(DateTime.UtcNow < until);
            Assert.Contains("이미 부탁했어요", (await AskAsync(client)).Text);
            Assert.Contains("답하지 않아요", (await first).Text);
            Assert.Equal(1, silent.Asked);
            // 늦은 답은 받지 않는다 — 폰에는 안 됐다고 했으니 데스크톱 앱도 시작하지 않는다
            Assert.Equal(HttpStatusCode.Conflict, await silent.TellAsync("answer", new { error = (string?)null }));
        }
        using (new FakeDesktop(app, signal, "PC에서 답을 기다리는 창이 떠 있어요."))
        {
            var (code, why) = await AskAsync(client);
            Assert.Equal((HttpStatusCode.BadRequest, "PC에서 답을 기다리는 창이 떠 있어요."), (code, why));
        }

        // 누른 폰이 끊겨도 답 하나로 끝난다
        using (var silent = new FakeDesktop(app, signal, answers: false))
        {
            using var gone = new CancellationTokenSource();
            var asking = app.Services.GetRequiredService<AppRebuild>().AskAsync(gone.Token);
            gone.Cancel();
            Assert.Contains("답하지 않아요", await asking);
            Assert.Equal(HttpStatusCode.Conflict, await silent.TellAsync("answer", new { error = (string?)null }));
        }

        using var desktop = new FakeDesktop(app, signal);
        Assert.Equal(HttpStatusCode.NoContent, await desktop.TellAsync("result", new { ok = false, title = "빌드하지 못했어요", text = "a.cs(1,2): error" }));
        var shown = (await SideAsync(client))!.Result!;
        Assert.Equal((false, "빌드하지 못했어요", "a.cs(1,2): error"), (shown.Ok, shown.Title, shown.Text));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(client)).Code); // 새로 시작하면 앞 결과는 지운다
        Assert.Null((await SideAsync(client))!.Result);
        for (var until = DateTime.UtcNow.AddSeconds(10); desktop.Answered is null; await Task.Delay(10)) Assert.True(DateTime.UtcNow < until);
        Assert.Equal(HttpStatusCode.NoContent, desktop.Answered);

        await desktop.TellAsync("result", new { ok = true, title = "다시 빌드하고 켰어요", text = (string?)null });
        Assert.True((await SideAsync(client))!.Result!.Ok);
        await client.DoneAsync("/?handler=RebuildSeen");
        Assert.Null((await SideAsync(client))!.Result);
    }

    /// <summary>물을 때 보인 것보다 도는 일이 늘었으면 다시 묻는다.</summary>
    [Fact]
    public async Task RunningWork_IsShown_AndAskedAgainWhenItGrew()
    {
        var signal = FakeDesktop.NewSignal();
        using var app = new ChatApp(("Chat:RebuildSignal", signal));
        using var client = new AppClient(app);
        using var desktop = new FakeDesktop(app, signal);
        var hub = app.Services.GetRequiredService<RoomHub>();
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", "도는 방");
        hub.Send(room.Id, "approve please");
        for (var until = DateTime.UtcNow + ChatPage.TurnWait; hub.CardsOf(room.Id).Count == 0; await Task.Delay(50)) Assert.True(DateTime.UtcNow < until);
        try
        {
            Assert.Equal("도는 턴 1개", (await StopsAsync(client)).Text);
            var (code, why) = await AskAsync(client);
            Assert.Equal((HttpStatusCode.BadRequest, 0), (code, desktop.Asked));
            Assert.Contains("도는 턴 1개", why);
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(client, 1)).Code);
            Assert.Equal(1, desktop.Asked);
        }
        finally { hub.Stop(room.Id); }
    }

    /// <summary>턴이 아니어도 앱을 끄면 멈추는 것은 모두 센다 — 하나를 알고 눌렀어도 다른 것이 늘었으면 다시 묻는다.</summary>
    [Fact]
    public async Task Command_Terminal_OutsideAsk_Canary_AreCountedToo()
    {
        using var app = ChatApp.WithAgy();
        using var client = new AppClient(app);
        OutsideApp.Allow(app, "ws");
        app.AgyTurn = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        app.AgyRun = ct => Task.Delay(Timeout.Infinite, ct);
        var (hub, terminals, agy) = (app.Services.GetRequiredService<RoomHub>(), app.Services.GetRequiredService<Terminals>(), app.Services.GetRequiredService<AgyRelay>());
        var room = app.Store.Create("ws", PermissionLevel.Command, "opus", "명령 방");
        try
        {
            Assert.Null(hub.RunShell(room.Id, "ping -n 60 127.0.0.1", app.Dir));
            var shown = await StopsAsync(client);
            Assert.Equal("실행 중인 명령 1개", shown.Text);
            Assert.Null(terminals.Start(room.Id, "감시", "ping -n 60 127.0.0.1", app.Dir, out _));
            Assert.Null(hub.AskOutside(room.Id, "물음", [], codex: null, effort: null, gemini: "gemini-4-helium", fresh: true));
            Assert.Null(agy.StartCanary(default));
            const string All = "실행 중인 명령 1개 · 터미널 1개 · 밖에 물어본 답 1개 · 카나리 1개";
            var all = await StopsAsync(client);
            Assert.Equal(All, all.Text);
            var (code, why) = await AskAsync(client, [.. shown.Counts]);
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Contains($"늘었어요 ({All})", why);
            Assert.Contains("데스크톱 앱이 켠 서버", (await AskAsync(client, [.. all.Counts])).Text); // 다 알고 눌렀으면 다음으로 넘어간다
        }
        finally
        {
            hub.Shell.Stop(room.Id);
            terminals.StopRoom(room.Id, "시험");
            agy.SetEnabled(false, false);
        }
    }

    [Fact]
    public async Task DesktopReports_OnlySameOrigin_AndSaneSizes()
    {
        using var app = new ChatApp(("Chat:RebuildSignal", FakeDesktop.NewSignal()));
        var origin = app.BaseAddress.GetLeftPart(UriPartial.Authority);
        var fine = new { ok = true, title = "됨", text = "글" };
        foreach (var other in new[] { null, "https://evil.example" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await FakeDesktop.TellAsync(app, "result", fine, other));
            Assert.Equal(HttpStatusCode.Forbidden, await FakeDesktop.TellAsync(app, "answer", new { error = "x" }, other));
        }
        var tooLong = new string('a', AppRebuild.MaxText + 1);
        Assert.Equal(HttpStatusCode.BadRequest, await FakeDesktop.TellAsync(app, "answer", new { error = tooLong }, origin));
        foreach (var bad in new[] { new { ok = true, title = "", text = "" }, new { ok = true, title = tooLong, text = "" }, new { ok = true, title = "됨", text = tooLong } })
            Assert.Equal(HttpStatusCode.BadRequest, await FakeDesktop.TellAsync(app, "result", bad, origin));
        Assert.Null(app.Services.GetRequiredService<AppRebuild>().Result);
    }
}
