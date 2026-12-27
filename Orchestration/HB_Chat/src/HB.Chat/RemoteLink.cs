using System.Text;
using System.Text.Json;

namespace HB.Chat;

/// <summary>
/// 설정 화면의 "폰 연동 하기": 이 PC의 Tailscale에서 주소 · 계정을 읽어 데이터 폴더 remote.json에 적고 <c>tailscale serve</c>를 건다. 끄기는 여기서 건 것만 되돌린다.
/// 설정 파일(Chat:Remote)에 손으로 적은 값이 있으면 그쪽을 쓰고 여기서는 바꾸지 않는다. 폰 입구는 켤 때 한 번 열므로(<see cref="RemoteGate.Open"/>) 바꾼 것은 앱을 다시 켠 뒤부터다.
/// </summary>
/// <remarks>
/// serve는 같은 포트 · 같은 경로에 있던 것을 말없이 덮고, 걸지 못해도 종료 코드 0으로 끝나거나 끝나지 않을 수 있다 (tailscale 소스) —
/// 그래서 걸기 전에 비었는지 보고, 끝난 뒤에는 종료 코드가 아니라 상태를 다시 읽어 판단한다.
/// </remarks>
public sealed class RemoteLink
{
    private const string HttpsPort = "443";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10), ServeTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };

    /// <summary>적어 둔 연동. Served = serve를 이 앱이 걸었다 (이미 걸려 있던 것이면 false — 끌 때 두고 간다).</summary>
    public sealed record Link(int Port, string Address, string Login, bool Served);

    /// <summary>연동하면 할 일 — 화면이 보여 주고, 확인한 주소 · 계정이 그대로일 때만 한다. Serve = 새로 걸어야 한다.</summary>
    public sealed record Plan(string Address, string Login, int Port, bool Serve);

    private readonly JsonFile<LinkFile> _file;
    private readonly string _urls;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Link? _atStart;
    private volatile Link? _link;

    /// <summary>설정 파일에 손으로 적은 값이 있다.</summary>
    public bool ByHand { get; }
    public string? LoadError { get; }
    public Link? Saved => _link;
    /// <summary>켤 때 읽은 것과 달라 앱을 다시 켜야 한다.</summary>
    public bool NeedsRestart => _link != _atStart;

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
        _link = _atStart = read.Value?.Link;
    }

    /// <summary>
    /// 적어 둔 연동을 설정(Chat:Remote)으로 넣는다 — 손으로 적은 값이 하나도 없을 때만. 섞으면 한쪽의 주소와 다른 쪽의 계정으로 열린다.
    /// 앱을 만들기 전, <see cref="RemoteGate.Open"/>보다 먼저 부른다.
    /// </summary>
    public static RemoteLink Load(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var byHand = new[] { "Port", "Address", "Login" }.Any(k => !string.IsNullOrWhiteSpace(config["Chat:Remote:" + k]));
        var link = new RemoteLink(Path.Combine(new ChatOptions { DataDir = config["Chat:DataDir"] }.DataFolder, "remote.json"), byHand, config["urls"] ?? "");
        if (!byHand && link.Saved is { } saved)
            config.AddInMemoryCollection([new("Chat:Remote:Port", saved.Port.ToString()), new("Chat:Remote:Address", saved.Address), new("Chat:Remote:Login", saved.Login)]);
        return link;
    }

    /// <summary>지금 연동할 수 있으면 할 일, 아니면 모자란 것 한 줄. 아무것도 바꾸지 않는다.</summary>
    public async Task<(Plan? Plan, string? Why)> LookAsync(CancellationToken ct)
    {
        if (ByHand) return (null, "설정 파일(appsettings.local.json)의 Chat:Remote에 적은 값을 쓰고 있어요 — 그 값을 지워야 여기서 연동할 수 있어요.");
        if (LoadError is not null) return (null, _file.Refusal(LoadError));
        if (_link is not null) return (null, "이미 연동했어요.");
        if (_atStart is not null) return (null, "방금 연동을 껐어요 — 앱을 다시 켠 뒤에 연동해 주세요.");
        if (Exe() is not { } exe) return (null, "이 PC에 Tailscale이 깔려 있지 않아요 — 깔고 로그인한 뒤에 다시 눌러 주세요.");
        var (me, why) = await MeAsync(exe, ct);
        if (me is null) return (null, why);
        if (RemoteGate.WhyInvalid(Port.ToString(), me.Address, me.Login, _urls, out _, out _) is { } invalid) return (null, $"이 PC에서는 연동할 수 없어요 — {invalid}");
        var (serve, unread) = await ServeAsync(exe, me.Host, Port, ct);
        if (serve is null) return (null, unread);
        if (serve is { Used: true, OnlyOurs: false })
            return (null, "Tailscale serve가 이 PC의 주소(443)를 이미 다른 데 쓰고 있어요 — 덮지 않게 멈췄어요. PC에서 tailscale serve status로 보고 비운 뒤에 다시 눌러 주세요.");
        var busy = RemoteGate.Hold(Port, out var held);
        held?.Dispose();
        return busy is null ? (new(me.Address, me.Login, Port, Serve: !serve.Used), null) : (null, $"다른 프로그램이 쓰는 중일 수 있어요 — {busy}");
    }

    /// <summary>연동한다. 까닭(null이면 됨). 화면이 보여 준 주소 · 계정과 지금이 다르면 하지 않는다. 걸지 못하면 적은 것을 되돌린다.</summary>
    public async Task<string?> TurnOnAsync(string? address, string? login)
    {
        // 화면을 떠나도 끝까지 한다 — 중간에 끊으면 반만 된 채로 남는다
        await _one.WaitAsync();
        try
        {
            var (plan, why) = await LookAsync(CancellationToken.None);
            if (plan is null) return why;
            if (plan.Address != address || plan.Login != login) return "그 사이 Tailscale 주소나 계정이 바뀌었어요 — 다시 눌러 확인해 주세요.";
            if (Exe() is not { } exe) return "Tailscale을 찾지 못했어요.";
            if (Save(new(plan.Port, plan.Address, plan.Login, plan.Serve)) is { } unsaved) return unsaved;
            if (!plan.Serve) return null;

            var host = new Uri(plan.Address).Host;
            var (_, output) = await Run(new(exe, ["serve", "--bg", $"--https={HttpsPort}", Target(plan.Port)]), ServeTimeout, CancellationToken.None);
            var (now, unread) = await ServeAsync(exe, host, plan.Port, CancellationToken.None);
            if (now is { OnlyOurs: true }) return null;

            if (now is { RootOurs: true }) await OffAsync(exe);
            var kept = Save(null);
            return $"tailscale serve를 걸지 못했어요 — {Said(output)} Tailscale 관리 화면의 DNS에서 HTTPS 인증서(HTTPS Certificates)를 켰는지 보세요." + (now is null ? $" 걸렸는지도 확인하지 못했어요 ({unread})" : "") + (kept is null ? "" : $" 적어 둔 것도 되돌리지 못했어요 ({kept})");
        }
        finally { _one.Release(); }
    }

    /// <summary>연동을 끈다. Error가 있으면 그대로 둔 것이고, Note는 끄기는 했지만 두고 간 것.</summary>
    public async Task<(string? Error, string? Note)> TurnOffAsync()
    {
        await _one.WaitAsync();
        try
        {
            if (LoadError is not null) return (_file.Refusal(LoadError), null);
            if (_link is not { } link) return ("여기서 연동한 것이 없어요.", null);
            string? note = null;
            if (!link.Served) note = "tailscale serve는 연동하기 전부터 걸려 있던 것이라 그대로 뒀어요.";
            else if (Exe() is not { } exe) note = "Tailscale을 찾지 못해 tailscale serve는 끄지 못했어요.";
            else
            {
                var (me, why) = await MeAsync(exe, CancellationToken.None);
                if (me is null) return (why, null);
                if (me.Address != link.Address) note = "연동한 때와 Tailscale 주소가 달라 그때 건 tailscale serve는 건드리지 않았어요.";
                else
                {
                    var (serve, unread) = await ServeAsync(exe, me.Host, link.Port, CancellationToken.None);
                    if (serve is null) return (unread, null);
                    if (!serve.RootOurs) note = "그 사이 tailscale serve가 바뀌어 있어 건드리지 않았어요.";
                    else
                    {
                        var output = await OffAsync(exe);
                        (serve, unread) = await ServeAsync(exe, me.Host, link.Port, CancellationToken.None);
                        if (serve is null) return (unread, null);
                        if (serve.RootOurs) return ($"tailscale serve를 끄지 못했어요 — {Said(output)}", null);
                    }
                }
            }
            return Save(null) is { } unsaved ? (unsaved, null) : (null, note);
        }
        finally { _one.Release(); }
    }

    private string? Save(Link? link)
    {
        if (_file.TryWrite(new() { Link = link }) is { } error) return error;
        _link = link;
        return null;
    }

    private static string Target(int port) => $"http://127.0.0.1:{port}";

    /// <summary>경로를 적지 않으면 그 포트에 걸린 것이 모두 지워진다.</summary>
    private async Task<string> OffAsync(string exe) =>
        (await Run(new(exe, ["serve", $"--https={HttpsPort}", "--set-path=/", "off"]), ServeTimeout, CancellationToken.None)).Output;

    /// <summary>명령이 남긴 글의 첫머리.</summary>
    private static string Said(string output)
    {
        var said = string.Join(' ', output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return said.Length > 200 ? said[..200] + "…" : said.Length > 0 ? said : "아무 말 없이 끝났어요.";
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

    /// <summary>이 PC 주소의 443에 걸린 것. Used = 무엇이든 걸려 있다, RootOurs = 맨 위 경로가 우리 포트, OnlyOurs = 그것뿐이고 인터넷에 열지도 않았다.</summary>
    private sealed record Serve(bool Used, bool RootOurs, bool OnlyOurs);

    private Task<(Serve? Value, string? Why)> ServeAsync(string exe, string host, int port, CancellationToken ct) =>
        ReadAsync<Serve>(exe, ["serve", "status", "--json"], root => (InServe(root, host, port), null), ct);

    private static Serve InServe(JsonElement config, string host, int port)
    {
        if (config.ValueKind == JsonValueKind.Null) return new(false, false, false);
        var tcp = Items(config, "TCP").Where(p => p.Name == HttpsPort).Select(p => p.Value).ToList();
        var web = Items(config, "Web").Where(p => p.Name.EndsWith(":" + HttpsPort, StringComparison.Ordinal)).ToList();
        var funnel = Items(config, "AllowFunnel").Any(p => p.Name.EndsWith(":" + HttpsPort, StringComparison.Ordinal) && p.Value.ValueKind == JsonValueKind.True);
        // 터미널에서 잠깐 켜 둔 것 (--bg 없이) — 세션마다 같은 모양
        var passing = Items(config, "Foreground").Any(p => InServe(p.Value, host, port).Used);
        var handlers = web.Where(p => p.Name.Equals($"{host}:{HttpsPort}", StringComparison.OrdinalIgnoreCase)).SelectMany(p => Items(p.Value, "Handlers")).ToList();
        var root = tcp.Any(t => t.TryGetProperty("HTTPS", out var on) && on.ValueKind == JsonValueKind.True)
            && handlers.Any(h => h.Name == "/" && h.Value.TryGetProperty("Proxy", out var to) && to.GetString() == Target(port));
        return new(tcp.Count > 0 || web.Count > 0 || funnel || passing, root, root && handlers.Count == 1 && web.Count == 1 && !funnel && !passing);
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
