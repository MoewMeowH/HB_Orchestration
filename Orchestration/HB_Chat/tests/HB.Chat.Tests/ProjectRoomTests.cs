using System.Net;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>프로젝트: 켜는 조건, 작업방 열기 · 글 보내기의 카드 없는 길과 상한. 진짜 claude 대신 TestData/fake-claude.ps1 'asks'.</summary>
public sealed class ProjectRoomTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-project-").FullName;
    private readonly ChatOptions _options;
    private readonly RoomStore _store;
    private readonly RoomHub _hub;
    private readonly UsageLimits _limits;
    private readonly Terminals _terminals = new();
    private readonly WorktreeService _worktrees;
    private DateTimeOffset _now = DateTimeOffset.Now;

    public ProjectRoomTests()
    {
        foreach (var name in new[] { "ws", "ws2", "projects" }) Directory.CreateDirectory(Path.Combine(_dir, name));
        File.WriteAllText(Path.Combine(_dir, "ws", ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"), WorktreeRoot = Path.Combine(_dir, "trees"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws"), ["ws2"] = Path.Combine(_dir, "ws2") },
            ApprovalTimeoutSeconds = 20,
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _worktrees = new WorktreeService(_store, Options.Create(_options), new WorktreeStateStore(_options.DataFolder), new WorktreeOverlay(_options.DataFolder), new WorktreeGit(), new GitChanges());
        _limits = new UsageLimits(() => _options.DataFolder);
        var script = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude.ps1");
        _hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Log = new ApprovalLog(() => _options.DataFolder), Terminals = _terminals, Limits = _limits, RoomOpenClock = () => _now,
            ProcessFactory = (room, spec, workspace) =>
                new ProcessSpec("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, spec.SessionId], workspace),
        };
        Limit(10);
    }

    public void Dispose()
    {
        _hub.Dispose();
        _terminals.Dispose();
        TestGit.Delete(_dir);
    }

    private void Limit(double percent) => _limits.SaveClaude(new RateLimitEvent([new("seven_day", percent, DateTimeOffset.Now.AddDays(1), null)], null, null));

    private Room App(string title, Func<Room, Room>? shape = null) => _store.Create("ws", PermissionLevel.App, "opus", title, shape: shape);

    private Room Project()
    {
        var room = App("총괄");
        Assert.Null(_hub.SetProject(room.Id, true));
        return _store.Get(room.Id)!;
    }

    /// <summary>카드 없이 보낼 수 있는 하위 방 — 읽기 방은 워크트리가 없어도 된다.</summary>
    private Room Sub(Room lead, string title) => App(title, r => r with { IsSub = true, Lead = lead.Id, Effort = "medium", Level = PermissionLevel.Read });

    private string CountFile => Path.Combine(_options.DataFolder, "project.json");

    private string Log() => File.ReadAllText(Path.Combine(_options.DataFolder, "approvals.jsonl"));

    private static readonly RoomOpenSpec Good = new("ws", PermissionLevel.App, "opus", "일", "go", Sub: true, Worktree: true, Effort: "medium");

    // ── 켜고 끄기 ──

    [Fact]
    public void Switch_OnePerFolder_OnlyPlainAppRooms()
    {
        var plain = App("보통", r => r with { Effort = "xhigh" });
        foreach (var (name, change) in new (string, Func<Room, Room>)[]
                 {
                     ("명령 단계", r => r with { Level = PermissionLevel.Command }), ("Codex", r => r with { Engine = RoomEngines.Codex }), ("하위 방", r => r with { IsSub = true }),
                     ("예약", r => r with { Schedule = new ScheduleMark("s", "r") }), ("빠른 질문", r => r with { Quick = true }),
                     ("워크트리", r => r with { Worktree = new WorktreeRef("x", _dir, null, "hbchat/x", "0", _dir, _dir) }),
                 })
        {
            var room = App(name, change);
            Assert.True(_hub.SetProject(room.Id, true) is { } why && why.Contains("앱 단계의 보통 방"), name);
            Assert.False(_store.Get(room.Id)!.Project, name);
        }

        Assert.Null(_hub.SetProject(plain.Id, true));
        var on = new RoomStore(Path.Combine(_dir, "data", "rooms.json")).Get(plain.Id)!;
        Assert.Equal((true, "medium"), (on.ProjectOn, on.Effort));

        var second = App("둘째");
        Assert.Contains("'보통'", _hub.SetProject(second.Id, true));
        Assert.Contains("'보통'", _hub.SetProject(_store.Create("WS", PermissionLevel.App, "opus", "대문자 이름").Id, true));
        var other = _store.Create("ws2", PermissionLevel.App, "opus", "딴 폴더");
        Assert.Null(_hub.SetProject(other.Id, true));

        // 휴지통에 넣은 사이 다른 방이 프로젝트가 되면, 꺼낸 방은 꺼진 채다
        _store.Update(plain.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        Assert.Null(_hub.SetProject(second.Id, true));
        Assert.False(_store.Get(plain.Id)!.Restored().Project);
        Assert.Null(_hub.SetProject(second.Id, false));
        Assert.False(_store.Get(second.Id)!.Project);
    }

    /// <summary>RND 사이클과는 어느 쪽을 먼저 켜도 함께 켜지고, 한쪽을 꺼도 다른 쪽은 남는다.</summary>
    [Fact]
    public void Switch_WorksTogetherWithRnd()
    {
        var room = App("연구", r => r with { Rnd = true });
        Assert.Null(_hub.SetProject(room.Id, true));
        var both = _store.Get(room.Id)!;
        Assert.Equal((true, true, true), (both.ProjectOn, both.RndOn, both.CanRnd));
        Assert.Null(_hub.SetProject(room.Id, false));
        Assert.True(_store.Get(room.Id)!.RndOn);
        Assert.True(Project().CanRnd);
    }

    /// <summary>/clear로 만든 새 방이 프로젝트를 잇고, 폴더에는 여전히 하나다.</summary>
    [Fact]
    public void Clear_MovesProject()
    {
        var old = Project();
        var sub = Sub(old, "작업");
        var fresh = App("새 방");
        _hub.MoveRelation(old.Id, fresh.Id);
        Assert.Equal((false, true, fresh.Id), (_store.Get(old.Id)!.Project, _store.Get(fresh.Id)!.ProjectOn, _store.Get(sub.Id)!.Lead));

        // 다른 총괄의 하위 방으로 들어간 프로젝트 방은 꺼지고, /clear하면 하위 관계가 옮겨진다
        Assert.Null(_hub.Unlink(fresh.Id, sub.Id));
        var lead = App("다른 총괄");
        Assert.Null(_hub.Link(lead.Id, fresh.Id));
        Assert.False(_store.Get(fresh.Id)!.Project);
        var next = App("그다음");
        _hub.MoveRelation(fresh.Id, next.Id);
        Assert.Equal((lead.Id, null), (_store.Get(next.Id)!.Lead, _store.Get(fresh.Id)!.Lead));
    }

    /// <summary>한도에 끊긴 RND 방을 /clear하면 새 방만 사이클을 잇는다 — 옛 방이 나중에 저절로 깨어나 같은 폴더에서 함께 돌지 않게.</summary>
    [Fact]
    public void Clear_TurnsRndOffInTheOldRoom()
    {
        var old = App("연구", r => r with { Rnd = true, Cut = new RoomCut("cut", CutReason.Limit, DateTimeOffset.Now) { ReserveAt = DateTimeOffset.Now.AddHours(1), Auto = 1 } });
        var fresh = App("새 방", r => SlashCommands.CarryOver(r, old));
        Assert.NotNull(old.ReserveAt);
        _hub.MoveRelation(old.Id, fresh.Id);
        Assert.Equal((false, null, true), (_store.Get(old.Id)!.Rnd, _store.Get(old.Id)!.ReserveAt, _store.Get(fresh.Id)!.RndOn));
    }

    // ── 카드 ──

    /// <summary>묻는 것을 차례로 판정하게 하고, 카드가 뜬 것의 까닭(요약)을 모은다. 카드는 모두 거절한다.</summary>
    private async Task<Dictionary<int, ApprovalView>> Ask(Room room, params (string Tool, JsonObject Input, Action? Before)[] asks)
    {
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllLines(file, asks.Select(a => a.Tool + "\t" + a.Input.ToJsonString()));
        int Answered() => File.Exists(file + ".out") ? File.ReadAllLines(file + ".out").Length : 0;
        var ch = _hub.Subscribe(room.Id);
        var cards = new Dictionary<int, ApprovalView>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        asks[0].Before?.Invoke();
        Assert.Null(_hub.Send(room.Id, "asks " + file));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
        {
            if (ev.Kind == "idle") break;
            if (ev is not { Kind: "approval", Approval: { } card }) continue;
            var at = Answered();
            cards[at] = card;
            if (at + 1 < asks.Length) asks[at + 1].Before?.Invoke();
            Assert.Null(_hub.Decide(room.Id, card.Id, ApprovalChoice.Deny, null));
        }
        _hub.Unsubscribe(room.Id, ch);
        return cards;
    }

    private static JsonObject Input(params (string Key, JsonNode? Value)[] changed)
    {
        var input = new JsonObject { ["workspace"] = "ws", ["level"] = "app", ["model"] = "opus", ["title"] = "일", ["prompt"] = "go", ["sub"] = true, ["worktree"] = true };
        foreach (var (key, value) in changed) input[key] = value;
        return input;
    }

    /// <summary>하나씩만 어긋나게 해도 카드가 뜬다. 앞 줄이 카드면 그 카드에 답하기 전에 Before를 한다.</summary>
    [Fact]
    public async Task Open_AnyMismatch_ShowsCard()
    {
        var room = Project();
        void Day(int count) => File.WriteAllText(CountFile, $$"""{"day":"{{_now:yyyy-MM-dd}}","count":{{count}}}""");
        // Why: null = 카드 없음, "" = 프로젝트 까닭이 없는 보통 카드
        (string Name, JsonObject Input, Action? Before, string? Why)[] table =
        [
            ("보통", Input(), null, null),
            ("읽기 방은 워크트리 없이", Input(("level", "read"), ("worktree", false)), null, null),
            ("하위 방 아님", Input(("sub", false)), null, ""),
            ("다른 폴더", Input(("workspace", "ws2")), null, "다른 작업 폴더"),
            ("모르는 폴더", Input(("workspace", "없음")), null, "목록에 없어"),
            ("다른 모델", Input(("model", "sonnet")), null, "다른 모델"),
            ("워크트리 없음", Input(("worktree", false)), null, "새 워크트리가 아님"),
            ("강도 xhigh", Input(("effort", "xhigh")), null, "추론 강도가"),
            ("강도 high", Input(("effort", "high")), () => _now += RoomHub.RoomOpenTicketLife + TimeSpan.FromSeconds(1), null),
            ("앱이 붙이는 줄", Input(("prompt", "go\n[첨부] C:/x")), null, "앱이 붙이는 줄"),
            ("한도 90%", Input(), () => Limit(90), "7일 한도 90%"),
            ("오늘 몫", Input(), () => { Limit(89); Day(ProjectRoom.MaxPerDay); }, "오늘 40번을 다 씀"),
            ("수 파일 깨짐", Input(), () => File.WriteAllText(CountFile, "{ 깨짐"), "프로젝트 카드"),
            ("끔", Input(), () => { File.Delete(CountFile); Assert.Null(_hub.SetProject(room.Id, false)); }, ""),
            ("다시 켬", Input(), () => Assert.Null(_hub.SetProject(room.Id, true)), null),
        ];
        var cards = await Ask(room, [.. table.Select(t => (RoomOpen.Tool, t.Input, t.Before))]);
        Assert.Equal(table.Select(t => (t.Name, t.Why is not null)), table.Select((t, i) => (t.Name, cards.ContainsKey(i))));
        Assert.All(cards, c =>
        {
            var why = table[c.Key].Why!;
            var note = c.Value.RoomOpen!.Note ?? "";
            Assert.True(why is "" ? !c.Value.Summary.Contains("프로젝트 카드") : c.Value.Summary.Contains(why == "프로젝트 카드" ? why : "프로젝트 카드: ") && (c.Value.Summary + note).Contains(why),
                $"{table[c.Key].Name}: {c.Value.Summary} / {note}");
        });
        Assert.Equal(4, Log().Split(ProjectRoom.Label).Length - 1);
        Assert.Contains("\"count\":1", File.ReadAllText(CountFile)); // 카드로 물은 것은 세지 않는다
    }

    /// <summary>한 답에서 넷을 함께 열면 넷째는 카드 — 앞의 셋이 아직 시작하지 않았어도 센다. 이미 일하는 방에 더 보내는 것은 된다.</summary>
    [Fact]
    public async Task Limit_ThreeWorking_CountsStartsBeforeTheyRun()
    {
        var room = Project();
        var sub = Sub(room, "있던 방");
        JsonObject Send(string to, string text) => new() { ["room"] = to, ["text"] = text };
        var cards = await Ask(room, (RoomRelay.SendToolFull, Send(sub.Id, "하나"), null), (RoomOpen.Tool, Input(("title", "a")), null), (RoomOpen.Tool, Input(("title", "b")), null),
            (RoomOpen.Tool, Input(("title", "c")), null), (RoomRelay.SendToolFull, Send(sub.Id, "둘"), null));
        Assert.Contains("작업방 3개가 이미 일하는 중", Assert.Single(cards).Value.Summary);
        Assert.Equal(3, cards.Keys.Single());
        // 도구가 불리지 않은 채 실행이 끝나 토큰을 거뒀다 — 센 것도 버린다
        _terminals.Tokens.Revoke(_terminals.Tokens.Issue(room.Id));
        Assert.Empty(await Ask(room, (RoomOpen.Tool, Input(("title", "d")), null)));
    }

    [Fact]
    public async Task Send_AnyMismatch_ShowsCard()
    {
        var room = Project();
        var sub = Sub(room, "작업");
        void Set(Func<Room, Room> change) => _store.Update(sub.Id, change);
        var input = new JsonObject { ["room"] = sub.Id, ["text"] = "이어서" };
        (string Name, Action? Before, string? Why)[] table =
        [
            ("강도 xhigh", () => Set(r => r with { Effort = "xhigh" }), "추론 강도가"),
            ("강도를 정하지 않음", () => Set(r => r with { Effort = null }), "추론 강도가"),
            ("그 방에만 켠 연결", () => Set(r => r with { Effort = "high", McpExtra = ["linear"] }), "그 방에만 켜진 것이 있음 (linear)"),
            ("다른 폴더", () => Set(r => r with { McpExtra = [], Workspace = "ws2" }), "다른 작업 폴더"),
            ("원래 폴더에서 고치는 방", () => Set(r => r with { Workspace = "ws", Level = PermissionLevel.App }), "워크트리 방이 아님"),
            ("한도", () => { Set(r => r with { Level = PermissionLevel.Read }); Limit(95); }, "한도 95%"),
            ("끔", () => { Limit(10); _hub.SetProject(room.Id, false); }, ""),
            ("다시 켬", () => _hub.SetProject(room.Id, true), null),
        ];
        var cards = await Ask(room, [.. table.Select(t => (RoomRelay.SendToolFull, (JsonObject)input.DeepClone(), t.Before))]);
        Assert.Equal(table.Select((t, i) => (t.Name, t.Why is not null)), table.Select((t, i) => (t.Name, cards.ContainsKey(i))));
        Assert.All(cards, c => Assert.True(table[c.Key].Why is "" ? !c.Value.Summary.Contains("프로젝트 카드") : c.Value.Summary.Contains(table[c.Key].Why!), $"{table[c.Key].Name}: {c.Value.Summary}"));
    }

    // ── 도구 ──

    private T Tool<T>(Room room, Func<IHttpContextAccessor, T> make)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[TerminalMcp.TokenHeader] = _terminals.Tokens.Issue(room.Id);
        return make(new FixedContext(context));
    }

    private sealed class FixedContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => context; set { } }
    }

    private async Task<string> FirstPrompt(string roomId, Func<Task> act)
    {
        var ch = _hub.Subscribe(roomId);
        await act();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
            if (ev is { Kind: "start", Prompt: { } prompt }) return prompt;
        throw new InvalidOperationException("시작하지 않음");
    }

    /// <summary>카드 없이 간 글은 받는 방에 "사용자가 허용한 것은 아니다"로, 카드에서 허용한 글은 전과 같게 들어간다.</summary>
    [Fact]
    public async Task Send_HeadTellsWhetherTheUserSawIt()
    {
        var room = Project();
        var sub = Sub(room, "작업");
        var tools = Tool(room, http => new RelayTools(_terminals.Tokens, _store, _hub, http));
        Assert.StartsWith("[거절]", tools.Send(sub.Id, "echo a"));

        _terminals.Tokens.Approve(room.Id, RoomRelay.SendTicket(sub.Id, project: true), "echo a");
        var auto = await FirstPrompt(sub.Id, () => { Assert.StartsWith("보냈음", tools.Send(sub.Id, "echo a")); return Task.CompletedTask; });
        Assert.StartsWith(RoomRelay.SendHead, auto);
        Assert.Contains("사용자의 승인이 아닙니다", auto);
        Assert.EndsWith("echo a", auto);
        Assert.StartsWith("[거절]", tools.Send(sub.Id, "echo a")); // 표는 한 번만

        for (var i = 0; i < 200 && _hub.IsBusy(sub.Id); i++) await Task.Delay(50);
        _terminals.Tokens.Approve(room.Id, RoomRelay.SendTicket(sub.Id), "echo b");
        var seen = await FirstPrompt(sub.Id, () => { Assert.StartsWith("보냈음", tools.Send(sub.Id, "echo b")); return Task.CompletedTask; });
        Assert.Contains("사용자가 카드에서 허용한 글입니다", seen);

        // 허용한 뒤 끄면 도구도, 차례를 기다리던 글도 가지 않는다
        for (var i = 0; i < 200 && _hub.IsBusy(sub.Id); i++) await Task.Delay(50);
        _terminals.Tokens.Approve(room.Id, RoomRelay.SendTicket(sub.Id, project: true), "echo c");
        Assert.Null(_hub.SetProject(room.Id, false));
        Assert.Contains("프로젝트가 꺼졌어요", tools.Send(sub.Id, "echo c"));
        Assert.Null(_hub.Relay(sub.Id, "echo d", project: true));
        for (var i = 0; i < 200 && _hub.IsBusy(sub.Id); i++) await Task.Delay(50);
        Assert.Contains("프로젝트가 꺼졌어요", _store.Get(sub.Id)!.LastError);
    }

    /// <summary>제목을 적지 않으면 첫 줄로 채운다 — 도구가 읽는 값과 같아야 허용한 표를 찾는다.</summary>
    [Theory]
    [InlineData("## 고칠 것  \n본문", "고칠 것")]
    [InlineData("고칠 것\r\n본문", "고칠 것")]
    [InlineData("#\n본문", null)]
    public void TitleFrom_MatchesWhatTheToolReads(string prompt, string? title) => Assert.Equal(title, ProjectRoom.TitleFrom(prompt));

    [Fact]
    public void TitleFrom_NeverCutsACharacterInHalf()
    {
        var title = ProjectRoom.TitleFrom(new string('가', 79) + "😀 뒤")!;
        Assert.Equal(new string('가', 79) + "…", title);
    }

    /// <summary>카드 없이 연 작업방: 하위 방 · 새 워크트리 · 강도, 첫 말은 앱이 전한 글로.</summary>
    [Fact]
    public async Task Open_FirstMessageIsRelayed()
    {
        var repo = TestGit.Init(Path.Combine(_dir, "ws"));
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "first");
        var room = Project();
        var tools = Tool(room, http => new RoomTools(_terminals.Tokens, _store, _hub, _worktrees, Options.Create(_options), http));
        _hub.ApproveRoomOpen(room.Id, Good with { Prompt = "run: echo" }, project: true);
        // 허용한 뒤 끄면 열리지 않는다
        Assert.Null(_hub.SetProject(room.Id, false));
        Assert.Contains("그사이 프로젝트가 꺼졌거나", await tools.Open("ws", "app", "opus", "run: echo", "일", sub: true, worktree: true, effort: "medium"));
        Assert.Single(_store.All());
        Assert.Null(_hub.SetProject(room.Id, true));

        _hub.ApproveRoomOpen(room.Id, Good with { Prompt = "run: echo" }, project: true);
        Assert.StartsWith("열었음", await tools.Open("ws", "app", "opus", "run: echo", "일", sub: true, worktree: true, effort: "medium"));
        var sub = Assert.Single(_store.All(), r => r.Title == "일");
        Assert.Equal((room.Id, "medium", true), (sub.Lead, sub.Effort, sub.Worktree is not null));
        Assert.StartsWith("[거절]", await tools.Open("ws", "app", "opus", "run: echo", "일", sub: true, worktree: true, effort: "medium"));
        for (var i = 0; i < 400 && (_hub.IsBusy(sub.Id) || _hub.StateOf(sub.Id).LastEnd is null); i++) await Task.Delay(50);
        Assert.Contains("사용자의 승인이 아닙니다", _store.Get(sub.Id)!.LastError); // echo는 받은 말을 오류로 돌려준다
    }

    // ── 규칙 ──

    [Fact]
    public void Rules_LeadAndWorker()
    {
        var plain = RoomRules.For(PermissionLevel.App, terminal: true);
        Assert.DoesNotContain("'프로젝트'를 켠", plain);
        var lead = RoomRules.For(PermissionLevel.App, terminal: true, project: true, workspace: "내 폴더");
        Assert.StartsWith(plain[..200], lead);
        Assert.Contains("'프로젝트'를 켠", lead);
        Assert.Contains($"하루 {ProjectRoom.MaxPerDay}번", lead);
        Assert.Contains("workspace는 '내 폴더'", lead); // 폴더 경로에서 짐작한 이름으로 열면 카드로 빠진다
        Assert.DoesNotContain("프로젝트의 작업방", lead);
        Assert.DoesNotContain("프로젝트의 작업방", RoomRules.For(PermissionLevel.App, terminal: true, role: RoomRole.Sub));
        var worker = RoomRules.For(PermissionLevel.App, terminal: true, role: RoomRole.Sub, project: true);
        Assert.Contains("프로젝트의 작업방", worker);
        Assert.DoesNotContain("'프로젝트'를 켠", worker);
        // 앱 도구를 붙이지 못한 실행에는 없는 도구를 알리지 않는다
        Assert.Equal(RoomRules.For(PermissionLevel.App), RoomRules.For(PermissionLevel.App, project: true));
    }
}

public sealed class ProjectSwitchTests(ChatApp app) : IClassFixture<ChatApp>
{
    /// <summary>화면 스위치: 켤 수 있는 방에만 보이고, 단계를 바꾸면 꺼져서 되돌려도 다시 켜야 한다.</summary>
    [Fact]
    public async Task Switch_ShownWhereItCanTurnOn_OffOnLevelChange()
    {
        using var client = new AppClient(app);
        var room = app.Store.Create("ws", PermissionLevel.App, "opus", null);
        async Task<HttpStatusCode> Set(bool on) => (await client.PostAsync($"/Room/{room.Id}?handler=Project", ("on", on ? "true" : "false"))).Code;
        async Task<bool?> Shown() => (bool?)(await client.GetAsync<JsonNode>($"/Room/{room.Id}?handler=ChatJson"))["project"]?["on"];
        async Task Level(string from, string to) => Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/Room/{room.Id}?handler=Settings", ("model", "opus"), ("effort", "medium"), ("level", to), ("expectedLevel", from))).Code);
        Assert.False(await Shown());
        Assert.Equal(HttpStatusCode.OK, await Set(true));
        Assert.True(await Shown());
        await Level("App", "Command");
        Assert.Null(await Shown());
        Assert.Equal(HttpStatusCode.BadRequest, await Set(true));
        await Level("Command", "App");
        Assert.False(await Shown());

        Assert.Equal(HttpStatusCode.OK, await Set(true));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/Room/{room.Id}?handler=Rnd", ("on", "true"))).Code); // RND와 함께 켜고, 스위치도 그대로 보인다
        Assert.True(await Shown());
        Assert.Equal(HttpStatusCode.OK, await Set(false));
    }
}
