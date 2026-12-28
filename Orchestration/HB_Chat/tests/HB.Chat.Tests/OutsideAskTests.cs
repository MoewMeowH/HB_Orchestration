using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Chat;
using Microsoft.Extensions.Options;

namespace HB.Chat.Tests;

/// <summary>밖에 물어보기: RoomHub + OutsideAsks, Codex는 메모리 app-server(<see cref="FakeAppServer"/>), agy는 줄을 흘리는 가짜.</summary>
public sealed class OutsideAskTests : IDisposable
{
    private const string Codex = OutsideAsks.Codex, Gemini = OutsideAsks.Gemini;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hbchat-outside-" + Guid.NewGuid().ToString("N"));
    private readonly RoomStore _store;
    private readonly ChatOptions _options;
    private readonly List<RoomHub> _hubs = [];
    private RoomHub _hub;

    public OutsideAskTests()
    {
        foreach (var d in new[] { "ws", "data", "projects", "home", "codex/sessions" }) Directory.CreateDirectory(Path.Combine(_dir, d));
        _options = new ChatOptions
        {
            DataDir = Path.Combine(_dir, "data"),
            ClaudeProjectsDir = Path.Combine(_dir, "projects"),
            CodexHome = Path.Combine(_dir, "codex"),
            AgyRelayDir = Path.Combine(_dir, "relay"),
            AgyPath = Environment.ProcessPath, // 있는 파일이면 됨 — 판은 아래가, 실행은 가짜 agy가
            Workspaces = new(StringComparer.OrdinalIgnoreCase) { ["ws"] = Path.Combine(_dir, "ws"), ["off"] = Path.Combine(_dir, "ws") },
        };
        File.WriteAllText(Path.Combine(_options.DataFolder, "agy.json"), JsonSerializer.Serialize(new AgyRelay.State
        {
            Enabled = true, TelemetryOffAt = DateTimeOffset.Now, VerifiedVersion = "1.6.4", VerifiedScheme = AgyRelay.Scheme, VerifiedExe = Environment.ProcessPath,
        }, JsonSerializerOptions.Web));
        new OutsideAskSettings(() => _options.DataFolder, _options.WorkspacePath).Save(["ws"]);
        _store = new RoomStore(Path.Combine(_options.DataFolder, "rooms.json"));
        _hub = NewHub();
    }

    public void Dispose()
    {
        foreach (var hub in _hubs) hub.Dispose();
        ChatApp.DeleteFolder(_dir);
    }

    /// <summary>앱 하나 — 다시 부르면 앱을 다시 켠 것과 같다.</summary>
    private RoomHub NewHub()
    {
        var hub = new RoomHub(_store, new ChatTranscripts(() => _options.ClaudeProjectsDir!), Options.Create(_options))
        {
            Log = new ApprovalLog(() => _options.DataFolder),
            CodexAppServerFactory = (args, cwd, env) =>
            {
                var server = new FakeAppServer(args, env) { OnTurn = s => _codex(s) };
                _prepare?.Invoke(server);
                _servers.Add(server);
                _cwds.Add(cwd);
                return server;
            },
            Agy = new AgyRelay(() => _options, () => Path.Combine(_dir, "agy-settings.json"), _ => Task.FromResult<string?>("1.6.4"), () => Path.Combine(_dir, "home"), () => [],
                runAgy: (_, _, _) => Task.FromResult(new AgyProcessResult(0, "gemini-4-neon-high\tGemini 4 Neon (High)\ngemini-4-neon-orchestrator\tOrchestrator\nclaude-x\tClaude X\n", "")),
                streamAgy: async (call, input, onLine, _, ct) =>
                {
                    lock (_calls) _calls.Add((call, input));
                    await _gemini(onLine, ct);
                    return new AgyProcessResult(0, "", "");
                }),
        };
        _hubs.Add(hub);
        return hub;
    }

    // ---- 가짜 Codex · agy ----

    private readonly List<FakeAppServer> _servers = [];
    private readonly ConcurrentBag<string> _cwds = [];
    private Action<FakeAppServer>? _prepare;
    private readonly List<(AgyCall Call, string Input)> _calls = [];

    private Func<FakeAppServer, Task> _codex = async s =>
    {
        await SayAsync(s, "m1", "코덱스 ");
        await SayAsync(s, "m1", "답");
        await s.AgentMessageAsync("m1", "코덱스 답");
        await s.CompleteTurnAsync();
    };

    private Func<Action<string>, CancellationToken, Task> _gemini = (line, _) =>
    {
        line("""{"event":"init","conversation_id":"c-1"}""");
        line(Delta("제미나이 답", 1));
        line("""{"event":"result","result":{"status":"SUCCESS","response":"제미나이 답"}}""");
        return Task.CompletedTask;
    };

    private static Task SayAsync(FakeAppServer s, string item, string text) => s.NotifyAsync("item/agentMessage/delta", new JsonObject { ["itemId"] = item, ["delta"] = text });
    private static Task ItemAsync(FakeAppServer s, string type) => s.NotifyAsync("item/started", new JsonObject { ["item"] = new JsonObject { ["type"] = type, ["id"] = "i" } });
    private static string Delta(string text, int step) => new JsonObject
    {
        ["event"] = "step_update",
        ["step_update"] = new JsonObject { ["step_type"] = "agent_response", ["step_index"] = step, ["text_delta"] = text },
    }.ToJsonString();

    /// <summary>글 조금 뒤에 멈출 때까지 있는 답.</summary>
    private void Hang()
    {
        _codex = s => SayAsync(s, "m1", "쓰다 만 답");
        _gemini = async (line, ct) =>
        {
            line("""{"event":"init","conversation_id":"c-1"}""");
            line(Delta("쓰다 만 답", 1));
            await Task.Delay(Timeout.Infinite, ct);
        };
    }

    // ---- 도우미 ----

    private Room NewRoom(string workspace = "ws") => _store.Create(workspace, PermissionLevel.Command, "opus", null);

    private string? Ask(Room room, string question = "왜?", IReadOnlyList<OutsideQuote>? quotes = null, bool codex = true, bool gemini = true, bool fresh = false) =>
        _hub.AskOutside(room.Id, question, quotes ?? [], codex ? "" : null, null, gemini ? "gemini-4-neon-high" : null, fresh);

    private OutsideAskJson Last(Room room) => _hub.OutsideAsks.All(room.Id)[^1];
    private OutsideAnswerJson Answer(Room room, string ai) => Last(room).Answers.Single(a => a.Ai == ai);

    private static async Task UntilAsync(Func<bool> met, string what)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!met())
        {
            Assert.True(DateTime.UtcNow < until, "기다리다 끝남: " + what);
            await Task.Delay(20);
        }
    }

    private Task DoneAsync(Room room) => UntilAsync(() => Last(room).Answers.All(a => a.State != "busy"), "답 끝");

    private async Task<IReadOnlyList<OutsideAnswerJson>> AskAsync(Room room, string question = "왜?", bool codex = true, bool gemini = true, bool fresh = false)
    {
        Assert.Null(Ask(room, question, codex: codex, gemini: gemini, fresh: fresh));
        await DoneAsync(room);
        return Last(room).Answers;
    }

    private static JsonObject Params(FakeAppServer server, string method) => (JsonObject)server.Requests(method).Single()["params"]!;

    // ---- 시험 ----

    [Fact]
    public async Task Ask_SendsOnlyPickedTextAndQuestion_BothAnswer()
    {
        var room = NewRoom();
        var ch = _hub.Subscribe(room.Id);
        Assert.Null(Ask(room, "  이게 왜 성립해?  ", [new("지휘자", "14:02", "$x_1 * x_2$")]));
        await DoneAsync(room);

        var ask = Last(room);
        Assert.Equal("이게 왜 성립해?", ask.Question);
        Assert.Contains("x_1 * x_2", ask.Quotes.Single().Html);
        Assert.Equal([("codex", "done", "코덱스 답", "th-new"), ("gemini", "done", "제미나이 답", "c-1")], ask.Answers.Select(a => (a.Ai, a.State, a.Text, a.Thread)));
        Assert.All(ask.Answers, a => Assert.NotNull(a.Html));

        const string sent = "<옮겨 온 글 1>\n$x_1 * x_2$\n</옮겨 온 글 1>\n\n이게 왜 성립해?";
        var server = _servers.Single();
        Assert.Equal(sent, (string?)Params(server, "turn/start")["input"]![0]!["text"]);
        var guide = OutsideAsks.Guide(DateOnly.FromDateTime(ask.At.LocalDateTime));
        Assert.Contains($"이 대화를 시작한 날은 {ask.At.LocalDateTime:yyyy-MM-dd}", guide);
        Assert.Equal(guide, (string?)Params(server, "thread/start")["developerInstructions"]);
        Assert.Equal(guide + "\n" + sent, (string?)JsonNode.Parse(_calls.Single().Input)!["message"]!["content"]);

        // 흘러온 글이 화면에도 차례로 갔고, 방은 도는 방이 아니다
        var said = "";
        while (ch.Reader.TryRead(out var ev)) if (ev is { Kind: "outside-ask-delta", OutsideAi: Codex }) said += ev.Text;
        Assert.Equal("코덱스 답", said);
        Assert.False(_hub.IsBusy(room.Id));
    }

    [Fact]
    public async Task Ask_TurnsOffEveryToolThatTouchesFiles()
    {
        await AskAsync(NewRoom());
        var server = _servers.Single();
        var off = server.Args.Zip(server.Args.Skip(1)).Where(p => p.First == "--disable").Select(p => p.Second).ToHashSet();
        Assert.Superset(new HashSet<string> { "shell_tool", "unified_exec", "view_image", "image_generation", "multi_agent", "memories" }, off);
        // 고른 글 말고 이 PC의 것(지시 파일 · 스킬 목록 · 폴더 경로)도 붙이지 않는다
        foreach (var o in new[] { "project_doc_max_bytes=0", "skills.include_instructions=false", "include_environment_context=false" })
            Assert.Contains(("-c", o), server.Args.Zip(server.Args.Skip(1)));
        var thread = Params(server, "thread/start");
        Assert.Equal(("never", "read-only"), ((string?)thread["approvalPolicy"], (string?)thread["sandbox"]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_cwds.Single()));

        var (call, _) = _calls.Single();
        var settings = call.Arguments[call.Arguments.ToList().IndexOf("--settings") + 1];
        Assert.Contains("--sandbox", call.Arguments);
        var permissions = JsonNode.Parse(File.ReadAllText(settings))!["permissions"]!;
        Assert.Empty(permissions["allow"]?.AsArray() ?? []);
        var deny = permissions["deny"]!.AsArray().Select(d => (string)d!).ToList();
        foreach (var folder in new[] { _options.DataFolder, Path.Combine(_dir, "relay", "current"), Path.Combine(_dir, "relay", "run_mode") })
            foreach (var kind in new[] { "read_file", "write_file" })
                Assert.Contains(deny, d => d.StartsWith(kind + "(", StringComparison.Ordinal) && AgyCheck.Covers(d[(kind.Length + 1)..^1], AgyCheck.RulePath(folder)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(call.WorkingDirectory));
    }

    [Fact]
    public async Task NextAsk_ContinuesEachConversation_FreshStartsOver()
    {
        var room = NewRoom();
        await AskAsync(room);
        Assert.Equal([Codex, Gemini], _hub.OutsideAsks.Going(room.Id));

        await AskAsync(room, "그럼 이건?");
        Assert.Equal("th-new", (string?)Params(_servers[1], "thread/resume")["threadId"]);
        Assert.Equal("그럼 이건?", (string?)Params(_servers[1], "turn/start")["input"]![0]!["text"]);
        Assert.Contains("c-1", _calls[1].Call.Arguments);
        Assert.DoesNotContain("너는", _calls[1].Input);

        await AskAsync(room, "처음부터", fresh: true);
        Assert.Empty(_servers[2].Requests("thread/resume"));
        Assert.DoesNotContain("--conversation", _calls[2].Call.Arguments);

        // 다른 방의 대화는 잇지 않는다
        await AskAsync(NewRoom());
        Assert.Empty(_servers[3].Requests("thread/resume"));
    }

    [Fact]
    public async Task Stop_EndsOnlyThatAnswer_AgainAsksTheSame()
    {
        Hang();
        var room = NewRoom();
        Assert.Null(Ask(room, "멈출 물음"));
        await UntilAsync(() => Last(room).Answers.All(a => a.Text.Length > 0), "두 답이 쓰기 시작함");
        Assert.Contains("아직 답하는 중", Ask(room, gemini: false));

        _hub.OutsideAsks.Stop(room.Id, Last(room).Id, Codex);
        await UntilAsync(() => Answer(room, Codex).State == "stopped", "멈춤");
        Assert.Equal("쓰다 만 답", Answer(room, Codex).Text);
        Assert.Equal("busy", Answer(room, Gemini).State);

        _codex = async s => { await s.AgentMessageAsync("m2", "다시 쓴 답"); await s.CompleteTurnAsync(); };
        Assert.Null(_hub.AskOutsideAgain(room.Id, Last(room).Id, Codex));
        await UntilAsync(() => Answer(room, Codex).State == "done", "다시 물은 답");
        Assert.Equal("다시 쓴 답", Answer(room, Codex).Text);
        Assert.Equal("멈출 물음", (string?)Params(_servers[1], "turn/start")["input"]![0]!["text"]);
        Assert.Equal("이미 답했어요.", _hub.AskOutsideAgain(room.Id, Last(room).Id, Codex));
    }

    [Fact]
    public async Task Failures_SayWhy_AndKeepTheOtherAnswer()
    {
        var room = NewRoom();
        _codex = s => s.CompleteTurnAsync("failed", error: "한도를 다 썼어요");
        _gemini = (line, _) =>
        {
            line("""{"event":"init","conversation_id":"c-1"}""");
            line("""{"event":"result","result":{"status":"SUCCESS","response":"","denied_actions":[{"action":"command","display_name":"Bash"}]}}""");
            return Task.CompletedTask;
        };
        var answers = await AskAsync(room);
        Assert.All(answers, a => Assert.Equal("failed", a.State));
        Assert.Contains("한도를 다 썼어요", answers[0].Note);
        Assert.Contains("Bash", answers[1].Note);

        // 없는 모델이면 agy는 event 없이 한 줄만 준다
        _gemini = (line, _) => { line("""{"conversation_id":"","status":"ERROR","response":"","error":"unknown model"}"""); return Task.CompletedTask; };
        Assert.Contains("unknown model", (await AskAsync(room, codex: false)).Single().Note);
        // 끝 줄 없이 죽었다
        _gemini = (_, _) => Task.CompletedTask;
        Assert.Contains("마치기 전에", (await AskAsync(room, codex: false)).Single().Note);
        // 답한 글이 없다
        _codex = s => s.CompleteTurnAsync();
        Assert.Contains("비어", (await AskAsync(room, gemini: false)).Single().Note);
    }

    [Theory]
    [InlineData("commandExecution")]
    [InlineData("imageView")]
    [InlineData("새로 생긴 도구")]
    public async Task Codex_ReachingForATool_IsStopped(string item)
    {
        _codex = s => ItemAsync(s, item);
        var answer = (await AskAsync(NewRoom(), gemini: false)).Single();
        Assert.Equal("failed", answer.State);
        Assert.Contains(item, answer.Note);
        Assert.True(_servers.Single().Killed || _servers.Single().InputClosed);
    }

    [Fact]
    public async Task Codex_SearchingAndThinking_ShowsAndKeepsOnlyTheAnswer()
    {
        var gate = new TaskCompletionSource();
        _codex = async s =>
        {
            await s.AgentMessageAsync("m0", "먼저 찾아볼게요", "commentary");
            await ItemAsync(s, "reasoning");
            await ItemAsync(s, "webSearch");
            await gate.Task;
            await s.AgentMessageAsync("m1", "첫째");
            await s.AgentMessageAsync("m2", "둘째");
            await s.CompleteTurnAsync();
        };
        var room = NewRoom();
        Assert.Null(Ask(room, gemini: false));
        await UntilAsync(() => Answer(room, Codex).Doing == OutsideAsks.Searching, "찾는 중 표시");
        gate.SetResult();
        await DoneAsync(room);
        Assert.Equal("첫째\n\n둘째", Answer(room, Codex).Text);
    }

    [Fact]
    public async Task Answer_OverTheLimit_Ends()
    {
        Hang();
        _hub.OutsideAsks.AnswerLimit = TimeSpan.FromSeconds(1);
        var answers = await AskAsync(NewRoom());
        Assert.All(answers, a => Assert.Equal(("failed", "쓰다 만 답"), (a.State, a.Text)));
        Assert.All(answers, a => Assert.Contains("넘어", a.Note));
    }

    [Fact]
    public async Task AppRestart_KeepsAnswers_MarksUnfinishedAsCut()
    {
        var room = NewRoom();
        await AskAsync(room, "끝난 물음");
        Hang();
        Assert.Null(Ask(room, "끊길 물음"));
        await UntilAsync(() => Last(room).Answers.All(a => a.Text.Length > 0), "쓰기 시작함");
        _hub.Dispose();

        _hub = NewHub();
        var asks = _hub.OutsideAsks.All(room.Id);
        Assert.Equal(["끝난 물음", "끊길 물음"], asks.Select(a => a.Question));
        Assert.Equal(["코덱스 답", "제미나이 답"], asks[0].Answers.Select(a => a.Text));
        Assert.All(asks[1].Answers, a => Assert.Equal(("cut", "쓰다 만 답"), (a.State, a.Text)));
        Assert.Null(_hub.AskOutsideAgain(room.Id, asks[1].Id, Gemini));
        Assert.Contains("c-1", _calls[^1].Call.Arguments);
    }

    /// <summary>앱이 저장할 틈 없이 죽었어도 쓰던 답은 끊긴 것으로 보인다.</summary>
    [Fact]
    public async Task AppKilled_UnfinishedAnswerIsCut()
    {
        Hang();
        var room = NewRoom();
        Assert.Null(Ask(room, codex: false));
        await UntilAsync(() => Answer(room, Gemini).Text.Length > 0, "쓰기 시작함");
        _hub = NewHub();
        Assert.Equal("cut", Answer(room, Gemini).State);
    }

    [Fact]
    public void Refuses_WhatCannotBeAsked()
    {
        Hang();
        var room = NewRoom();
        Assert.Contains("켜지 않았어요", Ask(NewRoom("off")));
        Assert.Contains("없는 방", _hub.AskOutside("없는방", "q", [], "", null, null, false));
        Assert.Contains("적어", Ask(room, "  "));
        Assert.Contains("고르세요", Ask(room, codex: false, gemini: false));
        Assert.Contains("5개까지", Ask(room, quotes: [.. Enumerable.Repeat(new OutsideQuote("나", "", "글"), 6)]));
        Assert.Contains("너무 길어요", Ask(room, new string('가', OutsideAsks.MaxChars + 1)));
        Assert.Contains("목록에 없어요", _hub.AskOutside(room.Id, "q", [], "no-such-model", null, null, false));
        Assert.Contains("쓸 수 없어요", _hub.AskOutside(room.Id, "q", [], null, null, "claude-opus", false));
        Assert.Contains("쓸 수 없어요", _hub.AskOutside(room.Id, "q", [], null, null, "gemini-4 --yolo", false));
        _store.Update(room.Id, r => r with { DeletedAt = DateTimeOffset.Now });
        Assert.Contains("휴지통", Ask(room));
        Assert.Empty(_servers);
        Assert.Empty(_calls);
        Assert.Empty(_hub.OutsideAsks.All(room.Id));

        // 옮긴 글만 있어도 묻는다. 앱 전체에서 넷까지
        Assert.Null(Ask(NewRoom(), "", [new("나", "", "글")]));
        Assert.Null(Ask(NewRoom()));
        Assert.Contains("4개까지", Ask(NewRoom(), gemini: false));
    }

    [Fact]
    public void AgyNotReady_BlocksOnlyGemini()
    {
        File.Delete(Path.Combine(_options.DataFolder, "agy.json"));
        Assert.Contains("꺼져", _hub.WhyNoOutsideGemini());
        Assert.Contains("꺼져", Ask(NewRoom()));
        Assert.Null(Ask(NewRoom(), gemini: false));
    }

    [Fact]
    public async Task WhileAnswering_CliUpdateWaits()
    {
        Hang();
        var room = NewRoom();
        Assert.Null(Ask(room, gemini: false));
        Assert.Null(_hub.TryHoldStarts(out var active));
        Assert.Equal(1, active);
        _hub.OutsideAsks.StopAll(room.Id);
        await DoneAsync(room);
        using var held = _hub.TryHoldStarts(out _);
        Assert.NotNull(held);
        Assert.Equal(RoomHub.StartsHeldError, Ask(room));
    }

    [Fact]
    public async Task ForgetRoom_StopsAnswers_AndNothingComesBack()
    {
        Hang();
        var room = NewRoom();
        Assert.Null(Ask(room));
        await UntilAsync(() => Last(room).Answers.All(a => a.Thread is not null), "쓰기 시작함");
        var file = Path.Combine(_options.DataFolder, OutsideAsks.Folder, room.Id + ".json");
        Assert.True(File.Exists(file));
        _hub.OutsideAsks.Forget(room.Id);
        RoomFiles.Delete(_options.DataFolder, room);
        await UntilAsync(() => _servers.Single().InputClosed, "Codex 끝남");
        await Task.Delay(200);
        Assert.False(File.Exists(file));
        Assert.Equal(0, _hub.OutsideAsks.Answering);
    }

    [Fact]
    public async Task LostConversation_SaysSo_NextAskStartsOver()
    {
        var room = NewRoom();
        await AskAsync(room, gemini: false);
        _prepare = s => s.Errors["thread/resume"] = "no rollout found";
        var lost = (await AskAsync(room, gemini: false)).Single();
        Assert.Contains("찾지 못했어요", lost.Note);
        Assert.Null(lost.Thread);
        Assert.Null(_hub.AskOutsideAgain(room.Id, Last(room).Id, Codex));
        await DoneAsync(room);
        Assert.Equal("done", Answer(room, Codex).State);

        // 기록이 남아 있으면 다른 오류다 — 대화를 잊지 않는다
        File.WriteAllText(Path.Combine(_dir, "codex", "sessions", "rollout-2026-th-new.jsonl"), "");
        Assert.Equal("th-new", (await AskAsync(room, gemini: false)).Single().Thread);
    }

    [Fact]
    public void BrokenFile_IsSetAside_AndAskingWorks()
    {
        var room = NewRoom();
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_options.DataFolder, OutsideAsks.Folder)).FullName, room.Id + ".json");
        File.WriteAllText(file, "{깨짐");
        Assert.Empty(_hub.OutsideAsks.All(room.Id));
        Assert.Equal("{깨짐", File.ReadAllText(file + ".broken"));
        Assert.Null(Ask(room));
    }

    [Fact]
    public async Task GeminiModels_LeaveOutOrchestratorAndOthers()
    {
        var (models, error) = await _hub.Agy!.AskModelsAsync(default);
        Assert.Null(error);
        Assert.Equal([new GeminiModel("gemini-4-neon-high", "Gemini 4 Neon (High)")], models);
        await AskAsync(NewRoom(), codex: false);
        Assert.Equal("Gemini 4 Neon (High)", _hub.OutsideAsks.All(_store.All()[^1].Id).Single().Answers.Single().ModelName);
    }
}
