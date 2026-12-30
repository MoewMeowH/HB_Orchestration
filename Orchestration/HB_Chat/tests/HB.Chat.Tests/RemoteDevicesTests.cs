using HB.Chat;
using Microsoft.AspNetCore.Identity;

namespace HB.Chat.Tests;

/// <summary>폰 등록 번호 · 기기 · 로그인 표.</summary>
public sealed class RemoteDevicesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-remote-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 27, 9, 0, 0, TimeSpan.FromHours(9));

    public RemoteDevicesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => ChatApp.DeleteFolder(_dir);

    private string File_ => Path.Combine(_dir, "remote-devices.json");

    internal static UserPasskeyInfo Key(byte id) => new([id], [1, 2], DateTimeOffset.UnixEpoch, 0, ["hybrid", "internal"], true, true, true, [], []);

    private RemoteDevices Open() => new(File_, () => _now);

    /// <summary>번호를 만들어 바로 등록한 기기의 쿠키.</summary>
    internal static string Add(RemoteDevices devices, byte key, string name = "폰")
    {
        Assert.Null(devices.NewCode());
        Assert.Null(devices.CheckCode(devices.Code!.Digits, out var ticket));
        Assert.Null(devices.Register(ticket!, name, Key(key), out var cookie));
        return cookie!;
    }

    [Fact]
    public void Code_WorksOnce()
    {
        var devices = Open();
        Assert.NotNull(devices.CheckCode("12345678", out _)); // 만들기 전
        Assert.Null(devices.NewCode());
        var code = devices.Code!.Digits;
        Assert.Matches("^[0-9]{8}$", code);
        Assert.Null(devices.CheckCode($"{code[..4]} {code[4..]}", out var first)); // 화면에 보이는 모양 그대로
        Assert.Null(devices.CheckCode(code, out var second)); // 지문을 놓치면 다시
        Assert.Null(devices.Register(first!, "폰", Key(1), out var cookie));
        Assert.NotNull(devices.Find(cookie));
        Assert.Null(devices.Code);
        Assert.NotNull(devices.Register(second!, "다른 폰", Key(2), out var none));
        Assert.Null(none);
        Assert.NotNull(devices.CheckCode(code, out _));
        Assert.Single(devices.All());
    }

    [Fact]
    public void Code_ThrownAwayAfterFiveMisses()
    {
        var devices = Open();
        devices.NewCode();
        var code = devices.Code!.Digits;
        var wrong = code == "00000000" ? "00000001" : "00000000";
        for (var i = 0; i < RemoteDevices.MaxMisses; i++)
        {
            Assert.NotNull(devices.Code);
            Assert.NotNull(devices.CheckCode(wrong, out var ticket));
            Assert.Null(ticket);
        }
        Assert.Null(devices.Code);
        Assert.NotNull(devices.CheckCode(code, out _));
        devices.NewCode(); // 새 번호는 처음부터 센다
        Assert.NotNull(devices.CheckCode("", out _));
        Assert.NotNull(devices.Code);
    }

    [Fact]
    public void Code_ExpiresAndIsReplaced()
    {
        var devices = Open();
        devices.NewCode();
        var code = devices.Code!.Digits;
        Assert.Null(devices.CheckCode(code, out var old));
        _now += RemoteDevices.CodeLife;
        Assert.Null(devices.Code);
        Assert.NotNull(devices.CheckCode(code, out _));
        Assert.NotNull(devices.Register(old!, "늦은 폰", Key(1), out _));
        devices.NewCode();
        Assert.NotNull(devices.Register(old!, "앞 번호의 폰", Key(1), out _)); // 새 번호가 있어도 앞 번호의 표는 안 된다
        Assert.Null(Open().Code); // 앱을 다시 켜면 버린다
        Assert.Empty(devices.All());
    }

    [Fact]
    public void Login_SurvivesRestart_AndEndsAfterTwelveHours()
    {
        var first = Open();
        var cookie = Add(first, 1);
        Assert.DoesNotContain(cookie, File.ReadAllText(File_), StringComparison.OrdinalIgnoreCase);
        _now += TimeSpan.FromHours(11);
        var second = Open();
        Assert.NotNull(second.Find(cookie));
        Assert.Null(second.LogIn(Key(1), out var again));
        Assert.Equal(_now, Assert.Single(second.All()).LastLoginAt);
        _now += TimeSpan.FromHours(1);
        Assert.Null(second.Find(cookie));
        Assert.NotNull(second.Find(again));
        Assert.Null(Open().Find(cookie));
        foreach (var wrong in new[] { null, "", "x", cookie.ToUpperInvariant() }) Assert.Null(second.Find(wrong));
    }

    /// <summary>PC 시계가 뒤로 가면 로그인이 12시간보다 길어진다 — 받지 않는다.</summary>
    [Fact]
    public void Login_FromTheFuture_NotRestored()
    {
        var cookie = Add(Open(), 1);
        _now -= TimeSpan.FromDays(100);
        Assert.Null(new RemoteDevices(File_, () => _now).Find(cookie));
    }

    [Fact]
    public void Remove_EndsOnlyThatDevice()
    {
        var devices = Open();
        var (phone, tablet) = (Add(devices, 1), Add(devices, 2, "  태블릿\n "));
        Assert.Null(devices.LogIn(Key(1), out var phoneAgain));
        CancellationToken[] ends = [devices.Find(phone)!.Value, devices.Find(phoneAgain)!.Value];
        var tabletEnd = devices.Find(tablet)!.Value;
        Assert.Null(devices.Remove(devices.All()[0].Id));
        Assert.All(ends, e => Assert.True(e.IsCancellationRequested));
        Assert.False(tabletEnd.IsCancellationRequested);
        Assert.Null(devices.Find(phone));
        Assert.Null(devices.Find(phoneAgain));
        Assert.NotNull(devices.LogIn(Key(1), out var refused)); // 열쇠는 폰에 남아 있어도 못 들어온다
        Assert.Null(refused);
        var restarted = Open();
        Assert.Null(restarted.Find(phone));
        Assert.NotNull(restarted.Find(tablet));
        Assert.Equal("태블릿", Assert.Single(restarted.All()).Name);
        Assert.NotNull(devices.Remove("없음"));
    }

    /// <summary>저장하지 못해도 (디스크 가득 · 잠긴 파일) 잃어버린 폰은 지금 바로 막는다.</summary>
    [Fact]
    public void Remove_CutsEvenWhenNotSaved()
    {
        var devices = Open();
        var (phone, tablet) = (Add(devices, 1), Add(devices, 2));
        var end = devices.Find(phone)!.Value;
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains("다시 켜면", devices.Remove(devices.All()[0].Id));
        Assert.True(end.IsCancellationRequested);
        Assert.Null(devices.Find(phone));
        Assert.NotNull(devices.LogIn(Key(1), out _));
        Assert.Null(devices.LogIn(Key(2), out _)); // 다음 저장에서 끊은 것까지 적힌다
        Assert.NotNull(devices.Find(tablet));
        Assert.Single(Open().All());
    }

    [Fact]
    public void Rename_KeepsLogin()
    {
        var devices = Open();
        var cookie = Add(devices, 1, "");
        var id = Assert.Single(devices.All()).Id;
        Assert.NotNull(devices.Rename(id, "  "));
        Assert.NotNull(devices.Rename("없음", "폰"));
        Assert.Null(devices.Rename(id, new string('가', 100)));
        Assert.Equal(new string('가', RemoteDevices.MaxName), Assert.Single(devices.All()).Name);
        Assert.NotNull(devices.Find(cookie));
    }

    /// <summary>폰에 보일 PC 이름 — 비우면 폰 주소의 앞부분. 다시 켜도 남고 기기 · 로그인은 그대로다.</summary>
    [Fact]
    public void PcName_IsKept_AndEmptyGoesBackToAddress()
    {
        RemoteDevices Open() => new(File_, () => _now, "desktop-ab12");
        var devices = Open();
        var cookie = Add(devices, 1);
        Assert.Equal("desktop-ab12", devices.PcName);
        Assert.Null(devices.NamePc(" 회사\n"));
        Assert.Equal(("회사", "회사"), (devices.PcName, Open().PcName));
        Assert.NotNull(Open().Find(cookie));
        Assert.Null(devices.NamePc(new string('가', 100)));
        Assert.Equal(new string('가', RemoteDevices.MaxPcName), devices.PcName);
        Assert.Null(devices.NamePc("  "));
        Assert.Equal(("desktop-ab12", "desktop-ab12"), (devices.PcName, Open().PcName));
    }

    [Theory]
    [InlineData("{ 깨짐")]
    [InlineData("""{ "version": 1, "devices": [ { "id": "a", "name": "폰" } ], "logins": [] }""")]
    [InlineData("""{ "version": 1, "devices": null, "logins": [] }""")]
    [InlineData("""{ "version": 1, "devices": [ null ], "logins": [] }""")]
    [InlineData("""{ "version": 1, "devices": [], "logins": [ null ] }""")]
    [InlineData("""{ "version": 2, "devices": [], "logins": [] }""")]
    public void BrokenFile_NotOverwritten(string text)
    {
        File.WriteAllText(File_, text);
        var devices = Open();
        Assert.NotNull(devices.LoadError);
        Assert.NotNull(devices.NewCode());
        Assert.Null(devices.Code);
        Assert.Empty(devices.All());
        Assert.Equal(text, File.ReadAllText(File_));
    }
}
