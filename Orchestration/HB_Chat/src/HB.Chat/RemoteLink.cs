using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace HB.Chat;

/// <summary>
/// 설정 화면의 "폰 연동 하기": 이 PC의 Tailscale에서 주소 · 계정을 읽어 데이터 폴더 remote.json에 적고 <c>tailscale serve</c>를 건다. 끄기는 여기서 건 것만 되돌린다.
/// 설정(Chat:Remote)이 적혀 있으면 그쪽을 쓰고 여기서는 바꾸지 않는다. 폰 입구는 켤 때 한 번 열므로(<see cref="RemoteGate.Open"/>) 바꾼 것은 앱을 다시 켠 뒤부터다.
/// </summary>
/// <remarks>
/// serve는 같은 포트 · 같은 경로에 있던 것을 말없이 덮고, 걸지 못해도 종료 코드 0으로 끝나거나 끝나지 않을 수 있다 (tailscale 소스) —
/// 그래서 걸기 전에 비었는지 보고, 끝난 뒤에는 종료 코드가 아니라 상태를 다시 읽어 판단한다.
/// </remarks>
public sealed class RemoteLink : IDisposable
{
    private const string HttpsPort = "443";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10), ServeTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// 적어 둔 연동. Served = serve를 이 앱이 걸었다 (이미 걸려 있던 것이면 false — 끌 때 두고 간다).
    /// On이 false면 연동한 것이 아니라 걸다 만 것 · 풀지 못한 것 — 입구는 열지 않지만, 남은 serve가 이 앱의 것임을 다음에 연동할 때 알아본다.
    /// </summary>
    public sealed record Link(int Port, string Address, string Login, bool Served, bool On);

    /// <summary>연동하면 할 일 — 화면이 보여 주고, 확인한 주소 · 계정이 그대로일 때만 한다. Serve = 새로 걸어야 한다.</summary>
    public sealed record Plan(string Address, string Login, int Port, bool Serve);

    private readonly JsonFile<LinkFile> _file;
    private readonly string _urls;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Link? _atStart;
    private volatile Link? _link;
    private Socket? _held;

    /// <summary>설정(Chat:Remote)이 적혀 있다 — 빈 값도: 같은 데이터 폴더에서 앱을 하나 더 띄울 때 빈 값으로 입구를 끈다.</summary>
    public bool ByHand { get; internal set; }
    public string? LoadError { get; }
    public Link? Saved => On(_link);
    /// <summary>켤 때 읽은 것과 달라 앱을 다시 켜야 한다.</summary>
    public bool NeedsRestart => !ByHand && Saved != _atStart;
    /// <summary>연동을 끌 때 열어 둔 입구를 그 자리에서 닫는다 — 앱을 다시 켤 때까지 폰이 들어오지 않게.</summary>
    internal Action? CloseEntrance { get; set; }
    private static Link? On(Link? link) => link is { On: true } ? link : null;

    /// <summary>tailscale 실행 파일 — 정해진 설치 자리에서만 찾는다 (PATH에 끼워 넣은 것을 돌리지 않게).</summary>
    internal Func<string?> Exe { get; set; } = () =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe") is var exe && File.Exists(exe) ? exe : null;
    /// <summary>폰 입구가 쓸 포트.</summary>
    internal int Port { get; set; } = 5390;
    internal CliTools.Runner Run { get; set; } = CliTools.RunProcessAsync;

    /// <param name="urls">이 앱의 주소 — 폰 포트와 겹치는지 본다.</param>
    public RemoteLink(string path, bool byHand, string urls)
    {
        (_file, ByHand, _urls) = (new(path, Json, version: 1), byHand, urls);
        var read = _file.Read(patient: true);
        LoadError = read.Error;
        _link = read.Value?.Link;
        _atStart = On(_link);
    }

    /// <summary>
    /// 적어 둔 연동을 설정(Chat:Remote)으로 넣는다 — 설정에 하나도 적혀 있지 않을 때만. 섞으면 한쪽의 주소와 다른 쪽의 계정으로 열린다.
    /// 앱을 만들기 전, <see cref="RemoteGate.Open"/>보다 먼저 부른다.
    /// </summary>
    public static RemoteLink Load(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var byHand = new[] { "Port", "Address", "Login" }.Any(k => config["Chat:Remote:" + k] is not null);
        var link = new RemoteLink(Path.Combine(new ChatOptions { DataDir = config["Chat:DataDir"] }.DataFolder, "remote.json"), byHand, config["urls"] ?? "");
        if (!byHand && link.Saved is { } saved)
            config.AddInMemoryCollection([new("Chat:Remote:Port", saved.Port.ToString()), new("Chat:Remote:Address", saved.Address), new("Chat:Remote:Login", saved.Login)]);
        return link;
    }

    /// <summary>지금 연동할 수 있으면 할 일, 아니면 모자란 것 한 줄. 아무것도 바꾸지 않는다.</summary>
    public async Task<(Plan? Plan, string? Why)> LookAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try { return await SeeAsync(ct); }
        finally { _one.Release(); }
    }

    private async Task<(Plan? Plan, string? Why)> SeeAsync(CancellationToken ct)
    {
        if (ByHand) return (null, ByHandWhy);
        if (LoadError is not null) return (null, _file.Refusal(LoadError));
        if (Saved is not null) return (null, "이미 연동했어요.");
        if (_atStart is not null) return (null, "방금 연동을 껐어요 — 앱을 다시 켠 뒤에 연동해 주세요.");
        if (Exe() is not { } exe) return (null, "이 PC에 Tailscale이 깔려 있지 않아요 — 깔고 로그인한 뒤에 다시 눌러 주세요.");
        var (me, why) = await MeAsync(exe, ct);
        if (me is null) return (null, why);
        if (RemoteGate.WhyInvalid(Port.ToString(), me.Address, me.Login, _urls, out _, out _) is { } invalid) return (null, $"이 PC에서는 연동할 수 없어요 — {invalid}");
        var (serve, unread) = await ServeAsync(exe, me.Host, Port, ct);
        if (serve is null) return (null, unread);
        if (serve is { Used: true, OnlyOurs: false })
            return (null, "Tailscale serve가 이 PC의 주소(443)를 이미 다른 데 쓰고 있어요 — 덮지 않게 멈췄어요. PC에서 tailscale serve status로 보고 비운 뒤에 다시 눌러 주세요.");
        if (_held is null)
        {
            if (RemoteGate.Hold(Port, out var held) is { } busy) return (null, $"다른 프로그램이 쓰는 중일 수 있어요 — {busy}");
            held!.Dispose();
        }
        return (new(me.Address, me.Login, Port, Serve: !serve.Used), null);
    }

    /// <summary>연동한다. 까닭(null이면 됨). 화면이 보여 준 주소 · 계정과 지금이 다르면 하지 않는다. 걸지 못하면 되돌리고, 되돌린 것을 확인하지 못하면 기록을 남긴다.</summary>
    public async Task<string?> TurnOnAsync(string? address, string? login)
    {
        // 화면을 떠나도 끝까지 한다 — 중간에 끊으면 반만 된 채로 남는다
        await _one.WaitAsync();
        try
        {
            var (plan, why) = await SeeAsync(CancellationToken.None);
            if (plan is null) return why;
            if (plan.Address != address || plan.Login != login) return "그 사이 Tailscale 주소나 계정이 바뀌었어요 — 다시 눌러 확인해 주세요.";
            if (Exe() is not { } exe) return "Tailscale을 찾지 못했어요.";
            // 앱을 다시 켜 입구를 열 때까지 포트를 쥐고 있는다 (받지는 않음) — 그 사이 다른 프로그램이 잡으면 폰 주소가 그 프로그램으로 이어진다
            if (_held is null && RemoteGate.Hold(plan.Port, out _held) is { } busy) return busy;
            var link = new Link(plan.Port, plan.Address, plan.Login, plan.Serve || _link is { Served: true } left && left.Port == plan.Port && left.Address == plan.Address, On: false);
            if (!plan.Serve) return Save(link with { On = true });

            if (Save(link) is { } unsaved) return unsaved;
            var (_, output) = await Run(new(exe, ["serve", "--bg", $"--https={HttpsPort}", Target(plan.Port)]), ServeTimeout, CancellationToken.None);
            var (now, _) = await ServeAsync(exe, HostOf(link), plan.Port, CancellationToken.None);
            var failed = now is { OnlyOurs: true } ? Save(link with { On = true })
                : $"tailscale serve를 걸지 못했어요 — {Said(output)} Tailscale 관리 화면의 DNS에서 HTTPS 인증서(HTTPS Certificates)를 켰는지 보세요.";
            if (failed is null) return null;
            if (await ReleaseAsync(exe, link) is { } stuck) return $"{failed} 걸렸을 수도 있는 것을 풀지 못했어요 ({stuck}) — {ByHandOff}";
            Save(null);
            return failed;
        }
        finally { _one.Release(); }
    }

    /// <summary>연동을 끈다. Error가 있으면 그대로 둔 것이고, Note는 끄기는 했지만 두고 간 것. serve를 풀지 못해도 입구는 닫는다.</summary>
    public async Task<(string? Error, string? Note)> TurnOffAsync()
    {
        await _one.WaitAsync();
        try
        {
            if (ByHand) return (ByHandWhy, null);
            if (LoadError is not null) return (_file.Refusal(LoadError), null);
            if (Saved is not { } link) return ("여기서 연동한 것이 없어요.", null);
            if (Save(link with { On = false }) is { } unsaved) return (unsaved, null);
            CloseEntrance?.Invoke();
            var stuck = !link.Served ? null : Exe() is { } exe ? await ReleaseAsync(exe, link) : "Tailscale을 찾지 못했어요";
            if (stuck is not null) return (null, $"tailscale serve는 풀지 못했어요 ({stuck}) — {ByHandOff}");
            Save(null);
            return (null, link.Served ? null : "tailscale serve는 연동하기 전부터 걸려 있던 것이라 그대로 뒀어요.");
        }
        finally { _one.Release(); }
    }

    /// <summary>이 앱이 건 serve를 푼다. 풀렸거나 이미 없으면 null, 아니면 까닭.</summary>
    private async Task<string?> ReleaseAsync(string exe, Link link)
    {
        var (serve, unread) = await ServeAsync(exe, HostOf(link), link.Port, CancellationToken.None);
        if (serve is null) return unread;
        if (!serve.RootOurs) return null;
        // 끄는 명령은 PC의 지금 이름에 걸린 것을 푼다
        if (serve.OtherNames) return "이 PC의 다른 이름에도 걸린 것이 있어 건드리지 않았어요";
        // 경로를 적지 않으면 그 포트에 걸린 것이 모두 지워진다
        var (_, output) = await Run(new(exe, ["serve", $"--https={HttpsPort}", "--set-path=/", "off"]), ServeTimeout, CancellationToken.None);
        (serve, unread) = await ServeAsync(exe, HostOf(link), link.Port, CancellationToken.None);
        return serve is null ? unread : serve.RootOurs ? Said(output) : null;
    }

    public void Dispose() => _held?.Dispose();

    private const string ByHandWhy = "설정(appsettings.local.json이나 실행 인자)의 Chat:Remote를 쓰고 있어요 — 그것을 지워야 여기서 연동하거나 끌 수 있어요.";
    private const string ByHandOff = "PC에서 tailscale serve --https=443 --set-path=/ off 를 돌려 주세요.";
    private static string HostOf(Link link) => new Uri(link.Address).Host;

    private string? Save(Link? link)
    {
        if (_file.TryWrite(new() { Link = link }) is { } error) return error;
        _link = link;
        return null;
    }

    private static string Target(int port) => $"http://127.0.0.1:{port}";

    /// <summary>명령이 남긴 글의 첫머리.</summary>
    private static string Said(string output)
    {
        var said = string.Join(' ', output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return said.Length > 400 ? said[..400] + "…" : said.Length > 0 ? said : "아무 말 없이 끝났어요.";
    }

    private sealed record Me(string Host, string Login)
    {
        public string Address => "https://" + Host;
    }

    /// <summary>이 PC의 주소와 로그인한 계정.</summary>
    private Task<(Me? Value, string? Why)> MeAsync(string exe, CancellationToken ct) => ReadAsync<Me>(exe, ["status", "--json", "--peers=false"], root =>
    {
        var state = root.GetProperty("BackendState").GetString();
        if (state != "Running")
            return (null, state switch
            {
                "NeedsLogin" => "Tailscale에 로그인되어 있지 않아요 — 로그인한 뒤에 다시 눌러 주세요.",
                "NeedsMachineAuth" => "Tailscale 관리자가 이 PC를 아직 승인하지 않았어요.",
                "Stopped" => "Tailscale 연결이 꺼져 있어요 — 켠 뒤에 다시 눌러 주세요.",
                "InUseOtherUser" => "이 PC의 다른 사용자가 Tailscale을 쓰고 있어요.",
                _ => $"Tailscale이 아직 준비되지 않았어요 ({state}) — 잠시 뒤에 다시 눌러 주세요.",
            });
        var self = root.GetProperty("Self");
        if (self.TryGetProperty("Tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0)
            return (null, "이 PC는 태그로 등록되어 있어 로그인 계정이 없어요 — 내 계정으로 로그인한 PC에서만 돼요.");
        var login = root.GetProperty("User").GetProperty(self.GetProperty("UserID").GetRawText()).GetProperty("LoginName").GetString();
        var host = self.GetProperty("DNSName").GetString()?.TrimEnd('.');
        return string.IsNullOrEmpty(login) || !login.Contains('@') ? (null, "Tailscale 로그인 계정을 알아내지 못했어요.")
            : string.IsNullOrEmpty(host) ? (null, "이 PC의 Tailscale 이름이 없어요 — 관리 화면의 DNS에서 MagicDNS를 켜 주세요.")
            : (new Me(host, login), null);
    }, ct);

    /// <summary>이 PC 주소의 443에 걸린 것. Used = 무엇이든 걸려 있다, RootOurs = 맨 위 경로가 우리 포트, OnlyOurs = 그것뿐이고 인터넷에 열지도 않았다, OtherNames = 다른 이름(바꾸기 전 · 뒤의 PC 이름)에도 걸려 있다.</summary>
    private sealed record Serve(bool Used, bool RootOurs, bool OnlyOurs, bool OtherNames);

    private Task<(Serve? Value, string? Why)> ServeAsync(string exe, string host, int port, CancellationToken ct) =>
        ReadAsync<Serve>(exe, ["serve", "status", "--json"], root => (InServe(root, host, port), null), ct);

    private static Serve InServe(JsonElement config, string host, int port)
    {
        if (config.ValueKind == JsonValueKind.Null) return new(false, false, false, false);
        var tcp = Items(config, "TCP").Where(p => p.Name == HttpsPort).Select(p => p.Value).ToList();
        var web = Items(config, "Web").Where(p => p.Name.EndsWith(":" + HttpsPort, StringComparison.Ordinal)).ToList();
        var funnel = Items(config, "AllowFunnel").Any(p => p.Name.EndsWith(":" + HttpsPort, StringComparison.Ordinal) && p.Value.ValueKind == JsonValueKind.True);
        // 터미널에서 잠깐 켜 둔 것 (--bg 없이) — 세션마다 같은 모양
        var passing = Items(config, "Foreground").Any(p => InServe(p.Value, host, port).Used);
        var handlers = web.Where(p => p.Name.Equals($"{host}:{HttpsPort}", StringComparison.OrdinalIgnoreCase)).SelectMany(p => Items(p.Value, "Handlers")).ToList();
        var root = tcp.Any(t => t.TryGetProperty("HTTPS", out var on) && on.ValueKind == JsonValueKind.True)
            && handlers.Any(h => h.Name == "/" && h.Value.TryGetProperty("Proxy", out var to) && to.GetString() == Target(port));
        return new(tcp.Count > 0 || web.Count > 0 || funnel || passing, root, root && handlers.Count == 1 && web.Count == 1 && !funnel && !passing, web.Count > 1);
    }

    private static IEnumerable<JsonProperty> Items(JsonElement from, string name) =>
        from.TryGetProperty(name, out var found) && found.ValueKind != JsonValueKind.Null ? found.EnumerateObject() : [];

    /// <summary>읽는 명령 하나. 모양이 다르면 짐작하지 않고 까닭을 준다. 답에는 계정 · 기기 정보가 있어 어디에도 남기지 않는다.</summary>
    private async Task<(T? Value, string? Why)> ReadAsync<T>(string exe, IReadOnlyList<string> args, Func<JsonElement, (T?, string?)> read, CancellationToken ct) where T : class
    {
        var (code, output) = await Run(new(exe, args), ReadTimeout, ct);
        if (code != 0) return (null, "Tailscale이 답하지 않아요 — Tailscale이 켜져 있는지 보고 다시 눌러 주세요.");
        try
        {
            // 뒤에 경고 글(표준 오류)이 붙을 수 있어 첫 값만 읽는다
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(output));
            using var doc = JsonDocument.ParseValue(ref reader);
            return read(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return (null, $"Tailscale의 답을 알아보지 못했어요 (tailscale {string.Join(' ', args.TakeWhile(a => !a.StartsWith('-')))}) — Tailscale 판이 다를 수 있어 멈췄어요.");
        }
    }

    private sealed class LinkFile
    {
        public int Version { get; set; } = 1;
        public Link? Link { get; set; }
    }
}
