using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace HB.Chat;

/// <summary>
/// 폰 입구로 들어올 수 있는 기기 · 로그인 · 알림 받을 곳 · 폰에 보일 이 PC의 이름 (데이터 폴더 remote-devices.json) · 등록 번호 (메모리만 — 앱을 다시 켜면 버린다).
/// 로그인 · 알림은 쿠키 값의 해시만 적는다. 파일을 읽지 못하면 덮지 않고, 아무도 들어오지 못한다.
/// </summary>
public sealed class RemoteDevices
{
    internal const int MaxName = 40;
    /// <summary>홈 화면 아이콘 아래에 보일 만큼.</summary>
    internal const int MaxPcName = 12;
    internal const string NoName = "이름 없는 기기";
    /// <summary>번호를 이만큼 틀리면 버린다.</summary>
    internal const int MaxMisses = 5;
    internal static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };

    private readonly Lock _lock = new();
    private readonly JsonFile<DeviceFile> _file;
    private List<Device> _devices = [];
    private List<Login> _logins = [];
    private List<PushTarget> _pushes = [];
    private byte[]? _pushKey;
    private string? _pcName;
    private PairingCode? _code;
    private int _misses;

    /// <summary>한 번 들어오면 가는 시간. 쓰는 동안 늘어나지 않는다.</summary>
    internal TimeSpan LoginLife { get; set; } = TimeSpan.FromHours(12);
    internal Func<DateTimeOffset> Clock { get; }

    public string? LoadError { get; }

    /// <summary>이름을 적지 않은 PC의 이름 — 폰 주소의 앞부분 (Tailscale의 PC 이름).</summary>
    internal string DefaultPcName { get; }

    public RemoteDevices(string path, Func<DateTimeOffset>? clock = null, string defaultPcName = "")
    {
        Clock = clock ?? (() => DateTimeOffset.Now);
        DefaultPcName = defaultPcName;
        _file = new(path, Json, version: 1);
        var read = _file.Read(patient: true);
        LoadError = read.Error;
        if (read.Value is not { } saved) return;
        if (saved.Devices.Contains(null!) || saved.Logins.Contains(null!) || saved.Pushes?.Contains(null!) == true) // JSON 설정은 목록 안의 null까지 보지 않는다
        {
            LoadError = "목록에 빈 항목이 있어요";
            return;
        }
        _devices = [.. saved.Devices];
        _pushes = [.. (saved.Pushes ?? []).Where(p => _devices.Exists(d => d.Id == p.DeviceId) && RemotePush.IsPushServer(p.Address))];
        _pushKey = saved.PushKey;
        _pcName = saved.PcName;
        var now = Clock();
        // 너무 먼 끝은 PC 시계가 뒤로 간 것 — 다시 들어오게 한다
        _logins = [.. saved.Logins.Where(l => l.Until > now && l.Until <= now + LoginLife && _devices.Exists(d => d.Id == l.DeviceId))
            .Select(l => new Login(l.Hash, l.DeviceId, l.Until, new CancellationTokenSource(l.Until - now)))];
    }

    public IReadOnlyList<Device> All()
    {
        lock (_lock) return [.. _devices];
    }

    /// <summary>폰에 보일 이 PC의 이름 (아이콘 · 알림 · 화면) — 한 폰에 PC를 여럿 이어도 갈리게.</summary>
    internal string PcName
    {
        get { lock (_lock) return _pcName ?? DefaultPcName; }
    }

    /// <summary>비우면 <see cref="DefaultPcName"/>으로 돌아간다. 오류 문구(null이면 바꿈).</summary>
    internal string? NamePc(string? name)
    {
        lock (_lock)
        {
            var before = _pcName;
            _pcName = Clean(name, MaxPcName);
            var error = Save(_devices, _logins);
            if (error is not null) _pcName = before;
            return error;
        }
    }

    /// <summary>PC 화면에 보일 번호 (없거나 시간이 지났으면 null).</summary>
    public PairingCode? Code
    {
        get { lock (_lock) return _code is { } c && c.Until > Clock() ? c : null; }
    }

    /// <summary>등록 번호를 새로 만든다 — 앞 번호는 버린다. 오류 문구(null이면 만듦).</summary>
    public string? NewCode()
    {
        lock (_lock)
        {
            if (LoadError is not null) return _file.Refusal(LoadError);
            _code = new(RandomNumberGenerator.GetInt32(100_000_000).ToString("D8"), Clock() + CodeLife, Secret());
            _misses = 0;
            return null;
        }
    }

    /// <summary>폰이 넣은 번호를 본다. 맞으면 null과 등록표 — 번호는 등록이 끝날 때 버린다 (지문을 놓쳐도 같은 번호로 다시 할 수 있게).</summary>
    public string? CheckCode(string? typed, out string? ticket)
    {
        ticket = null;
        lock (_lock)
        {
            if (_code is not { } code || code.Until <= Clock()) return "쓸 수 있는 번호가 없어요. PC의 설정 → 연결 맨 위에서 번호를 만들어 주세요.";
            if (string.Concat((typed ?? "").Where(char.IsAsciiDigit)) == code.Digits)
            {
                ticket = code.Ticket;
                return null;
            }
            if (++_misses < MaxMisses) return $"번호가 달라요 ({MaxMisses - _misses}번 더 할 수 있어요).";
            _code = null;
            return $"번호를 {MaxMisses}번 틀려서 버렸어요. PC에서 새로 만들어 주세요.";
        }
    }

    /// <summary>기기를 더하고 바로 들여보낸다. 오류 문구(null이면 cookie에 쿠키 값).</summary>
    public string? Register(string ticket, string? name, UserPasskeyInfo key, out string? cookie)
    {
        cookie = null;
        lock (_lock)
        {
            var now = Clock();
            if (_code is not { } code || code.Until <= now || code.Ticket != ticket) return "번호의 시간이 지났거나 이미 쓴 번호예요. PC에서 새로 만들어 주세요.";
            var device = new Device(RandomNumberGenerator.GetHexString(12, lowercase: true), Clean(name) ?? NoName, now, now, DeviceKey.From(key));
            if (Enter([.. _devices, device], device.Id, now, out cookie) is { } error) return error;
            _code = null;
            return null;
        }
    }

    /// <summary>지문을 확인한 열쇠의 기기를 들여보낸다. 오류 문구(null이면 cookie에 쿠키 값).</summary>
    public string? LogIn(UserPasskeyInfo key, out string? cookie)
    {
        cookie = null;
        lock (_lock)
        {
            var now = Clock();
            var i = _devices.FindIndex(d => d.Key.Is(key.CredentialId));
            if (i < 0) return "끊은 기기예요. PC에서 번호를 만들어 다시 등록해 주세요.";
            List<Device> devices = [.. _devices];
            devices[i] = devices[i] with { LastLoginAt = now, Key = DeviceKey.From(key) };
            return Enter(devices, devices[i].Id, now, out cookie);
        }
    }

    /// <summary>쿠키의 로그인 — 끝나면(시간이 다 됨 · 끊음) 취소되는 신호. 없거나 끝났으면 null.</summary>
    public CancellationToken? Find(string? cookie) => Current(cookie)?.End.Token;

    /// <summary>쿠키의 로그인이 앞으로 가는 시간 (없거나 끝났으면 0).</summary>
    public TimeSpan Left(string? cookie) => Current(cookie) is { } login ? login.Until - Clock() : TimeSpan.Zero;

    private Login? Current(string? cookie)
    {
        if (string.IsNullOrEmpty(cookie)) return null;
        var hash = Hash(cookie);
        lock (_lock) return _logins.Find(l => l.Hash == hash && l.Until > Clock() && !l.End.IsCancellationRequested);
    }

    /// <summary>오류 문구(null이면 바꿈).</summary>
    public string? Rename(string? id, string? name)
    {
        if (Clean(name) is not { } clean) return "이름을 적어 주세요.";
        lock (_lock)
            return _devices.Exists(d => d.Id == id) ? Save([.. _devices.Select(d => d.Id == id ? d with { Name = clean } : d)], _logins) : NoDevice;
    }

    /// <summary>끊기: 그 기기의 로그인 · 알림도 모두 끝낸다. 저장하지 못해도 지금은 끊는다 — 잃어버린 폰을 먼저 막는다. 오류 문구(null이면 끊고 저장함).</summary>
    public string? Remove(string? id)
    {
        List<Login> ended;
        string? error;
        lock (_lock)
        {
            if (!_devices.Exists(d => d.Id == id)) return NoDevice;
            ended = [.. _logins.Where(l => l.DeviceId == id)];
            (_devices, _logins, _pushes) = ([.. _devices.Where(d => d.Id != id)], [.. _logins.Except(ended)], [.. _pushes.Where(p => p.DeviceId != id)]);
            error = Save(_devices, _logins);
        }
        foreach (var login in ended) login.End.Cancel(); // 잠금 밖에서 — 열려 있던 연결의 뒤처리가 여기서 돈다
        return error is null ? null : $"지금은 끊었지만 앱을 다시 켜면 되살아날 수 있어요 — 다시 켠 뒤 목록을 봐 주세요. {error}";
    }

    private const string NoDevice = "이미 끊은 기기예요.";

    /// <summary>신호에 서명할 열쇠 (PKCS#8, 처음 쓸 때 만든다). 폰의 알림 신청이 이 열쇠에 묶이므로 바꾸지 않는다. 오류 문구(null이면 key에).</summary>
    internal string? PushKey(out byte[]? key)
    {
        lock (_lock)
        {
            string? error = null;
            if (_pushKey is null)
            {
                using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                _pushKey = made.ExportPkcs8PrivateKey();
                error = Save(_devices, _logins);
                if (error is not null) _pushKey = null;
            }
            key = _pushKey;
            return error;
        }
    }

    /// <summary>알림을 켠 브라우저들.</summary>
    internal IReadOnlyList<PushTarget> Pushes()
    {
        lock (_lock) return [.. _pushes];
    }

    /// <summary>
    /// 알림 켜기 · 바꾸기. 열쇠 하나를 폰과 다른 PC가 같이 쓰기도 하므로(구글 계정에 저장된 열쇠) 기기가 아니라 브라우저마다 켠다 — 브라우저는 알림 쿠키로 알아본다.
    /// old = 그 브라우저의 앞 알림 쿠키 — 같은 곳이면 받을 것만 바꾸고 cookie는 null, 다른 곳이면 앞의 것을 갈음한다.
    /// name = PC의 기기 목록에 보일 그 브라우저의 기기 이름. 오류 문구(null이면 바꿈, cookie는 알림 제목을 읽을 쿠키 값).
    /// </summary>
    internal string? SetPush(string? login, string address, bool ends, string? old, out string? cookie, string? name = null)
    {
        cookie = null;
        lock (_lock)
        {
            if (Current(login) is not { } me) return RemoteGate.NeedsLogin;
            var before = ByPush(old);
            var value = before?.Address == address ? null : Secret();
            var push = value is null ? before! with { DeviceId = me.DeviceId, Ends = ends, Name = Clean(name) } : new PushTarget(me.DeviceId, address, ends, Hash(value), Clock(), Clean(name));
            var pushes = _pushes;
            _pushes = [.. _pushes.Where(p => p.Address != address && p.Hash != before?.Hash), push];
            var error = Save(_devices, _logins);
            if (error is null) cookie = value; else _pushes = pushes;
            return error;
        }
    }

    /// <summary>브라우저 하나의 알림 끄기 (hash = <see cref="PushTarget.Hash"/>). 저장하지 못해도 지금은 끈다. 오류 문구(null이면 끄고 저장함).</summary>
    internal string? EndPush(string? hash)
    {
        lock (_lock)
        {
            if (!_pushes.Exists(p => p.Hash == hash)) return "이미 꺼졌거나 그 뒤에 새로 켠 알림이에요. 목록을 다시 봐 주세요.";
            _pushes = [.. _pushes.Where(p => p.Hash != hash)];
            return Save(_devices, _logins) is { } error ? $"지금은 껐지만 PC의 앱을 다시 켜면 되살아날 수 있어요. {error}" : null;
        }
    }

    /// <summary>알림 쿠키의 브라우저 (끄거나 기기를 끊었으면 null).</summary>
    internal PushTarget? ByPush(string? cookie)
    {
        if (string.IsNullOrEmpty(cookie)) return null;
        var hash = Hash(cookie);
        lock (_lock) return _pushes.Find(p => p.Hash == hash);
    }

    /// <summary>패스키 확인에 쓸 열쇠들.</summary>
    internal IList<UserPasskeyInfo> Keys()
    {
        lock (_lock) return [.. _devices.Select(d => d.Key.Open(d.CreatedAt))];
    }

    private string? Enter(List<Device> devices, string id, DateTimeOffset now, out string? cookie)
    {
        var value = Secret();
        var login = new Login(Hash(value), id, now + LoginLife, new CancellationTokenSource(LoginLife));
        var error = Save(devices, [.. _logins.Where(l => l.Until > now), login]);
        cookie = error is null ? value : null;
        return error;
    }

    private string? Save(List<Device> devices, List<Login> logins)
    {
        if (LoadError is not null) return _file.Refusal(LoadError);
        if (_file.TryWrite(new(1, devices, [.. logins.Select(l => new SavedLogin(l.Hash, l.DeviceId, l.Until))], _pushes, _pushKey, _pcName)) is { } error) return error;
        (_devices, _logins) = (devices, logins);
        return null;
    }

    private static string? Clean(string? name, int max = MaxName)
    {
        var clean = string.Concat((name ?? "").Where(c => !char.IsControl(c))).Trim();
        return clean.Length == 0 ? null : clean.Length > max ? clean[..max] : clean;
    }

    internal static string Secret() => RandomNumberGenerator.GetHexString(64, lowercase: true);
    private static string Hash(string cookie) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    /// <param name="Ticket">번호를 맞힌 등록이 끝날 때 내는 표 — 그 사이 번호가 바뀌었으면 맞지 않는다.</param>
    public sealed record PairingCode(string Digits, DateTimeOffset Until, string Ticket);

    public sealed record Device(string Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset LastLoginAt, DeviceKey Key);

    /// <summary>알림을 켠 브라우저 하나. Address = 신호를 보낼 곳(브라우저 회사의 푸시 서버). Ends = 답이 끝난 것도 받는다. Hash = 알림 제목을 읽을 쿠키의 해시. Since = 켠 때. Name = 켠 기기의 이름 (모르면 null).</summary>
    public sealed record PushTarget(string DeviceId, string Address, bool Ends, string Hash, DateTimeOffset Since, string? Name = null);

    /// <summary>기기의 패스키 (공개 열쇠). BackedUp = 구글 계정 같은 곳에 저장돼 같은 계정의 다른 기기도 쓸 수 있다.</summary>
    public sealed record DeviceKey(byte[] CredentialId, byte[] PublicKey, uint SignCount, bool BackupEligible, bool BackedUp)
    {
        internal static DeviceKey From(UserPasskeyInfo p) => new(p.CredentialId, p.PublicKey, p.SignCount, p.IsBackupEligible, p.IsBackedUp);
        /// <summary>transports는 늘 internal — 브라우저가 그 기기에 든 열쇠만 찾는다. 등록 때 받은 값(hybrid)을 그대로 주면 다른 PC에서 QR로 폰 열쇠를 쓸 수 있다.</summary>
        internal UserPasskeyInfo Open(DateTimeOffset createdAt) => new(CredentialId, PublicKey, createdAt, SignCount, ["internal"], isUserVerified: true, BackupEligible, BackedUp, [], []);
        internal bool Is(byte[] credentialId) => CredentialId.AsSpan().SequenceEqual(credentialId);
    }

    private sealed record Login(string Hash, string DeviceId, DateTimeOffset Until, CancellationTokenSource End);

    private sealed record SavedLogin(string Hash, string DeviceId, DateTimeOffset Until);

    private sealed record DeviceFile(int Version, IReadOnlyList<Device> Devices, IReadOnlyList<SavedLogin> Logins, IReadOnlyList<PushTarget>? Pushes = null, byte[]? PushKey = null, string? PcName = null);
}
