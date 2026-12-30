using System.Threading.Channels;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>쉬는 동안 대화 요약 (RoomHub.IdleCompact). 가짜 CLI의 /compact는 작업 폴더의 파일로 붙잡거나 실패시킨다 (compact-hold · compact-go · compact-fail).</summary>
public sealed class RoomIdleCompactTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-idle-" + Guid.NewGuid().ToString("N"));
    private readonly RoomStore _store;
    private readonly ChatOptions _options;
    private readonly List<RoomHub> _hubs = [];

    public RoomIdleCompactTests()
    {
        Directory.CreateDirectory(Ws);
        Directory.CreateDirectory(Path.Combine(_dir, "projects"));
        File.WriteAllText(Path.Combine(Ws, ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Ws },
            IdleCompact = new SwitchStore(Path.Combine(_dir, "data", "idle-compact.json")),
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
    }

    public void Dispose()
    {
        foreach (var hub in _hubs) hub.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Ws => Path.Combine(_dir, "ws");

    private RoomHub Start(double after = 0.3)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude-session.ps1");
        var hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Log = new ApprovalLog(() => _options.DataFolder),
            ProcessFactory = (_, spec, workspace) =>
                new ProcessSpec("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, spec.SessionId], workspace),
            SessionTimings = new() { IdleGrace = TimeSpan.FromSeconds(1.5), CloseGrace = TimeSpan.FromSeconds(1) },
            IdleCompactAfter = TimeSpan.FromSeconds(after),
        };
        _hubs.Add(hub);
        return hub;
    }

    private Room NewRoom() => _store.Create("ws", PermissionLevel.Command, "opus", null);

    private void Put(string file) => File.WriteAllText(Path.Combine(Ws, file), "");

    /// <summary>이 알림이 올 때까지 (그것까지) 읽는다. 표정 · 목록 알림도 돌려준다.</summary>
    private static async Task<List<LiveEvent>> Until(Channel<LiveEvent> ch, Func<LiveEvent, bool> last)
    {
        var seen = new List<LiveEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var ev in ch.Reader.ReadAllAsync(cts.Token))
        {
            seen.Add(ev);
            if (last(ev)) return seen;
        }
        throw new InvalidOperationException("알림이 끝남");
    }

    private static async Task<List<LiveEvent>> Say(RoomHub hub, Channel<LiveEvent> ch, Room room, string text)
    {
        Assert.Null(hub.Send(room.Id, text));
        return await Until(ch, e => e.Kind == "idle");
    }

    /// <summary>그동안 새 턴이 시작되지 않는다.</summary>
    private static async Task Quiet(Channel<LiveEvent> ch, double seconds = 1.5)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        while (ch.Reader.TryRead(out var ev)) Assert.NotEqual("start", ev.Kind);
    }

    private IReadOnlyList<string> Notes(Room room) =>
        [.. new RoomNotes(() => _options.DataFolder).Notes(room.Id).Select(n => n.Text).Where(t => t.Contains("요약"))];

    /// <summary>요약하는 동안에도 쉬는 방으로 보이고, 앞 답의 끝 · 때는 그대로다. 요약했다는 줄은 하나.</summary>
    [Fact]
    public async Task LongTalk_IsCompactedQuietly_Once()
    {
        Put("compact-hold");
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        var (before, saved) = (hub.StateOf(room.Id), _store.Get(room.Id)!);

        var seen = await Until(ch, e => e is { Kind: "compacting", Compacting: true });
        Assert.Null(seen.Single(e => e.Kind == "start").Prompt); // 사용자가 쓴 말이 아니다
        Assert.True(hub.IsBusy(room.Id));
        Assert.Equal(before, hub.StateOf(room.Id));
        Assert.True(_store.Get(room.Id)!.RunCompacts);
        Assert.True(hub.IsCompactingIdle(room.Id));
        Assert.Equal(RoomHub.CompactingIdle, (await hub.PreviewUndoAsync(room.Id)).Error); // 쉬는 것으로 보이는 방이라 까닭을 따로 말한다

        Put("compact-go");
        seen = await Until(ch, e => e.Kind == "idle");
        Assert.DoesNotContain(seen, e => e.Kind == "face");
        var end = seen.Single(e => e.Kind == "end");
        Assert.True(end.Ok, end.Text);
        Assert.Null(end.Face);
        Assert.Equal(before, hub.StateOf(room.Id));
        var now = _store.Get(room.Id)!;
        Assert.Equal((null, saved.LastRunAt, null, null), (now.ContextTokens, now.LastRunAt, now.LastError, now.RunStartedAt));
        Assert.Contains("약 20만 토큰", Assert.Single(Notes(room)));
        await Quiet(ch);
        Assert.False(hub.IsCompactingIdle(room.Id));
        Assert.True(_store.Get(room.Id)!.RunCompacts); // 답을 되돌릴 때 본다 — 다음 답이 시작하면 바뀐다
        await Say(hub, ch, room, "say next");
        Assert.False(_store.Get(room.Id)!.RunCompacts);
    }

    /// <summary>중지로 멈춘 보고 받기는 앱이 건 요약이 끝나도 멈춘 채고, 요약만 중지한 것은 보고 받기를 멈추지 않는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Compacting_LeavesReportsAsTheyWere(bool stopped)
    {
        Put("compact-hold");
        var (hub, room) = (Start(after: 1), NewRoom());
        _store.Update(NewRoom().Id, r => r with { IsSub = true, Lead = room.Id });
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        if (stopped) _store.Update(room.Id, r => r with { ReportsStopped = true });
        await Until(ch, e => e is { Kind: "compacting", Compacting: true });
        if (stopped) Put("compact-go");
        else hub.Stop(room.Id);
        await Until(ch, e => e.Kind == "idle");
        Assert.Equal(stopped, _store.Get(room.Id)!.ReportsStopped);
    }

    [Fact]
    public async Task ShortTalk_AndSwitchedOff_AreLeftAlone()
    {
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 150000");
        await Quiet(ch);
        Assert.Null(_options.IdleCompact!.Set(false));
        await Say(hub, ch, room, "use 200000");
        await Quiet(ch);
    }

    /// <summary>기다리는 사이 온 말이 먼저다 — 그 답이 끝난 때부터 다시 센다.</summary>
    [Fact]
    public async Task MessageBeforeItStarts_PutsItOff()
    {
        var (hub, room) = (Start(after: 3), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        Assert.Null(hub.Send(room.Id, "fg 4000")); // 처음 세던 때(3초)를 답하는 중에 넘긴다
        var seen = await Until(ch, e => e.Kind == "idle");
        Assert.Equal("fg 4000", seen.Single(e => e.Kind == "start").Prompt);
        await Quiet(ch, 1);
        Assert.Null((await Until(ch, e => e.Kind == "start")).Last().Prompt);
    }

    /// <summary>요약하는 사이 온 말은 끼워 넣지 않고 기다렸다가 이어 답한다.</summary>
    [Fact]
    public async Task MessageWhileCompacting_IsAnsweredAfterIt()
    {
        Put("compact-hold");
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        await Until(ch, e => e is { Kind: "compacting", Compacting: true });
        Assert.Null(hub.Send(room.Id, "say after"));
        await Task.Delay(300);
        Put("compact-go");
        var seen = await Until(ch, e => e.Kind == "idle");
        Assert.Equal("say after", seen.Single(e => e.Kind == "start").Prompt);
        Assert.Equal(2, seen.Count(e => e.Kind == "end"));
        Assert.All(seen.Where(e => e.Kind == "end"), e => Assert.True(e.Ok, e.Text));
        Assert.Single(Notes(room));
    }

    /// <summary>앞 답에 뜬 경고는 자리를 비운 사이 요약해도 남는다.</summary>
    [Fact]
    public async Task NoticeOfTheLastAnswer_Stays()
    {
        var (hub, room) = (Start(), NewRoom());
        var transcript = Path.Combine(_dir, "projects", "F--ws", room.SessionId + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        await File.WriteAllTextAsync(transcript, "{\"type\":\"user\"}\n");
        _store.Update(room.Id, r => r with { KnownSize = 1 }); // 앱 밖에서 바뀐 대화
        var ch = hub.Subscribe(room.Id);
        var notice = (await Say(hub, ch, room, "use 200000")).Last(e => e.Kind == "notice").Text;
        Assert.NotNull(notice);
        var seen = await Until(ch, e => e.Kind == "idle");
        Assert.Equal(notice, seen.SkipWhile(e => e.Kind != "start").Single(e => e.Kind == "notice").Text);
    }

    /// <summary>실패는 방의 실패가 아니다 — 까닭만 말하고, 다음 답이 끝나기 전에는 다시 해 보지 않는다.</summary>
    [Fact]
    public async Task Failure_IsNotTheRoomsFailure_AndIsNotRepeated()
    {
        Put("compact-fail");
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        var before = hub.StateOf(room.Id);
        var end = (await Until(ch, e => e.Kind == "end")).Last();
        Assert.False(end.Ok);
        Assert.StartsWith("쉬는 동안 대화를 요약하지 못했어요: ", end.Text);
        await Until(ch, e => e.Kind == "idle");
        Assert.Equal(before, hub.StateOf(room.Id));
        Assert.Null(_store.Get(room.Id)!.LastError);
        Assert.Empty(Notes(room));
        await Quiet(ch);

        await Say(hub, ch, room, "say next");
        Assert.Null((await Until(ch, e => e.Kind == "start")).Last().Prompt);
        await Until(ch, e => e.Kind == "idle");
    }

    /// <summary>백그라운드 작업이 돌면 그 결과로 이어지는 답이 먼저다.</summary>
    [Fact]
    public async Task BackgroundTask_ComesFirst()
    {
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        await Until(ch, e => e.Kind == "idle"); // 요약
        Assert.Null(hub.Send(room.Id, $"bgfile {Path.Combine(_dir, "done")} t1"));
        await Until(ch, e => e.Kind == "idle");
        _store.Update(room.Id, r => r with { ContextTokens = 200_000 });
        await Quiet(ch);
        File.WriteAllText(Path.Combine(_dir, "done"), "");
        var starts = 0;
        await Until(ch, e => e.Kind == "start" && ++starts == 2); // 이어 답한 뒤 요약
        await Until(ch, e => e.Kind == "idle");
        Assert.Equal(2, Notes(room).Count);
    }

    /// <summary>요약하다 앱이 꺼지면 끊긴 답도, 앱 밖에서 바뀐 대화도 아니다.</summary>
    [Fact]
    public async Task AppExitWhileCompacting_LeavesNoCut()
    {
        Put("compact-hold");
        var (hub, room) = (Start(), NewRoom());
        var ch = hub.Subscribe(room.Id);
        await Say(hub, ch, room, "use 200000");
        await Until(ch, e => e is { Kind: "compacting", Compacting: true });
        hub.Dispose();
        Assert.NotNull(_store.Get(room.Id)!.RunStartedAt);
        var transcript = Path.Combine(_dir, "projects", "F--ws", room.SessionId + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        await File.WriteAllTextAsync(transcript, "{\"type\":\"user\"}\n");

        var next = Start();
        next.MarkCuts();
        var now = _store.Get(room.Id)!;
        Assert.Equal((null, null, new FileInfo(transcript).Length), (now.Cut, now.RunStartedAt, now.KnownSize!.Value));
    }

    [Fact]
    public void Rooms_ThatAreSkipped()
    {
        var room = NewRoom() with { Level = PermissionLevel.App, ContextTokens = 200_000 };
        Assert.True(RoomHub.WorthCompacting(room));
        Assert.False(RoomHub.WorthCompacting(room with { ContextTokens = null }));
        Assert.False(RoomHub.WorthCompacting(room with { Rnd = true }));
        Assert.True(RoomHub.WorthCompacting(room with { Rnd = true, Project = true }));
        Assert.False(RoomHub.WorthCompacting(room with { Engine = RoomEngines.Codex }));
        Assert.False(RoomHub.WorthCompacting(room with { DeletedAt = DateTimeOffset.Now }));
        var sub = room with { IsSub = true, Lead = "0123456789ab" };
        Assert.True(RoomHub.WorthCompacting(sub));
        Assert.True(RoomHub.WorthCompacting(sub with { Report = new("1", RoomReportKind.Blocked, "막힘", DateTimeOffset.Now) }));
        Assert.False(RoomHub.WorthCompacting(sub with { Report = new("1", RoomReportKind.Done, "끝", DateTimeOffset.Now) }));
    }
}
