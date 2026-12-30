using System.Threading.Channels;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>방의 안 멈추고 끼어들기: 넣은 말이 읽히고, 못 읽히면 어디로 가는지. 진짜 claude 대신 TestData/fake-claude-session.ps1 (2.1.358 실측 줄 차례).</summary>
public sealed class RoomSteerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hbchat-steer-").FullName;
    private readonly ChatOptions _options;
    private readonly RoomStore _store;
    private readonly RoomHub _hub;
    private readonly Room _room;
    private readonly Channel<LiveEvent> _ch;
    private readonly List<LiveEvent> _seen = [];
    private int _launched;
    private Action? _onLaunch;

    public RoomSteerTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "ws"));
        Directory.CreateDirectory(Path.Combine(_dir, "projects"));
        File.WriteAllText(Path.Combine(_dir, "ws", ".mcp.json"), """{"mcpServers":{"hb-orchestration":{"command":"dotnet"}}}""");
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws") },
        };
        _store = new RoomStore(Path.Combine(_dir, "data", "rooms.json"));
        _room = _store.Create("ws", PermissionLevel.Command, "opus", null);
        var script = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-claude-session.ps1");
        _hub = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options))
        {
            Queues = Files,
            ProcessFactory = (_, spec, workspace) =>
            {
                Interlocked.Increment(ref _launched);
                _onLaunch?.Invoke();
                return new ProcessSpec("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, spec.SessionId], workspace);
            },
            SessionTimings = new() { IdleGrace = TimeSpan.FromSeconds(1.5), CloseGrace = TimeSpan.FromSeconds(1) },
        };
        _ch = _hub.Subscribe(_room.Id);
    }

    public void Dispose()
    {
        _hub.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private RoomQueues Files => new(() => Path.Combine(_dir, "data"));

    private string Gate(string name) => Path.Combine(_dir, name);
    private void Open(string name) => File.WriteAllText(Gate(name), "");

    /// <summary>조건에 맞는 알림까지 읽는다 — 읽은 것은 _seen에 쌓인다.</summary>
    private async Task<LiveEvent> Until(Func<LiveEvent, bool> last)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await foreach (var ev in _ch.Reader.ReadAllAsync(cts.Token))
            {
                _seen.Add(ev);
                if (last(ev)) return ev;
            }
        }
        catch (OperationCanceledException) { }
        throw new TimeoutException("기다리던 알림이 오지 않음. 본 알림: " + string.Join(", ", _seen.Select(e => $"{e.Kind}({e.Prompt ?? e.Text})")));
    }

    private Task<LiveEvent> Until(string kind) => Until(e => e.Kind == kind);

    /// <summary>말을 보내고 지휘자가 받을 때까지.</summary>
    private async Task Answering(string prompt)
    {
        Assert.Null(_hub.Send(_room.Id, prompt));
        for (var i = 0; i < 1000 && !_hub.AnsweringUser(_room.Id); i++) await Task.Delay(20);
        Assert.True(_hub.AnsweringUser(_room.Id));
    }

    /// <summary>안 읽힌 채 넣은 말 — 그 알림의 칩.</summary>
    private async Task<QueuedMessage> Steered(string text)
    {
        Assert.Null(_hub.Steer(_room.Id, text));
        return (await Until(e => e.Steered?.Any(m => m.Text == text) == true)).Steered!.Single(m => m.Text == text);
    }

    private static string[] Texts(IEnumerable<QueuedMessage>? items) => [.. (items ?? []).Select(m => m.Text)];
    private string[] Starts => [.. _seen.Where(e => e.Kind == "start").Select(e => e.Prompt ?? "(자동)")];
    private int Ends => _seen.Count(e => e.Kind == "end");

    /// <summary>도구가 도는 중에 넣으면 같은 답에서 읽는다. 읽혀 기록에 들어갈 때까지 대기열 파일에 있고, 새로 연 화면도 어디까지 읽었는지 안다.</summary>
    [Fact]
    public async Task DuringTool_IsReadInTheSameAnswer()
    {
        await Answering($"tools {Gate("t")} {Gate("end")}");
        Assert.Null(_hub.Send(_room.Id, "say waiting"));
        await Steered("one");
        await Steered("two");
        // 파일에는 넣은 말이 기다리는 말보다 먼저 — 받았는지 알 수 없는 말로
        Assert.Equal([("tools", true), ("one", true), ("two", true), ("say", false)], Files.Read(_room.Id)!.Select(m => (m.Text.Split(' ')[0], m.Unsure is true)));
        var before = Snapshot();
        Assert.Equal(["one", "two"], Texts(before.Steered));
        Assert.Equal(["say waiting"], Texts(before.PendingItems));
        Assert.Null(before.Said);

        Open("t");
        var said = await Until("said");
        Assert.Equal(("one", "two"), (said.Text, string.Join(",", Texts(said.Steered))));
        said = await Until("said");
        Assert.Equal(("two", null), (said.Text, said.Steered));
        var after = Snapshot();
        Assert.Equal(["one", "two"], after.Said!);
        Assert.NotNull(after.StartedAt);

        Open("end");
        var end = await Until("end");
        Assert.Equal((true, null), (end.Ok, end.Unsent));
        await Until("idle");
        Assert.Equal(2, Ends);
        Assert.Equal("say waiting", Starts[^1]);
        Assert.Null(Files.Read(_room.Id)!.FirstOrDefault());
        Assert.Equal(1, _launched);
    }

    private LiveEvent Snapshot()
    {
        var ch = _hub.Subscribe(_room.Id);
        Assert.True(ch.Reader.TryRead(out var first));
        _hub.Unsubscribe(_room.Id, ch);
        return first;
    }

    /// <summary>글만 쓰다 답이 끝나 새 턴으로 읽혀도 화면은 한 답이다 — 끝 알림은 한 번, 기다리던 말은 그 뒤에.</summary>
    [Fact]
    public async Task ReadAsNextTurn_StaysOneAnswer()
    {
        await Answering($"fgfile {Gate("fg")}");
        Assert.Null(_hub.Send(_room.Id, "say waiting"));
        await Steered($"fgfile {Gate("fg2")}");
        Open("fg");
        await Until("said");
        Assert.Equal(0, Ends);
        Assert.True(_hub.IsBusy(_room.Id));
        await Steered("say last"); // 이어지는 턴에도 넣는다
        Open("fg2");
        await Until("end");
        Assert.Equal(["say last"], _seen.Where(e => e.Kind == "said").Skip(1).Select(e => e.Text!));
        await Until("idle");
        Assert.Equal((2, "say waiting"), (Ends, Starts[^1]));
        Assert.Equal(1, _launched);
    }

    /// <summary>지휘자가 첫 말을 받기 전에 넣으면 기다리는 말에 두었다가 받는 순간 차례대로 넣는다. 칩으로 넣어도 같다.</summary>
    [Fact]
    public async Task BeforeFirstMessageIsReceived_WaitsThenGoesIn()
    {
        Assert.Null(_hub.Send(_room.Id, $"tools {Gate("t")} {Gate("end")}"));
        await Until("start");
        Assert.Null(_hub.Send(_room.Id, "chip"));
        var chip = (await Until("queued")).PendingItems!.Single();
        Assert.Null(_hub.Send(_room.Id, "say waiting"));
        Assert.Null(_hub.Steer(_room.Id, "typed"));
        Assert.Equal(["chip", "say waiting", "typed"], (await Until(e => e.Pending is { Count: 3 })).Pending!);
        Assert.Null(_hub.SteerQueued(_room.Id, chip.Id));
        var all = await Until(e => e.Steered is { Count: 2 });
        Assert.Equal(["chip", "typed"], Texts(all.Steered));
        Assert.Equal(["say waiting"], Texts(all.PendingItems));
        Open("t");
        Open("end");
        await Until("idle");
        Assert.Equal(["chip", "typed"], _seen.Where(e => e.Kind == "said").Select(e => e.Text!));
        Assert.Equal(2, Ends);
    }

    /// <summary>'/명령' · 외부 요청 말 · 총괄 방 글은 넣지 않는다. 너무 긴 말은 까닭을 돌려준다. 쉬는 방이면 보통 보내기.</summary>
    [Fact]
    public async Task WhatCannotGoIn_Waits()
    {
        Assert.Null(_hub.Steer(_room.Id, "say idle"));
        await Until("idle");
        Assert.Equal(["say idle"], Starts);

        await Answering($"tools {Gate("t")} {Gate("end")}");
        Assert.Null(_hub.Steer(_room.Id, " /compact"));
        Assert.Null(_hub.Send(_room.Id, "say picked", new ModePick("design_main", new Dictionary<string, ModeRowPick>()), interrupt: false));
        Assert.Null(_hub.Relay(_room.Id, "총괄 글"));
        Assert.Null(_hub.Send(_room.Id, "say plain"));
        var items = (await Until(e => e.Pending is { Count: 4 })).PendingItems!;
        Assert.Equal([false, false, false, true], items.Select(m => m.CanSteer));
        foreach (var m in items.Take(3)) Assert.Equal("지금은 넣을 수 없어요 — 답이 끝나면 보내요.", _hub.SteerQueued(_room.Id, m.Id));
        Assert.NotNull(_hub.SteerQueued(_room.Id, "nope"));
        var tooLong = new string('가', 50_000); // 글자 수 상한 안이지만 한 줄이 120KB를 넘는다
        Assert.StartsWith("말이 너무 길어요", _hub.Steer(_room.Id, tooLong));
        Assert.Null(Snapshot().Steered);
        Assert.Equal(4, Snapshot().Pending!.Count);
        _hub.Stop(_room.Id);
        await Until("idle");
    }

    /// <summary>무르기: 안 읽힌 말은 사라지고, 읽힌 말은 못 무른다. 기다리는 말도 같은 길로 뺀다.</summary>
    [Fact]
    public async Task Cancel_OnlyBeforeRead()
    {
        await Answering($"tools {Gate("t")} {Gate("end")}");
        var gone = await Steered("gone");
        var kept = await Steered("kept");
        Assert.Null(await _hub.CancelQueuedAsync(_room.Id, gone.Id));
        Assert.Equal(["kept"], Texts((await Until("queued")).Steered));
        Assert.Equal(2, Files.Read(_room.Id)!.Count);
        Assert.Null(_hub.Send(_room.Id, "say waiting"));
        Assert.Null(await _hub.CancelQueuedAsync(_room.Id, (await Until(e => e.Pending is { Count: 1 })).PendingItems![0].Id));
        Open("t");
        await Until("said");
        Assert.Equal("이미 읽었어요.", await _hub.CancelQueuedAsync(_room.Id, kept.Id));
        Open("end");
        Assert.Null((await Until("end")).Unsent);
        Assert.Equal(["kept"], _seen.Where(e => e.Kind == "said").Select(e => e.Text!));
        await Until("idle");
        Assert.Single(Starts);
    }

    /// <summary>멈추고 보내면 안 읽힌 말은 새 말 바로 뒤에서 넣은 차례대로 기다린다 — 다른 기다리는 말보다 먼저.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptAndSend_PutsUnreadRightAfter(bool chip)
    {
        await Answering($"fgfile {Gate("fg")}");
        Assert.Null(_hub.Send(_room.Id, "say waiting"));
        if (chip) Assert.Null(_hub.Send(_room.Id, "say now"));
        await Steered("say one");
        var last = await Steered("say two");
        Assert.Null(chip ? _hub.SendNow(_room.Id, Snapshot().PendingItems!.Single(m => m.Text == "say now").Id) : _hub.Interrupt(_room.Id, "say now"));
        Assert.Equal("멈추고 보내기로 멈춤", (await Until("end")).Text);
        await Until("idle");
        Assert.Equal(["say now", "say one", "say two", "say waiting"], Starts[1..]);
        Assert.DoesNotContain(_seen, e => e.Kind == "said" || e.Unsent is not null);
        Assert.Equal((5, 1), (Ends, _launched));
    }

    /// <summary>멈추기가 안 돼 실행째 끝냈으면 넣은 말이 읽혔는지 알 수 없다 — 보내지 못한 말로.</summary>
    [Fact]
    public async Task InterruptRefused_KeepsUnreadAsUnsent()
    {
        await Answering("nointerrupt");
        await Until("idle");
        await Answering($"fgfile {Gate("fg")}");
        await Steered("say mine");
        Assert.Null(_hub.Interrupt(_room.Id, "say now"));
        var left = Assert.Single((await Until("end")).Unsent!);
        Assert.Equal(("say mine", true), (left.Text, left.Unsure));
        await Until("idle");
        Assert.Equal("say now", Starts[^1]);
        Assert.Equal("say mine", Assert.Single(Files.Read(_room.Id)!).Text);
    }

    /// <summary>중지는 기다리는 말처럼 넣은 말도 지운다.</summary>
    [Fact]
    public async Task Stop_ClearsUnread()
    {
        await Answering($"fgfile {Gate("fg")}");
        await Steered("say mine");
        _hub.Stop(_room.Id);
        Assert.Null((await Until("end")).Unsent);
        await Until("idle");
        Assert.Empty(Files.Read(_room.Id)!);
        Assert.Single(Starts);
    }

    /// <summary>방 설정이 바뀌어 답 끝에 실행을 닫기로 하면 안 읽힌 말을 거둬 새 실행으로 보낸다. 그 뒤 넣는 말도 기다린다.</summary>
    [Fact]
    public async Task ClosingAfterThisAnswer_SendsUnreadToTheNewRun()
    {
        await Answering($"fgfile {Gate("fg")}");
        await Steered("say mine");
        _hub.EndRest(_room.Id, "settings", afterTurn: true);
        Assert.Equal(["say mine"], (await Until(e => e.Pending is { Count: 1 })).Pending!);
        Assert.Null(_hub.Steer(_room.Id, "say later"));
        Assert.Equal(["say mine", "say later"], (await Until("queued")).Pending!);
        Open("fg");
        await Until("idle");
        Assert.Equal(["say mine", "say later"], Starts[1..]);
        Assert.Equal((3, 2), (Ends, _launched));
    }

    /// <summary>읽히기 전에 실행이 죽거나 CLI가 시작하지 않으면 보내지 못한 말로 — 저절로 다시 보내지 않는다.</summary>
    [Theory]
    [InlineData("diefile")]
    [InlineData("deaf")]
    public async Task NeverRead_BecomesUnsent(string how)
    {
        _hub.SessionTimings = _hub.SessionTimings! with { ControlTimeout = TimeSpan.FromSeconds(2) };
        await Answering($"{how} {Gate("x")}");
        await Steered("say mine");
        Open("x");
        var end = await Until("end");
        Assert.Equal(how == "deaf", end.Ok);
        // diefile: 가짜 claude는 기록을 쓰지 않아 첫 말도 보내지 못한 말이 된다 — 입력칸에 돌려준 말이 목록 끝이라 화면이 그것을 뺀다
        Assert.Equal(how == "deaf" ? 1 : 2, end.Unsent!.Count);
        Assert.Equal(("say mine", true), (end.Unsent[0].Text, end.Unsent[0].Unsure));
        if (how != "deaf") Assert.Equal(end.Prompt!, end.Unsent[^1].Text);
        await Until("idle");
        Assert.Single(Starts);
        Assert.Equal("say mine", Files.Read(_room.Id)![0].Text);
        Assert.Null(Snapshot().Steered);
    }

    /// <summary>읽혔지만 기록에 들어간 것을 보기 전에 실행이 죽어도 말이 사라지지 않는다. 사용자가 멈춘 것이면 남기지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadThenDied_BecomesUnsent(bool stopped)
    {
        await Answering($"toolsdie {Gate("t")} {Gate("x")}");
        await Steered("say mine");
        Open("t");
        await Until("said");
        if (stopped) _hub.StopTurn(_room.Id);
        else Open("x");
        var left = (await Until("end")).Unsent?.SingleOrDefault(m => m.Text == "say mine");
        Assert.Equal(stopped ? null : true, left?.Unsure);
    }

    /// <summary>읽고 답까지 끝났으면 보내지 못한 말이 아니다 — 파일에도 남지 않는다.</summary>
    [Fact]
    public async Task ReadThenAnswered_LeavesNothing()
    {
        await Answering($"asktools {Gate("t")} {Gate("end")}");
        _hub.Decide(_room.Id, (await Until("approval")).Approval!.Id, ApprovalChoice.Allow, null);
        await Steered("say mine");
        Open("t");
        await Until("said");
        Open("end");
        Assert.Null((await Until("end")).Unsent);
        Assert.Empty(Files.Read(_room.Id)!);
    }

    /// <summary>하위 방이 답하는 중에 읽은 말도 새 일이다 — 그 앞에 한 보고는 옛것이 된다.</summary>
    [Fact]
    public async Task ReadInSubRoom_IsNewWork()
    {
        _store.Update(_room.Id, r => r with { IsSub = true });
        await Answering($"tools {Gate("t")} {Gate("end")}");
        _store.Update(_room.Id, r => r with { Report = new RoomReport("r1", RoomReportKind.Done, "끝", DateTimeOffset.Now) });
        await Steered("one");
        Assert.True(RoomList.Reported(_store.Get(_room.Id)!)); // 아직 읽지 않았다
        Open("t");
        await Until("said");
        Assert.False(RoomList.Reported(_store.Get(_room.Id)!));
        Open("end");
        await Until("idle");
    }

    /// <summary>답하는 사이 방 설정이 바뀌었으면 옛 설정으로 도는 답에 넣지 않는다 — 기다렸다가 새 설정으로 띄운 실행에.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingsChanged_WaitsForTheNewRun(bool plan)
    {
        await Answering($"tools {Gate("t")} {Gate("end")}");
        _store.Update(_room.Id, r => plan ? r with { PlanNext = true } : r with { McpOff = ["hb-orchestration"] });
        Assert.Null(_hub.Steer(_room.Id, "say typed"));
        var chip = (await Until(e => e.Pending is { Count: 1 })).PendingItems![0];
        Assert.Equal("지금은 넣을 수 없어요 — 답이 끝나면 보내요.", _hub.SteerQueued(_room.Id, chip.Id));
        Open("t");
        Open("end");
        await Until("idle");
        Assert.DoesNotContain(_seen, e => e.Kind == "said" || e.Steered is not null);
        Assert.Equal(("say typed", 2), (Starts[^1], _launched));
    }

    /// <summary>지휘자가 첫 말을 받기 전에 넣고 설정도 바뀌면 받는 순간에도 넣지 않는다.</summary>
    [Fact]
    public async Task SettingsChangedBeforeHeard_WaitsForTheNewRun()
    {
        _onLaunch = () =>
        {
            if (_launched > 1) return;
            Assert.Null(_hub.Steer(_room.Id, "say typed"));
            _store.Update(_room.Id, r => r with { PlanNext = true });
        };
        Assert.Null(_hub.Send(_room.Id, "say first"));
        await Until("idle");
        Assert.DoesNotContain(_seen, e => e.Kind == "said" || e.Steered is not null);
        Assert.Equal(["say first", "say typed"], Starts);
        Assert.Equal(2, _launched);
    }

    /// <summary>넣으려던 답이 받기 전에 실패했으면 그 뒤에는 차례대로 돈다 — 엉뚱한 다음 답에 들어가지 않는다.</summary>
    [Fact]
    public async Task TurnFailsBeforeHeard_DoesNotGoIntoTheNextOne()
    {
        _onLaunch = () =>
        {
            if (_launched > 1) return;
            Assert.Null(_hub.Send(_room.Id, $"tools {Gate("t")} {Gate("end")}"));
            Assert.Null(_hub.Steer(_room.Id, "say typed"));
            throw new InvalidOperationException("띄우지 못함");
        };
        Assert.Null(_hub.Send(_room.Id, "say first"));
        Open("t");
        Open("end");
        await Until("idle");
        Assert.DoesNotContain(_seen, e => e.Kind == "said");
        Assert.Equal(["say first", $"tools {Gate("t")} {Gate("end")}", "say typed"], Starts);
    }

    /// <summary>"이 턴 동안 묻지 않기"는 넣은 말이 새 답이 될 때 꺼진다. 하던 일 도중에 읽히면 그 일이 아직 도는 중이라 그대로다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurnTrust_EndsOnlyWhenItBecomesANewAnswer(bool during)
    {
        Assert.Null(_hub.Send(_room.Id, during ? $"asktools {Gate("t")} {Gate("end")}" : "ask"));
        var first = (await Until("approval")).Approval!;
        await Steered(during ? "say mine" : "ask");
        Assert.Null(_hub.Decide(_room.Id, first.Id, ApprovalChoice.AllowTurn, null));
        Open("t");
        await Until("said");
        if (during)
        {
            Open("end");
            await Until("end");
            Assert.Equal([true], _seen.Where(e => e.Kind == "trust").Select(e => e.Trust ?? false));
            return;
        }
        var second = (await Until("approval")).Approval!;
        Assert.Equal([true, false], _seen.Where(e => e.Kind == "trust").Select(e => e.Trust ?? false));
        Assert.Null(_hub.Decide(_room.Id, second.Id, ApprovalChoice.Allow, null));
        Assert.True((await Until("end")).Ok);
        Assert.Equal(1, Ends);
    }

    /// <summary>앞부분이 오류로 끝나고 넣은 말로 이어지면 그 오류를 한 줄로 알린다 — 끝 알림은 마지막 것만 말한다.</summary>
    [Fact]
    public async Task FailedThenContinued_TellsTheError()
    {
        await Answering($"failfile {Gate("x")}");
        await Steered("say mine");
        Open("x");
        Assert.True((await Until("end")).Ok);
        Assert.Contains("fake failed", _seen.Single(e => e.Kind == "notice").Text);
    }

    /// <summary>길이는 넣는 줄 모양 그대로 잰다 — 상한에 걸친 말이 넣을 때만 상한을 넘지 않게.</summary>
    [Fact]
    public async Task Length_IsMeasuredAsWritten()
    {
        await Answering($"tools {Gate("t")} {Gate("end")}");
        static int Bytes(string text, bool next) => System.Text.Encoding.UTF8.GetByteCount(ClaudeRunner.UserLine(text, Guid.Empty.ToString("D"), next));
        var text = new string('가', 30_000);
        text += new string('a', ClaudeRunner.MaxStdinLineBytes - Bytes(text, next: false));
        Assert.True(Bytes(text, next: false) <= ClaudeRunner.MaxStdinLineBytes && Bytes(text, next: true) > ClaudeRunner.MaxStdinLineBytes);
        Assert.StartsWith("말이 너무 길어요", _hub.Steer(_room.Id, text));
        _hub.Stop(_room.Id);
        await Until("idle");
    }

    /// <summary>승인 카드가 떠 있을 때 넣어도 카드는 그대로다.</summary>
    [Fact]
    public async Task ApprovalCard_StaysOpen()
    {
        Assert.Null(_hub.Send(_room.Id, "ask"));
        var card = (await Until("approval")).Approval!;
        await Steered("say mine");
        Assert.DoesNotContain(_seen, e => e.Kind == "approval-done");
        Assert.Null(_hub.Decide(_room.Id, card.Id, ApprovalChoice.Allow, null));
        await Until("said");
        Assert.Equal("허용", _seen.Single(e => e.Kind == "approval-done").Text);
        Assert.True((await Until("end")).Ok);
        Assert.Equal(1, Ends);
    }

    /// <summary>스스로 시작한 답에도 넣는다. 그 답을 멈추고 보내면 실행째 끝나므로 안 읽힌 말은 보내지 못한 말로 간다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticAnswer_TakesItToo(bool interrupt)
    {
        Assert.Null(_hub.Send(_room.Id, $"autotools {Gate("bg")} a1 {Gate("t")} {Gate("end")}"));
        await Until("idle");
        Open("bg");
        await Until("start");
        await Steered("say mine");
        if (interrupt)
        {
            Assert.Null(_hub.Interrupt(_room.Id, "say now"));
            Assert.Equal(["say mine"], Texts((await Until("end")).Unsent));
            await Until("idle");
            Assert.Equal("say now", Starts[^1]);
            return;
        }
        Open("t");
        Assert.Equal("say mine", (await Until("said")).Text);
        Open("end");
        Assert.Null((await Until("end")).Unsent);
        await Until("idle");
        Assert.Equal(1, _launched);
    }

    /// <summary>앱이 꺼지면 안 읽힌 말도 남아 있다가 다시 켤 때 보내지 못한 말로 보인다.</summary>
    [Fact]
    public async Task AppCloses_KeepsUnread()
    {
        await Answering($"fgfile {Gate("fg")}");
        await Steered("say mine");
        _hub.Dispose();
        using var again = new RoomHub(_store, new ChatTranscripts(() => Path.Combine(_dir, "projects")), Options.Create(_options)) { Queues = Files };
        Assert.True(again.Subscribe(_room.Id).Reader.TryRead(out var first));
        Assert.Equal([$"fgfile {Gate("fg")}", "say mine"], Texts(first.Unsent));
        Assert.All(first.Unsent!, m => Assert.True(m.Unsure));
        Assert.False(again.IsBusy(_room.Id));
    }
}
