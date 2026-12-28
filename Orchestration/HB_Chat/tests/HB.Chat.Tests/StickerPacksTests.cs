using System.Net;
using HB.Chat;
using HB.Orchestration.ChatUi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>스티커 팩 (4차 D2): 폴더 하나 = 팩 하나, pack.json 이름, 팩 → 기본 대신 찾기, 고른 팩(방 → 전체 → 기본).</summary>
public sealed class StickerPacksTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-packs-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly StickerCatalog _stickers;
    private readonly ProfileStore _profiles;

    public StickerPacksTests()
    {
        _root = Path.Combine(_dir, "stickers");
        Directory.CreateDirectory(Path.Combine(_root, "cat"));
        Directory.CreateDirectory(Path.Combine(_root, "dog"));
        Directory.CreateDirectory(Path.Combine(_root, ".hidden"));
        Directory.CreateDirectory(Path.Combine(_root, "Pets", "gpt_chan")); // 데스크톱 내장 펫 폴더는 팩이 아니다
        File.WriteAllBytes(Path.Combine(_root, "01-idle.png"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "06-done.png"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "cat", "06-done.png"), [2]);
        File.WriteAllText(Path.Combine(_root, "cat", "pack.json"), """{"name":"고양이"}""");
        var options = new StickerOptions
        {
            Dir = _root,
            Files = new(StringComparer.Ordinal) { ["대기"] = "01-idle.png", ["긍정"] = "06-done.png" },
        };
        _stickers = new StickerCatalog(() => options);
        _profiles = new ProfileStore(Path.Combine(_dir, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void List_FoldersAsPacks_WithNameAndCount()
    {
        // 화면 차례는 이름(문화권 정렬)이라 비교는 ID 차례로 (ef2c83416c C1)
        var packs = new StickerPacks(_stickers, _profiles);
        Assert.Equal([new StickerPack("cat", "고양이", 1), new StickerPack("dog", "dog", 0)], packs.List().OrderBy(p => p.Id, StringComparer.Ordinal)); // .hidden은 이름 모양이 아님
        Assert.Equal(2, packs.Total()); // 기본 폴더에서 찾히는 그림 수
    }

    [Fact]
    public void Name_ChosenPack_ElseDefaultPack_ElsePlain()
    {
        var packs = new StickerPacks(_stickers, _profiles);
        Assert.Equal(("고양이", "dog", "기본", "기본"), (packs.Name("cat"), packs.Name("dog"), packs.Name("사라진팩"), packs.Name(null)));
        string With(string pack) => new StickerPacks(new StickerCatalog(() => new StickerOptions { Dir = _stickers.Options.Dir, DefaultPack = pack }), _profiles).Name(null);
        Assert.Equal(("고양이", "없는팩"), (With("cat"), With("없는팩")));
    }

    [Fact]
    public void For_PackFirst_ThenDefault_AndUrl()
    {
        var packs = new StickerPacks(_stickers, _profiles);
        var cat = packs.For("cat");
        Assert.Equal(Path.Combine(_root, "cat", "06-done.png"), cat.FileFor("긍정")!.Value.Path);
        Assert.Equal(Path.Combine(_root, "01-idle.png"), cat.FileFor("대기")!.Value.Path); // 팩에 없음 → 기본
        Assert.Equal("/sticker-pack/cat/", cat.Options.UrlBase);
        Assert.Same(_stickers, packs.For(null));
        Assert.Same(_stickers, packs.For("없는팩"));
        Assert.Same(_stickers, packs.For(".."));
    }

    [Fact]
    public void Effective_RoomThenGlobalThenDefault()
    {
        var packs = new StickerPacks(_stickers, _profiles);
        var room = new Room { Id = "0123456789ab", SessionId = Guid.NewGuid().ToString(), Workspace = "ws", Level = PermissionLevel.Read, Model = "opus", CreatedAt = DateTimeOffset.Now };
        Assert.Null(packs.Effective(room));
        Assert.Null(_profiles.SetStickerPack("dog"));
        Assert.Equal("dog", packs.Effective(room));
        Assert.Equal("cat", packs.Effective(room with { StickerPack = "cat" }));
        Assert.Equal("dog", new ProfileStore(Path.Combine(_dir, "data")).StickerPack()); // 저장됨
        Assert.Equal("dog", packs.Effective(room with { StickerPack = "사라진팩" })); // 방 팩 폴더가 없으면 전체 설정으로
        Assert.NotNull(_profiles.SetStickerPack("../x"));
        Directory.Delete(Path.Combine(_root, "dog"));
        Assert.Null(packs.Effective(room)); // 전체 팩도 없으면 기본
    }

    [Fact]
    public void GifPack_IsCounted_AndDefaultPackFillsTheRest()
    {
        // 설정 이름이 .png여도 팩의 .gif로 찾고 세며, 팩 · 스티커 폴더에 없으면 기본 팩
        var root = Path.Combine(_dir, "packs-only");
        Directory.CreateDirectory(Path.Combine(root, "animal"));
        Directory.CreateDirectory(Path.Combine(root, "gpt_chan"));
        File.WriteAllBytes(Path.Combine(root, "animal", "06-done.gif"), [0x47]);
        File.WriteAllBytes(Path.Combine(root, "gpt_chan", "01-idle.png"), [0x89]);
        File.WriteAllBytes(Path.Combine(root, "gpt_chan", "06-done.png"), [0x89]);
        var options = new StickerOptions
        {
            Dir = root, DefaultPack = "gpt_chan",
            Files = new(StringComparer.Ordinal) { ["대기"] = "01-idle.png", ["긍정"] = "06-done.png" },
        };
        var packs = new StickerPacks(new StickerCatalog(() => options), _profiles);

        Assert.Equal(1, packs.List().Single(p => p.Id == "animal").Files);   // gif 1개를 팩 그림으로 셈
        Assert.Equal(2, packs.Total());                                        // 기본(바로 아래 없음 → 기본 팩) 2개
        var animal = packs.For("animal");
        Assert.Equal(("image/gif", Path.Combine(root, "animal", "06-done.gif")), (animal.FileFor("긍정")!.Value.ContentType, animal.FileFor("긍정")!.Value.Path));
        Assert.Equal(Path.Combine(root, "gpt_chan", "01-idle.png"), animal.FileFor("대기")!.Value.Path); // 팩에 없음 → 기본 팩
        Assert.Equal("기본 (gpt_chan)", packs.DefaultName());                                         // 팩 안 골랐을 때 보이는 이름
        Assert.Equal("기본 (스티커 폴더 바로 아래)", new StickerPacks(_stickers, _profiles).DefaultName()); // 기본 팩 설정 없음
    }

    /// <summary>작은 얼굴은 고른 태그 → 팩의 얼굴 그림 → 기본 태그의 스티커. 펫이 쓰는 스티커 주소는 얼굴 그림이 있어도 그대로.</summary>
    [Fact]
    public void Faces_ChosenTag_ThenPackFace_ThenSticker()
    {
        var drawn = Path.Combine(_root, "cat", "faces");
        Directory.CreateDirectory(drawn);
        File.WriteAllBytes(Path.Combine(drawn, "idle.png"), [3]);
        File.WriteAllBytes(Path.Combine(drawn, "tail.png"), [3]);
        var options = new ChatOptions();
        FaceCatalog Faces(string? defaultPack) => new(new StickerPacks(new StickerCatalog(() => new StickerOptions { Dir = _root, Files = _stickers.Options.Files, DefaultPack = defaultPack }), _profiles),
            Microsoft.Extensions.Options.Options.Create(options), _profiles);
        var faces = Faces(null);
        static string Sticker(string at, string tag) => at + Uri.EscapeDataString(tag);
        string sticker = Sticker("/sticker/", "대기"), catSticker = Sticker("/sticker-pack/cat/", "대기");

        Assert.Equal(("/sticker-pack/cat/faces/idle", "얼굴", catSticker), (faces.Url(Face.Idle, "cat"), faces.DefaultName(Face.Idle, "cat"), faces.StickerUrl(Face.Idle, "cat")));
        Assert.Equal((Sticker("/sticker-pack/cat/", "긍정"), "긍정"), (faces.Url(Face.Done, "cat"), faces.DefaultName(Face.Done, "cat"))); // 그 표정만 그림이 없다
        Assert.Equal((Sticker("/sticker-pack/dog/", "대기"), sticker), (faces.Url(Face.Idle, "dog"), faces.Url(Face.Idle)));
        Assert.Equal(("/sticker-pack/cat/faces/idle", sticker), (Faces("cat").Url(Face.Idle), Faces("cat").StickerUrl(Face.Idle))); // 고르지 않았으면 기본 팩의 얼굴
        Assert.Equal(Sticker("/sticker-pack/dog/", "대기"), Faces("cat").Url(Face.Idle, "dog")); // 다른 팩의 얼굴을 빌리지 않는다

        options.Expressions["Idle"] = "긍정";
        Assert.Equal((Sticker("/sticker-pack/cat/", "긍정"), "긍정"), (faces.Url(Face.Idle, "cat"), faces.DefaultName(Face.Idle, "cat")));
        options.Expressions.Clear();
        Assert.Null(_profiles.SetFaces(new Dictionary<string, string?> { ["Idle"] = "대기" }, faces.KnownTags));
        Assert.Equal((catSticker, "얼굴"), (faces.Url(Face.Idle, "cat"), faces.DefaultName(Face.Idle, "cat")));
    }

    [Theory]
    [InlineData("cat", "idle", true)]
    [InlineData("cat", "tail", false)]  // 있는 파일이어도 상태 이름이 아니다
    [InlineData("cat", "done", false)]  // 그림이 없다
    [InlineData("cat", "../06-done", false)]
    [InlineData("cat", "0", false)]
    [InlineData("dog", "idle", false)]
    [InlineData("..", "idle", false)]
    [InlineData(null, "idle", false)]
    public void FaceFile_OnlyStateNamesInsidePack(string? pack, string state, bool found)
    {
        var drawn = Path.Combine(_root, "cat", "faces");
        Directory.CreateDirectory(drawn);
        foreach (var name in new[] { "idle", "tail" }) File.WriteAllBytes(Path.Combine(drawn, name + ".png"), [3]);
        var file = new StickerPacks(_stickers, _profiles).FaceFile(pack, state);
        Assert.Equal(found ? (Path.Combine(drawn, "idle.png"), "image/png") : null, file);
    }

    /// <summary>같은 주소의 그림이 바뀌면 새 그림을 준다 — 새 파일의 고친 때가 더 앞이어도 (복사 · 압축 풀기는 옛 때를 남긴다).</summary>
    [Theory]
    [InlineData("/sticker/", "01-idle.png")]
    [InlineData("/sticker-pack/cat/", "cat/01-idle.png")]
    public async Task Picture_ReplacedByOlderFile_IsSentAgain(string at, string name)
    {
        var file = Path.Combine(_root, name);
        File.WriteAllBytes(file, [1, 2]);
        using var app = new ChatApp();
        var options = app.Services.GetRequiredService<IOptionsMonitor<StickerOptions>>().CurrentValue;
        (options.Dir, options.Files["idle"]) = (_root, "01-idle.png");
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        async Task<HttpResponseMessage> Again(HttpResponseMessage seen)
        {
            var ask = new HttpRequestMessage(HttpMethod.Get, at + "idle");
            ask.Headers.IfModifiedSince = seen.Content.Headers.LastModified;
            if (seen.Headers.ETag is { } tag) ask.Headers.IfNoneMatch.Add(tag);
            return await http.SendAsync(ask);
        }

        var first = await http.GetAsync(at + "idle");
        Assert.Equal([1, 2], await first.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotModified, (await Again(first)).StatusCode);

        File.WriteAllBytes(file, [3, 4]);
        File.SetLastWriteTimeUtc(file, new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var second = await Again(first);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal([3, 4], await second.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("cat", true)]
    [InlineData("고양이 팩", true)]
    [InlineData("v1.2", true)]
    [InlineData("..", false)]
    [InlineData(".hidden", false)]
    [InlineData("a/b", false)]
    [InlineData("끝점.", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("Pets", false)]
    [InlineData("pets", false)]
    public void IsPackName(string? name, bool ok) => Assert.Equal(ok, StickerPacks.IsPackName(name));

    [Fact]
    public void StickerDir_RelativeResolvedAgainstSettingsFolder()
    {
        // 스티커 폴더 상대 경로: 설정 파일 폴더 기준, 절대 · 빈 값은 그대로
        var baseDir = Path.Combine(_dir, "dash");
        Assert.Equal(Path.Combine(baseDir, "IconPack"), HB.Orchestration.ChatUi.StickerOptions.Resolve("IconPack", baseDir));
        Assert.Equal(Path.GetFullPath(Path.Combine(_dir, "IconPack")), HB.Orchestration.ChatUi.StickerOptions.Resolve("../IconPack", baseDir));
        Assert.Equal(_root, HB.Orchestration.ChatUi.StickerOptions.Resolve(_root, baseDir));
        Assert.Null(HB.Orchestration.ChatUi.StickerOptions.Resolve(null, baseDir));
        Assert.Equal("", HB.Orchestration.ChatUi.StickerOptions.Resolve("", baseDir));
    }
}
