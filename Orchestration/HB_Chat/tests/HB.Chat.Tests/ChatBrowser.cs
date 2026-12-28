using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Chat;

namespace HB.Chat.Tests;

/// <summary>
/// 화면 시험용 브라우저: 설치된 Chrome(없으면 Edge)을 화면 없이 · 임시 프로필로 띄우고
/// 앱의 <see cref="CdpClient"/>로 조종한다 — npm · Playwright 없이. 시험 클래스마다 한 번 띄우고(IClassFixture), 시험마다 새 탭(<see cref="OpenAsync"/>).
/// 브라우저가 없는 PC면 <see cref="Available"/>가 false — 시험은 그냥 돌아간다(AgentBrowserTests와 같은 방식, xUnit 2라 통과로 보인다).
/// 띄우기 · 연결이 실패하면 그 시험 클래스는 실패한다(건너뛰지 않음).
/// </summary>
public sealed class ChatBrowser : IAsyncLifetime
{
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "hbchat-chrome-" + Guid.NewGuid().ToString("N")[..12]);
    private Process? _process;
    private CdpClient? _root;
    private int _port;

    public bool Available => _root is not null;
    /// <summary>더 붙일 실행 인자.</summary>
    public string[] Arguments { get; init; } = [];

    public async Task InitializeAsync()
    {
        if (AgentBrowser.FindInstalled() is not { } exe) return;
        try
        {
            await LaunchAsync(exe);
        }
        catch
        {
            // 띄운 브라우저 · 프로필을 남기지 않는다 — xUnit 2가 초기화에서 던진 픽스처를 정리하는지에 기대지 않는다 (지휘자 K1)
            await DisposeAsync();
            throw;
        }
    }

    private async Task LaunchAsync(string exe)
    {
        Directory.CreateDirectory(_profile);
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // 시험 앱은 빈 포트를 받는데, PC의 포트 범위에 따라 Chrome이 막는 포트(6665 등)가 걸릴 수 있다 — explicitly-allowed-ports로 연다
        // NativeNotifications를 끄면 알림이 이 브라우저 안에만 뜬다 — 켜 두면 시험이 진짜 Windows 알림을 띄우고, PC의 Chrome 알림 설정에 따라 떨어진다
        foreach (var a in (string[])["--headless=new", "--remote-debugging-port=0", "--user-data-dir=" + _profile, "--no-first-run",
                     "--no-default-browser-check", "--disable-extensions", "--disable-features=NativeNotifications", "--explicitly-allowed-ports=" + string.Join(",", AgentBrowserTests.UnsafePorts), "--window-size=1280,800", .. Arguments, "about:blank"])
            info.ArgumentList.Add(a);
        _process = Process.Start(info) ?? throw new InvalidOperationException("브라우저를 띄우지 못했습니다.");
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        // DevToolsActivePort: 첫 줄 포트, 둘째 줄 브라우저 연결 경로 (지휘자 브라우저와 같다)
        var portFile = Path.Combine(_profile, "DevToolsActivePort");
        var sw = Stopwatch.StartNew();
        string[] lines = [];
        while (sw.Elapsed < TimeSpan.FromSeconds(15) && !_process.HasExited)
        {
            try { lines = File.Exists(portFile) ? await File.ReadAllLinesAsync(portFile) : []; }
            catch (IOException) { lines = []; }
            if (lines.Length >= 2) break;
            await Task.Delay(50);
        }
        if (lines.Length < 2 || !int.TryParse(lines[0], out _port)) throw new InvalidOperationException("브라우저 디버깅 포트를 읽지 못했습니다.");
        _root = new CdpClient();
        await _root.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}{lines[1]}"), default);
    }

    /// <summary>새 탭에서 주소를 열고 <paramref name="ready"/> 요소가 그려질 때까지 기다린다. <paramref name="init"/>은 화면 스크립트보다 먼저 도는 글.</summary>
    public async Task<ChatPage> OpenAsync(Uri url, int width, int height, string ready, string? init = null)
    {
        if (_root is null) throw new InvalidOperationException("브라우저가 없습니다.");
        var target = (string)(await _root.CallAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!;
        var cdp = new CdpClient();
        var page = new ChatPage(cdp, async () =>
        {
            await cdp.DisposeAsync();
            try { await _root.CallAsync("Target.closeTarget", new JsonObject { ["targetId"] = target }); } catch (Exception ex) when (ex is CdpException or InvalidOperationException or OperationCanceledException) { }
        }, _port, target);
        try
        {
            await cdp.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/devtools/page/{target}"), default);
            await cdp.CallAsync("Runtime.enable");
            await cdp.CallAsync("Log.enable");
            await cdp.CallAsync("Page.enable");
            await page.ResizeAsync(width, height);
            if (init is not null) await cdp.CallAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = init });
            await cdp.CallAsync("Page.navigate", new JsonObject { ["url"] = url.ToString() });
            await page.WaitForAsync($"document.readyState === 'complete' && !!document.querySelector({JsonSerializer.Serialize(ready)})", ready);
            return page;
        }
        catch
        {
            await page.DisposeAsync(); // 탭 · 연결 · 앱으로 가는 SSE를 남기지 않는다 (c8752a0b82 C4)
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (_root is not null) await _root.DisposeAsync();
        _root = null;
        if (_process is not null)
        {
            try { _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _process.Dispose();
            _process = null;
        }
        ChatApp.DeleteFolder(_profile); // 렌더러 · GPU 자식이 프로필을 잠깐 더 잡고 있을 수 있다 — 다시 시도
    }
}

/// <summary>탭 하나: 스크립트 실행 · 조건 기다리기 · 콘솔 오류 모음 (시험 끝에 <see cref="Errors"/>가 비어 있어야 한다).</summary>
public sealed class ChatPage : IAsyncDisposable
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 턴 끝을 기다리는 시간 — 한 턴에 Windows PowerShell 시작 + 가짜 claude + 끝 처리 + 새 말 받기가 들어가고, 시험이 병렬로 돌아 PC가 바쁘면
    /// PowerShell 시작이 수 초 걸릴 수 있다 (c8752a0b82 C5).
    /// </summary>
    public static readonly TimeSpan TurnWait = TimeSpan.FromSeconds(60);
    private readonly CdpClient _cdp;
    private readonly Func<Task> _close;
    private readonly int _port;
    private readonly string _targetId;
    private readonly List<string> _errors = [];

    internal ChatPage(CdpClient cdp, Func<Task> close, int port, string targetId)
    {
        _cdp = cdp;
        _close = close;
        _port = port;
        _targetId = targetId;
        cdp.Event += (method, p) =>
        {
            var error = method switch
            {
                "Runtime.exceptionThrown" => "예외: " + (p?["exceptionDetails"]?["exception"]?["description"] ?? p?["exceptionDetails"]?["text"])?.ToString(),
                "Runtime.consoleAPICalled" when (string?)p?["type"] == "error" => "console.error: " + p?["args"]?.ToJsonString(),
                // 브라우저가 저절로 묻는 favicon.ico는 뺀다 (앱에 아이콘 파일이 없어 404 — 화면 스크립트와 무관, 실측)
                "Log.entryAdded" when (string?)p?["entry"]?["level"] == "error" && !((string?)p?["entry"]?["url"] ?? "").EndsWith("/favicon.ico", StringComparison.Ordinal)
                    => "로그: " + (string?)p?["entry"]?["text"] + " " + (string?)p?["entry"]?["url"],
                _ => null,
            };
            // 대화 상자(alert · confirm)는 화면 없는 브라우저에서 스크립트 실행을 막는다 — 오류로 남기고 닫는다 (c8752a0b82 C3, AgentBrowser와 같은 방식).
            // 이벤트는 읽기 스레드라 명령은 넘겨서 보낸다
            if (method == "Page.javascriptDialogOpening")
            {
                error = $"대화 상자({(string?)p?["type"]}): {(string?)p?["message"]}";
                _ = Task.Run(async () =>
                {
                    try { await cdp.CallAsync("Page.handleJavaScriptDialog", new JsonObject { ["accept"] = false }); }
                    catch (Exception ex) when (ex is CdpException or InvalidOperationException or OperationCanceledException) { }
                });
            }
            if (error is not null) lock (_errors) _errors.Add(error);
        };
    }

    /// <summary>페이지 예외 · console.error · 브라우저 오류 로그(불러오기 실패 · CSP 위반 등).</summary>
    public IReadOnlyList<string> Errors { get { lock (_errors) return [.. _errors]; } }

    /// <summary>오류가 없어야 — 있으면 전부 메시지에 (Assert.Empty는 앞부분만 보인다).</summary>
    /// <param name="removed">시험이 지운 방 — 지우기 전에 보낸 요청이 지운 뒤에 닿으면 404가 맞으므로 그 방 주소의 404는 세지 않는다.</param>
    public void AssertNoErrors(string? removed = null)
    {
        var errors = Errors.Where(e => removed is null || !e.Contains(" 404 ") || !e.Contains(removed)).ToList();
        Assert.True(errors.Count == 0, "페이지 오류:\n" + string.Join("\n", errors) + "\n서버 오류:\n" + string.Join("\n", ChatApp.ServerErrors));
    }

    /// <summary>식을 실행해 값을 받는다 (Promise면 기다린다). 페이지에서 던지면 시험 실패.</summary>
    public async Task<JsonNode?> EvalAsync(string expression)
    {
        var r = await _cdp.CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true });
        if (r["exceptionDetails"] is { } ex)
            throw new InvalidOperationException($"페이지 스크립트 실패: {ex["exception"]?["description"] ?? ex["text"]}\n식: {expression}");
        return r["result"]?["value"];
    }

    public async Task<T> EvalAsync<T>(string expression) =>
        (await EvalAsync(expression)) is { } v ? v.GetValue<T>() : throw new InvalidOperationException("값이 없습니다: " + expression);

    /// <summary>진짜 Esc 누름 — 스크립트가 만든 이벤트로는 창(dialog)이 닫히지 않는다.</summary>
    public Task PressEscapeAsync() => PressAsync("Escape", 27);
    /// <summary>진짜 Tab 누름 — 초점이 다음 자리로 옮겨 간다.</summary>
    public Task PressTabAsync() => PressAsync("Tab", 9);
    /// <summary>진짜 Enter 누름 — 화면이 막지 않으면 입력칸에 줄이 바뀐다.</summary>
    public Task PressEnterAsync() => PressAsync("Enter", 13, "\r");

    /// <summary>진짜 마우스 — 끌어 놓기(drag)와 pointer capture는 스크립트가 만든 이벤트로는 돌지 않는다. type은 mousePressed · mouseMoved · mouseReleased.</summary>
    public Task MouseAsync(string type, double x, double y, bool right = false, bool shift = false) =>
        _cdp.CallAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = right ? "right" : "left", ["buttons"] = type == "mouseReleased" ? 0 : right ? 2 : 1, ["clickCount"] = 1, ["modifiers"] = shift ? 8 : 0 });

    /// <summary>키보드의 메뉴 키 — 초점 자리에서 우클릭 메뉴를 연다.</summary>
    public Task PressMenuKeyAsync() => PressAsync("ContextMenu", 93);

    /// <summary>진짜 Enter를 길게 — 뗄 때까지 자동 반복이 세 번 더 온다.</summary>
    public async Task HoldEnterAsync()
    {
        for (var i = 0; i < 4; i++) await KeyAsync("keyDown", "Enter", 13, "\r", repeat: i > 0);
        await KeyAsync("keyUp", "Enter", 13);
    }

    private async Task PressAsync(string key, int code, string text = "")
    {
        await KeyAsync("keyDown", key, code, text);
        await KeyAsync("keyUp", key, code);
    }

    private Task KeyAsync(string type, string key, int code, string text = "", bool repeat = false) =>
        _cdp.CallAsync("Input.dispatchKeyEvent", new JsonObject { ["type"] = type, ["key"] = key, ["code"] = key, ["text"] = text, ["windowsVirtualKeyCode"] = code, ["nativeVirtualKeyCode"] = code, ["autoRepeat"] = repeat });

    /// <summary>폰처럼 손가락으로 쓰는 화면으로 바꾼다.</summary>
    public async Task TouchAsync()
    {
        await _cdp.CallAsync("Emulation.setTouchEmulationEnabled", new JsonObject { ["enabled"] = true });
        await WaitForAsync("matchMedia('(pointer: coarse)').matches", "손가락 화면");
    }

    private string? _fingerprint;

    /// <summary>폰처럼 지문이 있는 기기로 바꾼다 — 지문 창이 뜨면 바로 통과한다 (<see cref="FingerprintPassesAsync"/>로 막는다). 열쇠는 구글 계정에 저장된 것으로 한다.</summary>
    public async Task FingerprintAsync()
    {
        await _cdp.CallAsync("Emulation.setFocusEmulationEnabled", new JsonObject { ["enabled"] = true }); // 다른 탭이 앞에 있어도 지문 창이 뜨게
        await _cdp.CallAsync("WebAuthn.enable");
        _fingerprint = (string)(await _cdp.CallAsync("WebAuthn.addVirtualAuthenticator", new JsonObject
        {
            ["options"] = new JsonObject
            {
                ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true, ["hasUserVerification"] = true, ["isUserVerified"] = true,
                ["automaticPresenceSimulation"] = true, ["defaultBackupEligibility"] = true, ["defaultBackupState"] = true,
            },
        }))["authenticatorId"]!;
    }

    public Task FingerprintPassesAsync(bool passes) =>
        _cdp.CallAsync("WebAuthn.setUserVerified", new JsonObject { ["authenticatorId"] = _fingerprint, ["isUserVerified"] = passes });

    /// <summary>이 주소의 알림을 허용한다 (사용자가 권한 창에서 허용을 누른 것).</summary>
    public Task AllowNoticesAsync(string origin) =>
        _cdp.CallAsync("Browser.grantPermissions", new JsonObject { ["origin"] = origin, ["permissions"] = new JsonArray("notifications") });

    /// <summary>
    /// 서비스 워커에 내용 없는 푸시 신호를 times번 잇달아 주고, 워커가 모두 처리할 때까지 기다린다 — 푸시 서버를 거치지 않고.
    /// 알림을 띄우는 도중에 떠 있는 목록을 물으면(getNotifications) Chrome이 그 알림을 닫힌 것으로 보고 지운다.
    /// </summary>
    public async Task PushAsync(string origin, int times = 1)
    {
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var done = new SemaphoreSlim(0);
        void See(string method, JsonNode? p)
        {
            if (method == "BackgroundService.backgroundServiceEventReceived" && (string?)p!["backgroundServiceEvent"]!["eventName"] == "Push event completed") done.Release();
            if (method != "ServiceWorker.workerRegistrationUpdated") return;
            foreach (var r in p!["registrations"]!.AsArray())
                if ((string)r!["scopeURL"]! == origin + "/" && !(bool)r["isDeleted"]!) found.TrySetResult((string)r["registrationId"]!);
        }
        _cdp.Event += See;
        try
        {
            await _cdp.CallAsync("ServiceWorker.enable");
            var id = await found.Task.WaitAsync(DefaultWait);
            await _cdp.CallAsync("BackgroundService.startObserving", new JsonObject { ["service"] = "pushMessaging" });
            await _cdp.CallAsync("BackgroundService.setRecording", new JsonObject { ["shouldRecord"] = true, ["service"] = "pushMessaging" });
            await Task.WhenAll(Enumerable.Range(0, times).Select(_ => _cdp.CallAsync("ServiceWorker.deliverPushMessage", new JsonObject { ["origin"] = origin, ["registrationId"] = id, ["data"] = "" })));
            for (var i = 0; i < times; i++) Assert.True(await done.WaitAsync(DefaultWait), $"푸시 신호 {times}개 가운데 {i}개만 처리됨");
            await _cdp.CallAsync("ServiceWorker.disable");
        }
        finally { _cdp.Event -= See; }
    }

    /// <summary>망을 끊거나 다시 잇는다 — 새 요청만 막히고 이미 열린 연결은 그대로다.</summary>
    public async Task OfflineAsync(bool offline)
    {
        await _cdp.CallAsync("Network.enable");
        await _cdp.CallAsync("Network.emulateNetworkConditions", new JsonObject { ["offline"] = offline, ["latency"] = 0, ["downloadThroughput"] = -1, ["uploadThroughput"] = -1 });
    }

    /// <summary>조건 식이 참이 될 때까지 (고정 대기 없이). 시간이 넘으면 방 칸 HTML 앞부분을 실패 메시지에 붙인다.</summary>
    public async Task WaitForAsync(string condition, string what, TimeSpan? timeout = null)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (await EvalAsync($"!!({condition})") is { } v && v.GetValue<bool>()) return;
            if (sw.Elapsed > (timeout ?? DefaultWait))
            {
                var html = (await EvalAsync("(document.querySelector('#pane') || document.body)?.outerHTML.slice(0, 3000)"))?.ToString();
                throw new TimeoutException($"{what}: {(timeout ?? DefaultWait).TotalSeconds}초 안에 되지 않았습니다 ({condition}).\n오류: {string.Join(" | ", Errors)}\n화면: {html}");
            }
            await Task.Delay(50);
        }
    }

    /// <summary>지금 화면을 PNG로 저장 (실패 조사용).</summary>
    public async Task ScreenshotAsync(string path)
    {
        var shot = await _cdp.CallAsync("Page.captureScreenshot", new JsonObject { ["format"] = "png" });
        await File.WriteAllBytesAsync(path, Convert.FromBase64String((string)shot["data"]!));
    }

    /// <summary>틀을 못 찾았을 때의 틀 목록 (실패 메시지용).</summary>
    public string? LastFrameTree { get; private set; }

    /// <summary>
    /// 창 크기 바꾸기 (미니 창 · 좁은 창 흉내). 화면이 새 너비를 알아챌 때까지 기다린다 — CSS는 바로 바뀌어도 matchMedia 알림은 다음 화면 그리기에 오므로,
    /// 그 사이에 누르면 화면 스크립트는 아직 옛 너비로 안다. 안 보이는 탭은 그리기가 멈추므로 2초까지만.
    /// </summary>
    public async Task ResizeAsync(int width, int height)
    {
        await _cdp.CallAsync("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = width, ["height"] = height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
        await EvalAsync($$"""
            new Promise(done => {
              let next;
              const giveUp = setTimeout(() => { cancelAnimationFrame(next); done(); }, 2000);
              const see = () => next = requestAnimationFrame(innerWidth === {{width}} ? () => setTimeout(() => { clearTimeout(giveUp); done(); }) : see);
              next = requestAnimationFrame(see);
            })
            """);
    }

    /// <summary>
    /// 격리 틀(srcdoc, 다른 출처라 페이지 스크립트로는 안을 못 봄) 안에서 식을 실행한다. Chrome은 sandbox 틀을 따로 떨어진 대상(OOPIF)으로 띄워
    /// 페이지의 틀 목록에 없다(실측) — 디버깅 목록에서 이 탭에 딸린 iframe 대상을 찾아 거기에 붙는다. 틀은 index번째 (srcdoc만 셈). 아직 없거나 막 생겨 문서가 비어 있으면 null.
    /// 틀 안 예외는 이 탭의 <see cref="Errors"/>에 잡히지 않는다 (다른 대상).
    /// </summary>
    public async Task<JsonNode?> EvalInFrameAsync(string expression, int index = 0)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var targets = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{_port}/json/list"))!.AsArray();
        var frames = targets.Where(t => (string?)t?["type"] == "iframe" && (string?)t?["parentId"] == _targetId
            && ((string?)t?["url"])?.StartsWith("about:srcdoc", StringComparison.Ordinal) == true).ToList();
        if (index >= frames.Count) { LastFrameTree = targets.ToJsonString(); return null; }
        await using var frame = new CdpClient();
        await frame.ConnectAsync(new Uri((string)frames[index]!["webSocketDebuggerUrl"]!), default);
        // 틀이 막 생긴 순간에는 documentElement가 아직 없다(실측) — 그때 식을 돌리면 null을 읽다 던진다
        var born = await frame.CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = "!!document.documentElement", ["returnByValue"] = true });
        if (born["result"]?["value"]?.GetValue<bool>() != true) return null;
        var r = await frame.CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true });
        if (r["exceptionDetails"] is { } ex) throw new InvalidOperationException($"틀 안 스크립트 실패: {ex["exception"]?["description"] ?? ex["text"]}\n식: {expression}");
        return r["result"]?["value"];
    }

    public async ValueTask DisposeAsync() => await _close();
}
