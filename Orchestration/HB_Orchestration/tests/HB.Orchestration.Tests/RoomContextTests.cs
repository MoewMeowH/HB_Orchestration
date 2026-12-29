using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HB.Orchestration.Dashboard;
using HB.Orchestration.Dashboard.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HB.Orchestration.Tests;

/// <summary>활성 방 컨텍스트 구성: 세션 기록 → 갈래 · 항목, 압축 뒤만 · 늘어난 만큼만 읽기, 방 고르기. 자료는 모두 꾸며 낸 것이다.</summary>
public sealed class RoomContextTests : IDisposable
{
    private const string Sid = "11111111-2222-3333-4444-555555555555";
    private const string RoomId = "aaaaaaaaaaaa";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _dir = Directory.CreateTempSubdirectory("hb-ctx-").FullName;
    private string Log => Path.Combine(_dir, "projects", "p", Sid + ".jsonl");

    public RoomContextTests() => Directory.CreateDirectory(Path.GetDirectoryName(Log)!);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ── 기록 줄 ─────────────────────────────────────────────────────────────

    private static string Line(object o) => JsonSerializer.Serialize(o, Json) + "\n";

    private static string User(object content, bool side = false, string? uuid = null, bool summary = false) =>
        Line(new { type = "user", uuid = uuid ?? Guid.NewGuid().ToString(), isSidechain = side, isCompactSummary = summary, cwd = @"C:\w", message = new { role = "user", content } });

    private static string Answer(string id, long input, params object[] content) => Line(new
    {
        type = "assistant", uuid = Guid.NewGuid().ToString(), isSidechain = false, cwd = @"C:\w",
        message = new { id, model = "claude-test", content, usage = new { input_tokens = 0, cache_read_input_tokens = input, cache_creation_input_tokens = 0 } },
    });

    private static object Say(string text) => new { type = "text", text };
    private static object Call(string id, string name, object input) => new { type = "tool_use", id, name, input };
    private static object Result(string id, string content) => new { type = "tool_result", tool_use_id = id, content };

    private static string Attach(string type, string rendered, object? extra = null) =>
        Line(new { type = "attachment", uuid = Guid.NewGuid().ToString(), cwd = @"C:\w", attachment = extra ?? new { type }, rendered = new[] { new { content = rendered } } });

    private static string Shape(string system, params string[] tools) => Line(new
    {
        type = "api-request-shape",
        shape = new { system = new[] { new { type = "text", text = system } }, tools = tools.Select(t => new { name = t, description = new string('d', 1000), input_schema = new { type = "object" } }) },
    });

    private static string Compact(params string[] kept) => Line(new
    {
        type = "system", subtype = "compact_boundary", isSidechain = false, uuid = Guid.NewGuid().ToString(),
        compactMetadata = new { preservedSegment = kept.Length == 0 ? null : new { headUuid = kept[0] }, preservedMessages = new { allUuids = kept } },
    });

    private void Write(params string[] lines) => File.WriteAllText(Log, string.Concat(lines));
    private void Append(string text) => File.AppendAllText(Log, text);
    private ContextUsage Read() => new ContextReader(Log).Read()!;

    private static string[] Names(ContextUsage u, ContextKind kind) => [.. u.Groups.Where(g => g.Kind == kind).SelectMany(g => g.Items).Select(i => i.Name)];

    // ── 갈래 · 이름 ─────────────────────────────────────────────────────────

    [Fact]
    public void Lines_go_to_their_groups_with_readable_names()
    {
        Write(
            Shape("sys", "Read", "mcp__docs__find", "mcp__idle__x"),
            Attach("instructions", "x", new { type = "instructions", files = new[] { new { path = @"C:\w\CLAUDE.md", type = "Project", content = new string('a', 400) } } }),
            Attach("skill_listing", "skills"),
            User("hello"),
            Answer("m1", 100, Say("ok"),
                Call("t1", "Read", new { file_path = @"C:\w\src\A.cs" }), Call("t2", "Bash", new { command = "FOO=1 git log --all", description = "" }),
                Call("t3", "Agent", new { description = "review it" }), Call("t4", "mcp__hb__run_mode", new { mode = "design_main" }), Call("t5", "mcp__docs__find", new { q = 1 })),
            User(new[] { Result("t1", "code"), Result("t2", "log"), Result("t3", "report"), Result("t4", "answer"), Result("t5", "found") }),
            User("<task-notification>done</task-notification>"),
            Answer("m2", 1_000_000, Say("bye")));
        var u = Read();

        Assert.True(u.Measured);
        Assert.Equal(1_000_000, u.Total);
        Assert.Equal(["지침 CLAUDE.md"], Names(u, ContextKind.Mine));
        Assert.Contains("내장 도구 정의", Names(u, ContextKind.System));
        Assert.Contains("스킬 목록", Names(u, ContextKind.System)); // 이름이 따로 적히지 않아 가를 수 없는 기록
        Assert.Equal(["docs 도구 정의", "idle 도구 정의"], Names(u, ContextKind.Mcp).Order());
        Assert.Equal(["src/A.cs"], Names(u, ContextKind.Files));
        Assert.Equal(["docs · find", "실행: git"], Names(u, ContextKind.Tools).Order(StringComparer.Ordinal));
        Assert.Equal(["백그라운드 알림", "서브에이전트: review it", "외부 에이전트: design_main"], Names(u, ContextKind.Agents).Order(StringComparer.Ordinal));
        Assert.Equal(["Claude 답", "사용자 글"], Names(u, ContextKind.Chat).Order(StringComparer.Ordinal));
        Assert.Equal(["idle"], u.UnusedServers);
        Assert.All(u.Groups.SelectMany(g => g.Items), i => Assert.Equal(1, i.Count)); // 부른 글과 결과는 한 번이다
    }

    [Fact]
    public void What_came_with_Claude_Code_and_what_I_added_are_apart()
    {
        // 내 것: 내 폴더의 스킬 · 작업 폴더 위의 명령 · 플러그인. 기본: 파일이 없는 것 · 계정에서 따라온 것
        var work = Directory.CreateDirectory(Path.Combine(_dir, "repo", "sub")).FullName;
        Directory.CreateDirectory(Path.Combine(_dir, "skills", "own"));
        File.WriteAllText(Path.Combine(_dir, "skills", "own", "SKILL.md"), "");
        Directory.CreateDirectory(Path.Combine(_dir, "repo", ".claude", "commands"));
        File.WriteAllText(Path.Combine(_dir, "repo", ".claude", "commands", "team.md"), "");
        string Listing(object attachment, string rendered) => Line(new { type = "attachment", uuid = Guid.NewGuid().ToString(), cwd = work, attachment, rendered = new[] { new { content = rendered } } });

        Write(
            Shape("base prompt\n\n이 대화는 HB_Chat 채팅 앱의 방이다. 방 규칙"),
            Listing(new { type = "skill_listing", names = new[] { "own", "team", "plug:using-plug", "bundled", "anthropic-skills:pdf" } },
                "Skills:\n\n- own: a\n- team: b\n- plug:using-plug: c\n- bundled: d\nmore about bundled\n- not a name: x\n- anthropic-skills:pdf: e"),
            Listing(new { type = "agent_listing_delta", addedTypes = new[] { "Explore", "my-reviewer" }, builtInTypes = new[] { "Explore" } },
                "Agents:\n- Explore: a\n- my-reviewer: b"),
            Attach("hook_additional_context", "hook"), Attach("account_memory_recall", "notes"), Attach("environment", "windows"),
            User("hi"), Answer("m1", 1_000_000, Say("x")));
        var u = Read();
        (string, int)[] Items(ContextKind kind) => [.. u.Groups.Single(g => g.Kind == kind).Items.Where(i => i.Name != ContextLedger.Unexplained).Select(i => (i.Name, i.Count)).OrderBy(i => i.Name, StringComparer.Ordinal)];

        Assert.Equal([("HB_Chat 방 안내", 1), ("기억 목록", 1), ("내 서브에이전트 목록", 1), ("내 스킬 목록", 3), ("훅이 넣은 글", 1)], Items(ContextKind.Mine));
        Assert.Equal([("기본 서브에이전트 목록", 1), ("기본 스킬 목록", 2), ("시스템 프롬프트", 1), ("환경 · 상태 안내", 1)], Items(ContextKind.System));
        long Of(ContextKind kind, string name) => u.Groups.Single(g => g.Kind == kind).Items.Single(i => i.Name == name).Tokens;
        Assert.Equal((long)Math.Round(ContextTokens.Of("- own: a\n- team: b\n- plug:using-plug: c\n")), Of(ContextKind.Mine, "내 스킬 목록"));
        Assert.Equal((long)Math.Round(ContextTokens.Of("Skills:\n\n- bundled: d\nmore about bundled\n- not a name: x\n- anthropic-skills:pdf: e")), Of(ContextKind.System, "기본 스킬 목록"));
    }

    [Fact]
    public void A_list_with_only_my_agents_is_mine()
    {
        // 방 도중에 내 서브에이전트만 더한 기록 — 기본 쪽에는 머리글만 있고 개수를 더하지 않는다
        string Agents(string[] added, string[] builtIn, string rendered) => Attach("agent_listing_delta", rendered, new { type = "agent_listing_delta", addedTypes = added, builtInTypes = builtIn });
        Write(Agents(["Explore", "Plan"], ["Explore", "Plan"], "Agents:\n- Explore: a\n- Plan: b"), Agents(["my-reviewer"], [], "Agents:\n- my-reviewer: c"), User("hi"), Answer("m1", 1_000_000, Say("x")));
        var u = Read();

        Assert.Equal(1, u.Groups.Single(g => g.Kind == ContextKind.Mine).Items.Single(i => i.Name == "내 서브에이전트 목록").Count);
        Assert.Equal(2, u.Groups.Single(g => g.Kind == ContextKind.System).Items.Single(i => i.Name == "기본 서브에이전트 목록").Count);
    }

    [Fact]
    public void The_body_of_a_skill_goes_to_whoever_brought_it()
    {
        static object Skill(string path, string name, string content) => new { name, path, content };
        string Invoked(string rendered, params object[] skills) => Attach("invoked_skills", rendered, new { type = "invoked_skills", skills });
        (long, int)? Body(ContextUsage u, ContextKind kind) => u.Groups.SingleOrDefault(g => g.Kind == kind)?.Items.SingleOrDefault(i => i.Name == "부른 스킬 본문") is { } i ? (i.Tokens, i.Count) : null;
        static long Of(string text) => (long)Math.Round(ContextTokens.Of(text));
        string basic = new('b', 1000), synced = new('s', 2000), mine = new('m', 3000), plugin = new('p', 4000);

        Write(Invoked("head" + basic + synced + mine + plugin, Skill("bundled:claude-api", "claude-api", basic), Skill("x", "anthropic-skills:pdf", synced),
            Skill("projectSettings:team", "team", mine), Skill("plugin:unity:using-unity", "unity:using-unity", plugin)), User("hi"), Answer("m1", 1_000_000, Say("x")));
        var both = Read();
        Assert.Equal((Of(basic + synced), 2), Body(both, ContextKind.System));
        Assert.Equal((Of("head" + mine + plugin), 2), Body(both, ContextKind.Mine));

        Write(Invoked("head" + basic, Skill("bundled:claude-api", "claude-api", basic)), User("hi"), Answer("m1", 1_000_000, Say("x")));
        var only = Read(); // 머리글이 내 쪽에 남지 않는다
        Assert.Equal((Of("head" + basic), 1), Body(only, ContextKind.System));
        Assert.Null(Body(only, ContextKind.Mine));
    }

    [Fact]
    public void A_tool_definition_written_twice_counts_once()
    {
        var loaded = Line(new { type = "attachment", uuid = "d", attachment = new { type = "deferred_tools_record", entries = new[] { "mcp__docs__find", "mcp__docs__open" }.Select(n => new { name = n, description = "d", input_schema = new { } }) } });
        Write(Shape("s", "mcp__docs__find"), loaded, loaded, User("hi"), Answer("m1", 100_000, Say("x")));
        var item = Assert.Single(Read().Groups.Single(g => g.Kind == ContextKind.Mcp).Items);
        Assert.Equal(("docs 도구 정의", 2), (item.Name, item.Count)); // find · open 하나씩
    }

    [Fact]
    public void Items_add_up_to_the_measured_total()
    {
        Write(User(new string('a', 100_000)), Answer("m1", 1000, Say("x")));
        var small = Read(); // 어림이 더 크다 → 줄인다
        Assert.Equal(1000, small.Groups.Sum(g => g.Tokens));
        Assert.DoesNotContain(ContextLedger.Unexplained, Names(small, ContextKind.System));

        Write(User("hi"), Answer("m1", 50_000, Say("x")));
        var large = Read(); // 어림이 더 작다 → 차이를 나머지로 보인다
        Assert.InRange(large.Groups.Sum(g => g.Tokens), 49_998, 50_002);
        Assert.Contains(ContextLedger.Unexplained, Names(large, ContextKind.System));
    }

    [Fact]
    public void What_came_after_the_last_measured_request_waits_for_the_next_one()
    {
        Write(User("hi"), Answer("m1", 500, Call("t1", "Read", new { file_path = "a.txt" })), User(new[] { Result("t1", "text") }));
        Assert.Empty(Names(Read(), ContextKind.Files));

        // 한 답이 여러 줄로 남아도 (같은 id) 그 답의 내용은 다음 요청부터 들어간다
        Append(Answer("m2", 900, Say("a")) + Answer("m2", 900, Call("t2", "Read", new { file_path = "b.txt" })));
        Assert.Equal(["a.txt"], Names(Read(), ContextKind.Files));
    }

    [Fact]
    public void Side_chains_synthetic_answers_and_broken_lines_are_left_out()
    {
        Write(
            User("hi"), Answer("m1", 700, Say("x")), User("side", side: true), "{\"type\":\"user\", broken\n", "\n", "[1]\n",
            Line(new { type = "assistant", message = new { id = "s", model = "<synthetic>", content = new[] { Say("limit") }, usage = new { input_tokens = 0 } } }),
            // 글자 가운데서 잘린 이모지
            "{\"type\":\"user\",\"uuid\":\"u\",\"message\":{\"content\":\"cut \\ud83d\"}}\n",
            Answer("m2", 800, Say("y")));
        var u = Read();

        Assert.Equal(800, u.Total);
        Assert.Equal(2, u.Groups.Single(g => g.Kind == ContextKind.Chat).Items.Single(i => i.Name == "사용자 글").Count);
    }

    [Theory]
    [InlineData("curl with token=abcd1234efgh", "abcd1234efgh")]
    [InlineData("login password: hunter2", "hunter2")]
    [InlineData("send sk-proj-A1b2C3d4E5f6G7h8I9j0K1l2M3n4", "A1b2C3d4E5f6G7h8")]
    [InlineData("use Bearer abc123def", "abc123def")]
    [InlineData("curl with Authorization: Bearer abc123def", "abc123def")]
    [InlineData("set password=\"my pass1\" now", "pass1")]
    [InlineData("password is hunter2", "hunter2")]
    public void Secrets_in_a_description_are_hidden(string description, string secret)
    {
        Write(User("hi"), Answer("m1", 100, Call("t1", "Bash", new { command = "x", description })), Answer("m2", 9000, Say("y")));
        var name = Assert.Single(Names(Read(), ContextKind.Tools));
        Assert.DoesNotContain(secret, name);
    }

    [Theory]
    [InlineData("KEY=zzz \"C:/bin/curl.exe\" -H secretvalue", "실행: curl.exe")]
    [InlineData("# note\ncd /c/w && X=1\ngit log | head", "실행: git")]
    [InlineData("git status; TOKEN=abc cat a.cs", "읽기: cat")] // 실제로 읽은 프로그램
    [InlineData("cd /c/w", "실행: 이름 없음")]
    [InlineData("TOKEN=\"abc def\" curl x", "실행: curl")]
    [InlineData("export PW='abc|hunter2'", "실행: 이름 없음")]
    [InlineData("export PW='abc|hunter2' && git log", "실행: git")]
    [InlineData("$env:PW=\"a;b\"; dotnet test", "실행: dotnet")]
    [InlineData("$env:PW= 'hunter2'; dotnet test", "실행: dotnet")] // = 뒤를 띄어 쓴 값
    [InlineData("export PW='abc|hunter2", "실행: 이름 없음")] // 짝이 없는 따옴표
    [InlineData("\"C:/Program Files/x/run.exe\" a", "실행: run.exe")]
    public void A_command_without_a_description_shows_only_the_program(string command, string name)
    {
        Write(User("hi"), Answer("m1", 100, Call("t1", "Bash", new { command })), Answer("m2", 9000, Say("y")));
        Assert.Equal([name], Names(Read(), name.StartsWith("읽기", StringComparison.Ordinal) ? ContextKind.Files : ContextKind.Tools));
    }

    [Theory]
    [InlineData("cat a.cs", "읽기")]
    [InlineData("cd /c/w && sed -n '1,80p' a.cs; echo ---; grep -n x b.cs | head -5", "읽기")] // 읽기와 찾기가 섞이면 읽기
    [InlineData("git log --oneline -3; cat a.cs 2>/dev/null", "읽기")] // 출력이 작은 명령은 섞여도 읽기다
    [InlineData("P=$(ls -d x | head -1); cat $P/a.cs", "읽기")]
    [InlineData("for f in a b; do cat $f.cs; done", "읽기")]
    [InlineData("Get-Content a.cs -TotalCount 5", "읽기")]
    [InlineData("grep -rn \"a > b; rm c\" src 2>&1 | head", "찾기")] // 따옴표 안은 명령이 아니다
    [InlineData("rg -n x \\\n  src", "찾기")]
    [InlineData("ls src", "찾기")]
    [InlineData("git diff", "실행")]
    [InlineData("cat a.cs; dotnet test", "실행")]
    [InlineData("cat > a.py <<'E'\nprint(1)\nE", "실행")]
    [InlineData("sed -b -i 's/a/b/' a.cs", "실행")]
    [InlineData("sed --in-place=.bak 's/a/b/' a.cs", "실행")]
    [InlineData("X=1;cat a.cs --include=y", "읽기")]
    [InlineData("find . -name x -delete", "실행")]
    [InlineData("", "실행")]
    public void Commands_are_split_into_reading_finding_and_running(string command, string sort)
    {
        Write(User("hi"), Answer("m1", 100, Call("t1", "Bash", new { command, description = "do it" })), User(new[] { Result("t1", "out") }), Answer("m2", 9000, Say("y")));
        var u = Read();
        Assert.Equal([$"{sort}: do it"], Names(u, sort == "실행" ? ContextKind.Tools : ContextKind.Files));
        Assert.Empty(Names(u, sort == "실행" ? ContextKind.Files : ContextKind.Tools));
    }

    [Fact]
    public void A_command_too_long_to_check_counts_as_running()
    {
        var command = "cat " + string.Join(' ', Enumerable.Repeat("a.cs", 1000)) + "; dotnet test";
        Write(User("hi"), Answer("m1", 100, Call("t1", "Bash", new { command, description = "do it" })), Answer("m2", 9000, Say("y")));
        Assert.Equal(["실행: do it"], Names(Read(), ContextKind.Tools));
    }

    [Fact]
    public void Reading_a_file_and_editing_it_are_counted_apart()
    {
        Write(User("hi"), Answer("m1", 100, Call("t1", "Read", new { file_path = @"C:\w\a.cs" }), Call("t2", "Edit", new { file_path = @"C:\w\a.cs" }), Call("t3", "Grep", new { pattern = "x" })), Answer("m2", 9000, Say("y")));
        var u = Read();
        Assert.Equal(["a.cs", "파일 찾기"], Names(u, ContextKind.Files).Order(StringComparer.Ordinal));
        Assert.Equal(["a.cs"], Names(u, ContextKind.Tools));
    }

    // ── 압축 · 이어 읽기 ────────────────────────────────────────────────────

    [Fact]
    public void After_a_compact_only_the_kept_lines_and_what_follows_count()
    {
        const string kept = "99999999-0000-0000-0000-000000000001";
        Write(
            Shape("system prompt", "Read"),
            User("old"), Answer("m1", 200_000, Call("t1", "Read", new { file_path = "old.txt" })), User(new[] { Result("t1", "old") }),
            User("<task-notification>kept</task-notification>", uuid: kept),
            User("between"),
            Compact(kept),
            User("summary", summary: true));
        var u = Read();

        Assert.False(u.Measured); // 압축 뒤 첫 답 전 — 어림의 합
        Assert.Empty(Names(u, ContextKind.Files));
        Assert.Equal(["백그라운드 알림"], Names(u, ContextKind.Agents));
        Assert.Equal(["압축 요약"], Names(u, ContextKind.Chat));
        Assert.Contains("시스템 프롬프트", Names(u, ContextKind.System)); // 압축 앞에 한 번만 적힌 것도 계속 실린다

        Append(Answer("m2", 30_000, Say("x")));
        Assert.Equal((30_000, true), (Read().Total, Read().Measured));
    }

    [Fact]
    public void A_compact_mentioned_in_the_talk_is_not_a_compact()
    {
        Write(User("first"), Answer("m1", 100, Say("a")),
            Line(new { type = "user", uuid = "u", note = new { subtype = "compact_boundary" }, message = new { content = "second" } }), Answer("m2", 5000, Say("b")));
        Assert.Equal(2, Read().Groups.Single(g => g.Kind == ContextKind.Chat).Items.Single(i => i.Name == "사용자 글").Count);
    }

    [Fact]
    public void Only_the_part_after_the_last_compact_is_read()
    {
        var old = string.Concat(Enumerable.Range(0, 60).Select(i => User(new string('o', 200_000))));
        Write(Shape("s"), old, Compact(), User("new"), Answer("m1", 100, Say("a")));
        var reader = new ContextReader(Log);
        Assert.Equal(100, reader.Read()!.Total);
        // 거슬러 찾느라 앞쪽을 훑기는 해도, 풀어서 센 것은 뒤쪽뿐이다
        Assert.Equal(1, reader.Read()!.Groups.Single(g => g.Kind == ContextKind.Chat).Items.Single(i => i.Name == "사용자 글").Count);
    }

    [Fact]
    public void Growing_files_are_read_from_where_it_stopped_and_shrunk_ones_from_the_start()
    {
        Write(User(new string('a', 3_000_000)), Answer("m1", 100, Say("a")));
        var reader = new ContextReader(Log);
        Assert.Equal(100, reader.Read()!.Total);

        var before = reader.BytesRead;
        Assert.Same(reader.Read(), reader.Read()); // 그대로면 읽지 않는다
        Assert.Equal(before, reader.BytesRead);

        var next = Answer("m2", 200, Say("가나다"));
        var bytes = Encoding.UTF8.GetBytes(next);
        using (var f = new FileStream(Log, FileMode.Append)) f.Write(bytes, 0, bytes.Length - 5); // 쓰는 중인 줄
        Assert.Equal(100, reader.Read()!.Total);
        using (var f = new FileStream(Log, FileMode.Append)) f.Write(bytes, bytes.Length - 5, 5);
        Assert.Equal(200, reader.Read()!.Total);
        Assert.InRange(reader.BytesRead - before, bytes.Length, 3 * bytes.Length);

        Write(User("x"), Answer("m9", 50, Say("z")));
        Assert.Equal(50, reader.Read()!.Total);
    }

    [Fact]
    public void The_system_prompt_is_found_before_the_compact_even_when_the_last_shape_is_unusable()
    {
        Write(Shape("system prompt", "Read"), Line(new { type = "api-request-shape", isSidechain = true, shape = new { } }), "{\"type\":\"api-request-shape\", broken\n",
            User("old"), Compact(), User("new"));
        Assert.Contains("내장 도구 정의", Names(Read(), ContextKind.System));

        Write(Line(new { type = "attachment", attachment = new { type = "prompt_snapshot", systemPrompt = new[] { "old style prompt" } } }), User("old"), Compact(), User("new"));
        Assert.Contains("시스템 프롬프트", Names(Read(), ContextKind.System));
    }

    [Fact]
    public void An_empty_file_has_nothing_to_show()
    {
        Write("");
        Assert.Null(new ContextReader(Log).Read());
    }

    // ── 방 고르기 ───────────────────────────────────────────────────────────

    private RoomContextService Service(params object[] rooms)
    {
        var path = Path.Combine(_dir, "rooms.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { version = 1, rooms }, Json));
        var options = Options.Create(new DashboardOptions { ChatAppRoomsPath = path, ClaudeProjectsDir = Path.Combine(_dir, "projects") });
        return new RoomContextService(options, new ChatAppRooms(options), new ClaudeSessionsService(options, NullLogger<ClaudeSessionsService>.Instance), NullLogger<RoomContextService>.Instance);
    }

    private static object Room(string id, string session, double hoursAgo, string? engine = null, bool deleted = false, bool running = false) => new
    {
        id, sessionId = session, title = "방 " + id[0], workspace = @"C:\w", engine, contextWindow = 1_000_000,
        lastRunAt = DateTimeOffset.Now.AddHours(-hoursAgo), runStartedAt = running ? DateTimeOffset.Now : (DateTimeOffset?)null, deletedAt = deleted ? DateTimeOffset.Now : (DateTimeOffset?)null,
    };

    [Fact]
    public void Active_rooms_are_running_or_recent_and_fullest_first()
    {
        Write(User("hi"), Answer("m1", 330_300, Say("a")));
        var service = Service(
            Room("bbbbbbbbbbbb", "22222222-2222-3333-4444-555555555555", 1),
            Room("cccccccccccc", "33333333-2222-3333-4444-555555555555", 1, engine: "codex"),
            Room(RoomId, Sid, 2),
            Room("dddddddddddd", "44444444-2222-3333-4444-555555555555", 50),
            Room("eeeeeeeeeeee", "55555555-2222-3333-4444-555555555555", 50, running: true),
            Room("ffffffffffff", "66666666-2222-3333-4444-555555555555", 1, deleted: true));
        var active = service.Active();

        Assert.Equal(RoomId, active[0].Room.RoomId);
        Assert.Equal((367_000, 0.9, true), (active[0].Limit, active[0].Fill, active[0].IsHeavy));
        Assert.Equal(["bbbbbbbbbbbb", "cccccccccccc", "eeeeeeeeeeee"], active.Skip(1).Select(r => r.Room.RoomId).Order());
        Assert.All(active.Skip(1), r => Assert.False(string.IsNullOrEmpty(r.Why)));
        Assert.Contains("Codex", active.Single(r => r.Room.Engine == "codex").Why);
    }

    [Fact]
    public void What_is_loaded_again_after_a_compact_is_not_counted_as_saved()
    {
        ContextGroup Group(ContextKind kind, long tokens) => new(kind, tokens, []);
        var usage = new ContextUsage(200_000, true, null, [Group(ContextKind.System, 30_000), Group(ContextKind.Mine, 20_000), Group(ContextKind.Mcp, 10_000), Group(ContextKind.Files, 140_000)], []);
        Assert.Equal(140_000 - RoomContext.SummaryTokens, new RoomContext(null!, usage, 250_000, null).CompactSaves);
    }

    [Theory]
    [InlineData(283_000, 1_000_000L, 250_000)]
    [InlineData(283_000, 200_000L, 167_000)] // 모델 최대가 더 작으면 그쪽
    [InlineData(0, 1_000_000L, 367_000)]     // 설정 없음 = CLI 기본 창
    [InlineData(283_000, null, 250_000)]
    public void The_limit_is_where_the_compact_happens(int window, long? max, long expected) => Assert.Equal(expected, RoomContextService.LimitOf(window, max));

    [Theory]
    [InlineData("../../secret")]
    [InlineData(Sid)]
    [InlineData("ffffffffffff")] // 지운 방
    [InlineData("")]
    public void Only_listed_rooms_open(string id)
    {
        Write(User("hi"));
        var page = new RoomContextModel(Service(Room(RoomId, Sid, 1), Room("ffffffffffff", "66666666-2222-3333-4444-555555555555", 1, deleted: true)));
        Assert.IsType<NotFoundResult>(page.OnGet(id));
        Assert.IsType<NotFoundResult>(page.OnGetDrawer(id));
        Assert.IsType<PageResult>(page.OnGet(RoomId));
        Assert.Equal(RoomId, page.Context.Room.RoomId);
    }

    [Fact]
    public void Missing_room_list_is_empty()
    {
        var service = Service();
        File.Delete(Path.Combine(_dir, "rooms.json"));
        Assert.Empty(service.Active());
        File.WriteAllText(Path.Combine(_dir, "rooms.json"), "[1]"); // 모양이 다른 파일
        Assert.Empty(service.Active());
    }
}
