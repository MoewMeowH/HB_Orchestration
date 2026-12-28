using System.Drawing;
using System.Net;
using HB.Chat.Desktop;

namespace HB.Chat.Desktop.Tests;

/// <summary>빠른 질문: 알림 · 미니 창 고르기에서의 자리, 서버 요청, 찍을 자리 계산.</summary>
public sealed class QuickAskTests
{
    private static RoomState R(string id, string activity, bool quick = false) => new(id, "방 " + id, activity, false, 0, Quick: quick);

    // ---- 알림 · 끌 때 확인 · 미니 창 ----

    [Fact]
    public void Notices_QuickAlwaysGoesToWindows_OthersOnlyWithoutPet()
    {
        var before = new[] { R("n", "Busy"), R("q", "Busy", true), R("a", "Busy", true) }.ToDictionary(r => r.Id);
        var notices = Notices.Diff(before, [R("n", "Idle"), R("q", "Idle", true), R("a", "Approval", true)], null);
        Assert.Equal([("n", false), ("q", true), ("a", true)], notices.Select(n => (n.RoomId, n.Quick)));
        Assert.Equal(["n", "q", "a"], Notices.ForWindows(notices, petShowing: false).Select(n => n.RoomId));
        Assert.Equal(["q", "a"], Notices.ForWindows(notices, petShowing: true).Select(n => n.RoomId));
    }

    [Fact]
    public void Rooms_ReadQuick_AndExitCountsIt()
    {
        const string json = """[{"id":"n","title":"","activity":"Idle"},{"id":"q","title":"","activity":"Busy","background":2,"quick":true}]""";
        Assert.Equal([false, true], RoomStates.Parse(json)!.Select(r => r.Quick));
        Assert.Equal(new RunningWork(1, 2), RoomStates.Running(json));
    }

    /// <summary>도는 중이거나 조용히 끝난 예약 방은 어디에도 나오지 않고 답 끝도 알리지 않는다. 목록에 나온 그때의 끝도 예약 알림이 대신한다. 끌 때는 도는 일로 센다.</summary>
    [Fact]
    public void OffListRooms_AreSilent_ButCountOnExit()
    {
        const string json = """[{"id":"n","title":"","activity":"Idle"},{"id":"s","title":"","activity":"Busy","offList":true}]""";
        Assert.Equal([true, false], RoomStates.Parse(json)!.Select(r => r.Listed));
        Assert.Equal(new RunningWork(1, 0), RoomStates.Running(json));

        RoomState S(string activity, bool off) => R("s", activity) with { OffList = off };
        Dictionary<string, RoomState> before = new() { ["s"] = S("Busy", true) };
        Assert.Empty(Notices.Diff(before, [S("Idle", true)], null));
        Assert.Empty(Notices.Diff(before, [S("Idle", false)], null));
        Assert.Single(Notices.Diff(new Dictionary<string, RoomState> { ["s"] = S("Busy", false) }, [S("Idle", false)], null)); // 이어받은 뒤에는 보통 방
    }

    /// <summary>빠른 질문은 고를 목록에 없다 — 보는 동안에는 붙잡혀 있고, 숨기면 자동 고르기로 돌아간다.</summary>
    [Fact]
    public void Mini_StaysOnQuickUntilHidden()
    {
        RoomState[] listed = [R("recent", "Busy"), R("ask", "Approval")];
        var choice = new MiniChoice { Held = "quick" };
        choice.KeepPin(listed);
        Assert.Null(choice.Next(listed, "quick", true));
        choice.Held = null;
        Assert.Equal("ask", choice.Next(listed, "quick", false));
    }

    [Fact]
    public void Mini_QuickKeepsPinForLater()
    {
        RoomState[] listed = [R("recent", "Busy"), R("pin", "Idle")];
        var choice = new MiniChoice();
        choice.Pin("pin");
        choice.Held = "quick";
        Assert.Null(choice.Next(listed, "quick", true));
        choice.Held = null;
        Assert.Equal("pin", choice.Next(listed, "quick", false));
    }

    /// <summary>띄우지 않은 미니 창에서: 머리줄의 "자동"은 고정을 풀고, 보던 빠른 질문이 목록에서 사라지면 붙잡기를 푼다.</summary>
    [Fact]
    public void Mini_AutoUnpins_DeletedQuickLetsGo()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var mini = new MiniForm(new Uri("http://localhost:1"), Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
                var choice = (MiniChoice)typeof(MiniForm).GetField("_choice", Private)!.GetValue(mini)!;
                void Pick(string? id) => mini.Receive("http://localhost:1/Room/x?view=mini", id is null ? """{"type":"pin-room","roomId":null}""" : $$"""{"type":"pin-room","roomId":"{{id}}"}""");
                const string a = "00000000000a", b = "00000000000b";
                RoomState[] listed = [R(a, "Idle"), R(b, "Idle")];
                mini.UpdateRooms(listed);
                Pick(b);
                Assert.Equal(b, choice.Pinned);
                Pick(null);
                Assert.Null(choice.Pinned);

                const string made = "0000000000ff"; // 방금 만든 방 — 화면 목록에는 있는데 이 창의 목록에는 아직 없다
                Pick(made);
                Assert.Equal(made, choice.Pinned);
                mini.UpdateRooms([.. listed]); // 만들기 전에 받기 시작한 목록
                mini.UpdateRooms([.. listed, R(made, "Idle")]);
                Assert.Equal(made, choice.Pinned);
                Pick(null);
                Pick(made[..^1] + "e"); // 끝내 나타나지 않는 방은 푼다
                mini.UpdateRooms([.. listed]);
                mini.UpdateRooms([.. listed]);
                Assert.Null(choice.Pinned);

                const string kept = "0000000000ee"; // 막 "방으로 만들기"를 누른 빠른 질문 — 화면은 이미 방으로 보이는데 이 창은 아직 모른다
                mini.UpdateRooms([.. listed, R(kept, "Idle", true)]);
                Pick(kept);
                Assert.Equal(kept, choice.Pinned);
                mini.UpdateRooms([.. listed, R(kept, "Idle", true)]); // 바꾸기 전에 받기 시작한 목록
                mini.UpdateRooms([.. listed, R(kept, "Idle")]);
                Assert.Equal(kept, choice.Pinned);
                Pick(null);
                foreach (var from in new[] { "http://localhost:2/", "about:srcdoc", "", null }) mini.Receive(from, $$"""{"type":"pin-room","roomId":"{{b}}"}""");
                Assert.Null(choice.Pinned); // 앱 화면이 보낸 것이 아니다

                var opened = new List<string?>();
                mini.OpenInMain += opened.Add;
                mini.Receive("http://localhost:1/", """{"type":"open-main"}""");
                mini.Receive("http://localhost:2/", """{"type":"open-main"}""");
                Assert.Equal([null], opened); // 아직 연 방이 없다

                mini.UpdateRooms([.. listed, R("q", "Idle", true)]);
                typeof(MiniForm).GetProperty(nameof(MiniForm.Current))!.SetValue(mini, "q");
                choice.Held = "q";
                mini.UpdateRooms([]); // 서버를 다시 켜는 중
                Assert.Equal(("q", "q"), (mini.Current, choice.Held));
                mini.UpdateRooms([.. listed, R("q", "Idle", true)]);
                mini.UpdateRooms([.. listed]);
                Assert.Equal((null, null), (mini.Current, choice.Held));
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(error);
    }

    private const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    // ---- 서버 요청 ----

    private sealed class FakeServer(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/v2/token") return Json("""{"token":"표"}""");
            return answer(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        }
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, null, "application/json") };

    [Fact]
    public async Task Server_FoldersOpenAttach()
    {
        var asked = new List<string>();
        using var quick = new QuickAsk(new Uri("http://localhost:1"), new FakeServer((request, body) =>
        {
            asked.Add(request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("http://localhost:1", request.Headers.GetValues("Origin").Single());
                Assert.Contains("표", body);
            }
            if (asked.Count == 3) Assert.Contains("폴더 & 나", body);
            return Json(asked.Count switch
            {
                <= 2 => """{"folders":["나","가"]}""",
                3 => """{"id":"0123456789ab","text":null,"failed":false}""",
                _ => """{"ok":true,"name":"a_capture.png"}""",
            });
        }));
        Assert.Equal(["나", "가"], await quick.FoldersAsync(null, default));
        await quick.FoldersAsync("0123456789ab", default);
        Assert.Equal("0123456789ab", await quick.OpenAsync("폴더 & 나", default));
        Assert.Equal("a_capture.png", await quick.AttachAsync("0123456789ab", [1, 2], default));
        Assert.Equal(["/?handler=QuickFoldersJson", "/?handler=QuickFoldersJson&room=0123456789ab", "/?handler=Quick", "/Room/0123456789ab?handler=Attach"], asked);
    }

    [Fact]
    public async Task Server_RefusalTellsWhy()
    {
        using var quick = new QuickAsk(new Uri("http://localhost:1"), new FakeServer((_, _) => new(HttpStatusCode.BadRequest) { Content = new StringContent("허용 목록에 없는 작업 폴더예요.") }));
        Assert.Equal("허용 목록에 없는 작업 폴더예요.", (await Assert.ThrowsAsync<InvalidOperationException>(() => quick.OpenAsync("x", default))).Message);
    }

    // ---- 찍을 자리 ----

    private static readonly Rectangle Main = new(0, 0, 1920, 1080), Left = new(-1920, 0, 1920, 1080), Tall = new(1920, -371, 1080, 1920);

    [Theory]
    [InlineData(10, 20, 110, 70, 10, 20, 101, 51)]
    [InlineData(110, 70, 10, 20, 10, 20, 101, 51)]            // 거꾸로
    [InlineData(-1900, 100, -1800, 200, -1900, 100, 101, 101)] // 왼쪽 모니터
    [InlineData(-50, 300, 50, 340, -50, 300, 101, 41)]         // 두 모니터에 걸침
    [InlineData(1900, -300, 2000, 10, 1900, -300, 101, 311)]   // 위로 나간 모니터
    public void Dragged_AnyDirection(int x1, int y1, int x2, int y2, int x, int y, int width, int height) =>
        Assert.Equal(new Rectangle(x, y, width, height), ShotArea.Dragged(new(x1, y1), new(x2, y2)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(-3, 200)] // 한쪽으로만 끈 것
    public void Dragged_TinyIsClick(int dx, int dy) => Assert.Null(ShotArea.Dragged(new(500, 500), new(500 + dx, 500 + dy)));

    [Fact]
    public void At_TopWindowThenMonitor()
    {
        Rectangle[] monitors = [Main, Left, Tall], windows = [new(100, 100, 300, 200), new(0, 0, 1920, 1040), new(-1950, 500, 400, 700)];
        Assert.Equal(windows[0], ShotArea.At(new(150, 150), windows, monitors));
        Assert.Equal(windows[1], ShotArea.At(new(50, 50), windows, monitors));
        Assert.Equal(new Rectangle(-1920, 500, 370, 700), ShotArea.At(new(-1800, 600), windows, monitors)); // 화면 왼쪽 밖은 뺀다
        Assert.Equal(Tall, ShotArea.At(new(2000, -300), windows, monitors));
    }

    [Fact]
    public void Crop_JoinsMonitorsPixelByPixel()
    {
        static Color At(int x, int y) => Color.FromArgb((x + 50) * 2 % 256, (y + 50) * 3 % 256, 77);
        static Shot Take(Rectangle r)
        {
            var image = new Bitmap(r.Width, r.Height);
            for (var y = 0; y < r.Height; y++) for (var x = 0; x < r.Width; x++) image.SetPixel(x, y, At(r.X + x, r.Y + y));
            return new(r, image);
        }
        Shot[] shots = [Take(new(0, 0, 60, 40)), Take(new(-40, -10, 40, 30))];
        using var got = ShotArea.Crop(shots, new(-15, -5, 40, 30));
        for (var y = 0; y < got.Height; y++)
            for (var x = 0; x < got.Width; x++)
            {
                var p = new Point(x - 15, y - 5);
                Assert.Equal((shots.Any(s => s.Bounds.Contains(p)) ? At(p.X, p.Y) : Color.Black).ToArgb(), got.GetPixel(x, y).ToArgb());
            }
    }
}
