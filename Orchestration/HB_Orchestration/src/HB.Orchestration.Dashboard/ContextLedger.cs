using System.Text.Json;
using System.Text.RegularExpressions;

namespace HB.Orchestration.Dashboard;

/// <summary>컨텍스트를 채운 것의 갈래 (화면 차례).</summary>
public enum ContextKind
{
    /// <summary>Claude Code에 딸려 오는 것: 시스템 프롬프트 · 내장 도구 정의 · 기본 스킬과 서브에이전트 목록 · 안내.</summary>
    System,
    /// <summary>내가 넣은 것: 지침 · 훅 · 기억 · 내가 만들거나 깐 스킬과 서브에이전트 · 채팅 앱의 방 안내.</summary>
    Mine,
    /// <summary>MCP 서버의 도구 정의 · 설명.</summary>
    Mcp,
    /// <summary>사용자 글 · Claude 답과 생각 · 압축 요약.</summary>
    Chat,
    /// <summary>파일을 읽고 찾은 것 (Read · Grep · 셸의 cat · grep). 부른 글과 그 결과.</summary>
    Files,
    /// <summary>그 밖의 도구를 부른 글과 그 결과 (명령 실행 · 편집 · MCP · 스킬).</summary>
    Tools,
    /// <summary>서브에이전트 · 외부 에이전트가 돌려준 글.</summary>
    Agents,
}

public sealed record ContextItem(string Name, long Tokens, int Count);

public sealed record ContextGroup(ContextKind Kind, long Tokens, IReadOnlyList<ContextItem> Items);

/// <param name="Total">지금 컨텍스트 크기. <paramref name="Measured"/>면 마지막 답의 사용량(실측), 아니면 항목 어림의 합 (압축 뒤 첫 답 전).</param>
/// <param name="UnusedServers">도구 정의를 싣고 있지만 지금 컨텍스트 안에서 한 번도 부르지 않은 MCP 서버.</param>
public sealed record ContextUsage(long Total, bool Measured, string? Model, IReadOnlyList<ContextGroup> Groups, IReadOnlyList<string> UnusedServers)
{
    public long Of(ContextKind kind) => Groups.FirstOrDefault(g => g.Kind == kind)?.Tokens ?? 0;
}

/// <summary>글자 수로 토큰을 어림한다. 계수는 세션 기록 1,413턴의 실제 사용량에 맞춘 값 (턴마다 오차 5.8%, 합계 비율 0.989).</summary>
public static class ContextTokens
{
    public const double Image = 1065.5, SignatureChar = 0.2698, UserMessage = 95;

    public static double Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int letters = 0, spaces = 0, marks = 0, wide = 0;
        foreach (var c in text)
        {
            if (c > 127) wide++;
            else if (char.IsAsciiLetterOrDigit(c)) letters++;
            else if (c <= ' ') spaces++;
            else marks++;
        }
        return letters * 0.4087 + spaces * 0.1366 + marks * 0.7564 + wide * 1.7327;
    }
}

/// <summary>
/// Claude Code 세션 기록 한 줄씩을 받아 '지금 컨텍스트에 무엇이 들어 있나'를 갈래 · 항목별로 모은다.
/// 총량은 마지막 답의 사용량(실측), 항목은 글자 수 어림이다. 압축 표시를 만나면 그 앞의 것은 이어 남긴 줄만 두고 버린다.
/// 곁가지(isSidechain)는 다른 컨텍스트라 세지 않는다. 화면에 갈 이름은 짧게 자르고 비밀 값 모양을 가린다.
/// </summary>
/// <param name="claudeHome">내 스킬 · 명령 파일이 있는 폴더 (~/.claude).</param>
public sealed partial class ContextLedger(string claudeHome)
{
    private readonly record struct Entry(ContextKind Kind, string Name, double Tokens, string? Uuid, string? Server, int Count = 1, string? Tool = null);

    public const int ItemsShown = 8;
    private const int NameLength = 70;

    /// <summary>'나머지'의 이름 — 어림이 실측보다 작을 때의 차이.</summary>
    public const string Unexplained = "재지 못한 나머지";

    /// <summary>채팅 앱이 시스템 프롬프트 끝에 붙이는 방 안내의 첫 문장. 앱에서 이 문장이 바뀌면 나뉘지 않고 시스템 프롬프트에 함께 셈한다.</summary>
    private const string RoomGuide = "이 대화는 HB_Chat 채팅 앱의 방이다.";

    /// <summary>claude.ai 계정에서 따라온 스킬의 이름 앞머리.</summary>
    private const string Synced = "anthropic-skills:";

    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, (ContextKind Kind, string Name)> _calls = new(StringComparer.Ordinal);
    private List<Entry> _shape = [];
    private List<Entry> _snapshot = []; // shape가 없는 옛 기록의 시스템 프롬프트
    private int _counted;               // 마지막 실측이 담은 항목 수 (뒤의 것은 다음 요청에 들어간다)
    private string? _message;
    private long? _total;
    private string? _model;

    /// <summary>시스템 프롬프트 · 도구 정의를 이미 받았나.</summary>
    public bool HasShape => _shape.Count > 0;

    public bool HasSnapshot => _snapshot.Count > 0;

    public void Add(JsonElement line)
    {
        if (line.ValueKind != JsonValueKind.Object || Flag(line, "isSidechain")) return;
        switch (Str(line, "type"))
        {
            case "user": User(line); break;
            case "assistant": Assistant(line); break;
            case "attachment": Attachment(line); break;
            case "api-request-shape": Shape(line); break;
            case "system" when Str(line, "subtype") == "compact_boundary": Compact(line); break;
        }
    }

    // ── 줄 종류별 ───────────────────────────────────────────────────────────

    private void Compact(JsonElement line)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (Prop(Prop(Prop(line, "compactMetadata"), "preservedMessages"), "allUuids") is { ValueKind: JsonValueKind.Array } uuids)
            foreach (var u in uuids.EnumerateArray())
                if (u.ValueKind == JsonValueKind.String) keep.Add(Text(u));
        _entries.RemoveAll(e => e.Uuid is null || !keep.Contains(e.Uuid));
        _counted = _entries.Count;
        _total = null;
        _message = null;
    }

    private void Shape(JsonElement line)
    {
        if (Prop(line, "shape") is not { ValueKind: JsonValueKind.Object } shape) return;
        var list = new List<Entry>();
        if (Prop(shape, "system") is { ValueKind: JsonValueKind.Array } system)
            foreach (var s in system.EnumerateArray()) list.AddRange(Prompt(Str(s, "text") ?? ""));
        if (Prop(shape, "tools") is { ValueKind: JsonValueKind.Array } tools)
            foreach (var t in tools.EnumerateArray()) list.Add(Definition(t, null));
        if (list.Count > 0) _shape = list;
    }

    private static IEnumerable<Entry> Prompt(string text)
    {
        var guide = text.IndexOf(RoomGuide, StringComparison.Ordinal);
        yield return new(ContextKind.System, "시스템 프롬프트", ContextTokens.Of(guide < 0 ? text : text[..guide]), null, null);
        if (guide >= 0) yield return new(ContextKind.Mine, "HB_Chat 방 안내", ContextTokens.Of(text[guide..]), null, null);
    }

    private static Entry Definition(JsonElement tool, string? uuid)
    {
        var tokens = ContextTokens.Of(tool.GetRawText());
        var name = Str(tool, "name");
        return ServerOf(name) is { } server
            ? new(ContextKind.Mcp, $"{server} 도구 정의", tokens, uuid, server, Tool: name)
            : new(ContextKind.System, "내장 도구 정의", tokens, uuid, null, Tool: name);
    }

    private void Assistant(JsonElement line)
    {
        if (Prop(line, "message") is not { ValueKind: JsonValueKind.Object } message) return;
        var model = Str(message, "model");
        if (model == "<synthetic>") return; // CLI가 끼운 안내 — 모델이 낸 답이 아니다
        if (Prop(message, "usage") is { ValueKind: JsonValueKind.Object } usage)
        {
            var total = Num(usage, "input_tokens") + Num(usage, "cache_read_input_tokens") + Num(usage, "cache_creation_input_tokens");
            var id = Str(message, "id");
            if (total > 0)
            {
                // 한 답이 여러 줄로 남는다 (같은 id · 같은 사용량). 첫 줄 앞까지가 그 요청에 실린 것이다
                if (id is null || id != _message) _counted = _entries.Count;
                _message = id;
                _total = total;
                _model = model;
            }
        }
        var uuid = Str(line, "uuid");
        if (Prop(message, "content") is not { ValueKind: JsonValueKind.Array } content) return;
        foreach (var block in content.EnumerateArray())
            switch (Str(block, "type"))
            {
                case "text": Put(ContextKind.Chat, "Claude 답", ContextTokens.Of(Str(block, "text")), uuid); break;
                case "thinking": Put(ContextKind.Chat, "Claude 생각", (Str(block, "signature")?.Length ?? 0) * ContextTokens.SignatureChar, uuid); break;
                case "tool_use":
                    var name = Str(block, "name") ?? "도구";
                    var input = Prop(block, "input") ?? default;
                    var call = CallOf(name, input, Str(line, "cwd"));
                    if (Str(block, "id") is { } callId) _calls[callId] = call;
                    Put(call.Kind, call.Name, input.ValueKind == JsonValueKind.Undefined ? 0 : ContextTokens.Of(input.GetRawText()), uuid, ServerOf(name));
                    break;
            }
    }

    private void User(JsonElement line)
    {
        if (Prop(line, "message") is not { ValueKind: JsonValueKind.Object } message || Prop(message, "content") is not { } content) return;
        var uuid = Str(line, "uuid");
        var kind = Flag(line, "isCompactSummary") ? "압축 요약" : Flag(line, "isMeta") ? "스킬 · 앱이 넣은 글" : "사용자 글";
        if (content.ValueKind == JsonValueKind.String)
        {
            Say(Text(content), ContextTokens.UserMessage);
            return;
        }
        if (content.ValueKind != JsonValueKind.Array) return;
        var overhead = ContextTokens.UserMessage;
        foreach (var block in content.EnumerateArray())
        {
            switch (Str(block, "type"))
            {
                case "text": Say(Str(block, "text") ?? "", overhead); break;
                case "image" or "document": Put(ContextKind.Chat, "붙인 그림 · 문서", ContextTokens.Image + overhead, uuid); break;
                case "tool_result":
                    var call = Str(block, "tool_use_id") is { } id && _calls.TryGetValue(id, out var known) ? known : (Kind: ContextKind.Tools, Name: "도구 결과");
                    Put(call.Kind, call.Name, ResultTokens(Prop(block, "content")) + overhead, uuid, count: 0); // 횟수는 부른 쪽에서 셌다
                    break;
            }
            overhead = 0;
        }

        void Say(string text, double extra)
        {
            var tokens = ContextTokens.Of(text) + extra;
            if (text.StartsWith("<task-notification>", StringComparison.Ordinal)) Put(ContextKind.Agents, "백그라운드 알림", tokens, uuid);
            else Put(ContextKind.Chat, kind, tokens, uuid);
        }
    }

    private static double ResultTokens(JsonElement? content)
    {
        if (content is not { } c) return 0;
        if (c.ValueKind == JsonValueKind.String) return ContextTokens.Of(Text(c));
        if (c.ValueKind != JsonValueKind.Array) return 0;
        var sum = 0.0;
        foreach (var b in c.EnumerateArray())
            sum += Str(b, "type") is "image" or "document" ? ContextTokens.Image : ContextTokens.Of(Str(b, "text") ?? Str(b, "tool_name"));
        return sum;
    }

    /// <summary>
    /// 앱이 끼운 글. rendered가 모델이 실제로 받은 글이라 그것만 센다. rendered 없이도 실리는 것은 불러온 도구 정의와 자동 모드 규칙뿐이다.
    /// </summary>
    private void Attachment(JsonElement line)
    {
        if (Prop(line, "attachment") is not { ValueKind: JsonValueKind.Object } a) return;
        var uuid = Str(line, "uuid");
        var type = Str(a, "type");
        switch (type)
        {
            case "prompt_snapshot":
                if (Prop(a, "systemPrompt") is { ValueKind: JsonValueKind.Array } prompt)
                    _snapshot = [.. prompt.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).SelectMany(p => Prompt(Text(p)))];
                return;
            case "deferred_tools_record":
                if (Prop(a, "entries") is { ValueKind: JsonValueKind.Array } entries)
                    foreach (var e in entries.EnumerateArray()) _entries.Add(Definition(e, uuid));
                return;
            case "auto_mode_rules":
                Put(ContextKind.System, "자동 모드 규칙", ContextTokens.Of(Str(a, "text")), uuid);
                return;
            case "instructions":
                if (Prop(a, "files") is { ValueKind: JsonValueKind.Array } files)
                    foreach (var f in files.EnumerateArray())
                        if (f.ValueKind == JsonValueKind.Object) Put(ContextKind.Mine, "지침 " + ShortPath(Str(f, "path") ?? "", Str(line, "cwd")), ContextTokens.Of(Str(f, "content")), uuid);
                return;
            case "skill_listing":
                Listing(line, "스킬 목록", Strings(a, "names"), name => IsMine(name, Str(line, "cwd")), uuid);
                return;
            case "agent_listing_delta":
                var builtIn = Strings(a, "builtInTypes");
                Listing(line, "서브에이전트 목록", Prop(a, "builtInTypes") is { ValueKind: JsonValueKind.Array } ? Strings(a, "addedTypes") : [], name => !builtIn.Contains(name), uuid);
                return;
        }

        var tokens = 0.0;
        if (Prop(line, "rendered") is { ValueKind: JsonValueKind.Array } rendered)
            foreach (var r in rendered.EnumerateArray()) tokens += ResultTokens(Prop(r, "content"));
        if (tokens == 0) return;
        if (type == "invoked_skills")
        {
            Bodies(a, tokens, uuid);
            return;
        }
        var (kind, name) = type switch
        {
            "queued_command" => (Str(a, "prompt") ?? "").StartsWith("<task-notification>", StringComparison.Ordinal)
                ? (ContextKind.Agents, "백그라운드 알림") : (ContextKind.Chat, "사용자 글"),
            "deferred_tools_delta" => (ContextKind.Mcp, "나중에 불러올 도구 이름"),
            "mcp_instructions_delta" => (ContextKind.Mcp, "서버 설명"),
            "edited_text_file" or "compact_file_reference" or "read_truncation_notice" => (ContextKind.Files, "바뀐 파일 알림"),
            "nested_memory" => (ContextKind.Mine, "하위 폴더 지침"),
            "account_memory_recall" => (ContextKind.Mine, "기억 목록"),
            "hook_additional_context" or "hook_blocking_error" => (ContextKind.Mine, "훅이 넣은 글"),
            _ => (ContextKind.System, "환경 · 상태 안내"),
        };
        Put(kind, name, tokens, uuid);
    }

    /// <summary>
    /// 목록 하나를 기본으로 딸려 온 것과 내가 넣은 것으로 나눈다. 한 항목은 '- 이름: 설명' 줄부터 다음 항목 앞까지다.
    /// 이름이나 출처가 따로 적히지 않은 옛 기록은 가를 수 없어 통째로 둔다.
    /// </summary>
    private void Listing(JsonElement line, string what, HashSet<string> names, Func<string, bool> isMine, string? uuid)
    {
        double basic = 0, mine = 0;
        int basics = 0, mines = 0;
        var inMine = false;
        if (Prop(line, "rendered") is { ValueKind: JsonValueKind.Array } rendered)
            foreach (var row in rendered.EnumerateArray().SelectMany(r => (Str(r, "content") ?? "").Split('\n')))
            {
                var end = row.IndexOf(": ", StringComparison.Ordinal);
                if (row.StartsWith("- ", StringComparison.Ordinal) && (end < 0 ? row[2..] : row[2..end]) is var name && names.Contains(name))
                {
                    inMine = isMine(name);
                    if (inMine) mines++; else basics++;
                }
                var tokens = ContextTokens.Of(row) + ContextTokens.Of("\n");
                if (inMine) mine += tokens; else basic += tokens;
            }
        Put(ContextKind.System, names.Count > 0 ? "기본 " + what : what, basic, uuid, count: names.Count > 0 ? basics : 1); // 내 것만 온 목록이면 머리글뿐이라 0개다
        if (mines > 0) Put(ContextKind.Mine, "내 " + what, mine, uuid, count: mines);
    }

    /// <summary>압축 뒤에 다시 실린, 앞서 부른 스킬들의 본문을 기본과 내 것으로 나눈다. 앞에 붙는 안내는 내 것이 있으면 그쪽에 셈한다.</summary>
    private void Bodies(JsonElement a, double tokens, string? uuid)
    {
        var basic = 0.0;
        int basics = 0, mines = 0;
        if (Prop(a, "skills") is { ValueKind: JsonValueKind.Array } skills)
            foreach (var s in skills.EnumerateArray())
            {
                var came = Str(s, "path")?.StartsWith("bundled:", StringComparison.Ordinal) == true || Str(s, "name")?.StartsWith(Synced, StringComparison.Ordinal) == true;
                if (came) basic += ContextTokens.Of(Str(s, "content"));
                if (came) basics++; else mines++;
            }
        if (basics > 0) Put(ContextKind.System, "부른 스킬 본문", mines > 0 ? basic : tokens, uuid, count: basics);
        if (mines > 0) Put(ContextKind.Mine, "부른 스킬 본문", tokens - basic, uuid, count: mines);
    }

    /// <summary>
    /// 내가 만들거나 깐 스킬인가. claude.ai 계정에서 따라온 것(anthropic-skills:)은 아니다. 플러그인 · 하위 폴더 스킬은 이름에 ':'가 있고,
    /// 나머지는 내 폴더나 작업 폴더(와 그 위)에 파일이 있으면 내 것, 없으면 Claude Code에 든 것이다.
    /// </summary>
    private bool IsMine(string skill, string? cwd)
    {
        if (skill.StartsWith(Synced, StringComparison.Ordinal)) return false;
        if (skill.Contains(':') || Has(claudeHome)) return true;
        for (var dir = cwd; dir is { Length: > 0 }; dir = Path.GetDirectoryName(dir))
            if (Has(Path.Combine(dir, ".claude"))) return true;
        return false;

        bool Has(string claude) => File.Exists(Path.Combine(claude, "skills", skill, "SKILL.md")) || File.Exists(Path.Combine(claude, "commands", skill + ".md"));
    }

    private void Put(ContextKind kind, string name, double tokens, string? uuid, string? server = null, int count = 1) => _entries.Add(new(kind, name, tokens, uuid, server, count));

    // ── 합계 ───────────────────────────────────────────────────────────────

    /// <summary>지금 모은 것. 아직 아무것도 없으면 null.</summary>
    public ContextUsage? Build()
    {
        var counted = (_shape.Count > 0 ? _shape : _snapshot).Concat(_total is null ? _entries : _entries.Take(_counted)).ToList();
        // 불러온 도구 정의는 요청 모양과 불러온 기록 두 곳에 적힌다 (압축하면 다시 적힌다) — 도구마다 한 번만 센다
        var tools = new HashSet<string>(StringComparer.Ordinal);
        counted.RemoveAll(e => e.Tool is not null && !tools.Add(e.Tool));
        if (counted.Count == 0 && _total is null) return null;

        var guess = counted.Sum(e => e.Tokens);
        var total = _total ?? (long)Math.Round(guess);
        if (guess > total) counted = [.. counted.Select(e => e with { Tokens = e.Tokens * total / guess })];
        else if (total - guess >= 1) counted.Add(new(ContextKind.System, Unexplained, total - guess, null, null));

        var groups = Enum.GetValues<ContextKind>()
            .Select(kind =>
            {
                var items = counted.Where(e => e.Kind == kind).GroupBy(e => e.Name, StringComparer.Ordinal)
                    .Select(g => new ContextItem(g.Key, (long)Math.Round(g.Sum(e => e.Tokens)), g.Sum(e => e.Count)))
                    .Where(i => i.Tokens > 0).OrderByDescending(i => i.Tokens).ToList();
                return new ContextGroup(kind, items.Sum(i => i.Tokens), items);
            })
            .Where(g => g.Items.Count > 0).ToList();

        var used = _entries.Where(e => e.Kind != ContextKind.Mcp && e.Server is not null).Select(e => e.Server).ToHashSet(StringComparer.Ordinal);
        var unused = counted.Where(e => e.Kind == ContextKind.Mcp && e.Server is not null && !used.Contains(e.Server)).Select(e => e.Server!)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new ContextUsage(total, _total is not null, _model, groups, unused);
    }

    // ── 이름 ───────────────────────────────────────────────────────────────

    private static (ContextKind Kind, string Name) CallOf(string tool, JsonElement input, string? cwd)
    {
        switch (tool)
        {
            case "Read" or "Edit" or "Write" or "NotebookEdit":
                return (tool == "Read" ? ContextKind.Files : ContextKind.Tools, ShortPath(Str(input, "file_path") ?? Str(input, "notebook_path") ?? tool, cwd));
            case "Bash" or "PowerShell":
                var command = Str(input, "command");
                var (kind, sort, reader) = SortOf(command);
                return (kind, sort + ": " + (Str(input, "description") is { Length: > 0 } d ? Clean(d) : reader ?? Program(command)));
            case "Agent" or "Task":
                return (ContextKind.Agents, "서브에이전트: " + Clean(Str(input, "description") ?? Str(input, "subagent_type") ?? "-"));
            case "Skill":
                return (ContextKind.Tools, "스킬 " + Clean(Str(input, "skill") ?? "-"));
            case "Grep" or "Glob":
                return (ContextKind.Files, "파일 찾기");
        }
        if (ServerOf(tool) is not { } server) return (ContextKind.Tools, Clean(tool));
        var call = tool[(tool.LastIndexOf("__", StringComparison.Ordinal) + 2)..];
        return call == "run_mode"
            ? (ContextKind.Agents, "외부 에이전트: " + Clean(Str(input, "mode") ?? call))
            : (ContextKind.Tools, Clean($"{server} · {call}"));
    }

    /// <summary>mcp__서버__도구 → 서버. MCP 도구가 아니면 null.</summary>
    private static string? ServerOf(string? tool)
    {
        if (tool is null || !tool.StartsWith("mcp__", StringComparison.Ordinal)) return null;
        var end = tool.IndexOf("__", 5, StringComparison.Ordinal);
        return end > 5 ? Clean(tool[5..end]) : null;
    }

    private static readonly HashSet<string> Reading = new(StringComparer.OrdinalIgnoreCase) { "cat", "sed", "head", "tail", "awk", "nl", "less", "cut", "tr", "Get-Content", "gc" };
    private static readonly HashSet<string> Finding = new(StringComparer.OrdinalIgnoreCase) { "grep", "rg", "find", "ls", "wc", "tree", "stat", "du", "Select-String", "Get-ChildItem", "gci", "dir", "Test-Path" };
    /// <summary>읽기에 섞여도 종류를 바꾸지 않는 것 — 대개 출력이 작다. 이것뿐이면 실행이다.</summary>
    private static readonly HashSet<string> Minor = new(StringComparer.OrdinalIgnoreCase)
        { "cd", "Set-Location", "echo", "printf", "pwd", "export", "set", "for", "done", "fi", "true", "}", "date", "mkdir", "cp", "mv", "rm", "sleep", "git" };

    /// <summary>셸 명령이 파일을 읽은 것인가, 찾은 것인가, 그 밖의 실행인가. 문장마다 첫 프로그램으로 어림한다. 모르는 것이나 `>`로 파일에 쓰는 것이 있으면 실행이다.</summary>
    /// <returns>Reader는 읽거나 찾은 첫 프로그램 (위 목록에 있는 이름뿐), 실행이면 null.</returns>
    private static (ContextKind Kind, string Sort, string? Reader) SortOf(string? command)
    {
        var run = (ContextKind.Tools, "실행", (string?)null);
        var text = command ?? "";
        if (text.Length > 4000) return run; // 대개 스크립트를 쓰거나 돌리는 글이다
        text = Quoted().Replace(text.Replace("\\\r\n", " ").Replace("\\\n", " "), "_");
        text = Redirect().Replace(Substitution().Replace(text, "_"), " ");
        if (text.Contains('>')) return run;
        text = Setting().Replace(text, " ");
        string? read = null, find = null;
        foreach (var part in text.Split(["&&", "||", ";", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var words = part.Split('|')[0].Split([' ', '\t', '\r', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
                .SkipWhile(w => w is "do" or "then" or "else" or "if" or "{" or "!").ToArray();
            if (words.Length == 0 || words[0][0] == '#') continue;
            var name = words[0].Replace('\\', '/').Split('/')[^1];
            if (Minor.Contains(name)) continue;
            if (Reading.Contains(name) && !(name == "sed" && words.Any(w => InPlace().IsMatch(w)))) read ??= name;
            else if (Finding.Contains(name) && !(name == "find" && words.Any(w => w is "-delete" or "-exec" or "-execdir"))) find ??= name;
            else return run;
        }
        return read is not null ? (ContextKind.Files, "읽기", read) : find is not null ? (ContextKind.Files, "찾기", find) : run;
    }

    /// <summary>설명이 없는 명령은 프로그램 이름만 보인다 — 인자에는 비밀 값이 들어 있을 수 있다.</summary>
    private static string Program(string? command)
    {
        const string none = "이름 없음";
        var text = command ?? "";
        if (text.Length > 4000) text = text[..4000];
        // 변수 넣기는 따옴표로 묶은 값까지 지우고, 따옴표 안의 글은 끊는 글자로 나뉘지 않게 한 낱말로 만든다
        text = Assignment().Replace(text, " ");
        text = Quoted().Replace(text, m => m.Value.AsSpan(1, m.Length - 2).IndexOfAny(";|&\n") >= 0 ? "_" : m.Value[1..^1].Replace(' ', '_'));
        foreach (var part in text.Split(["&&", "||", ";", "|", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part.Split([' ', '\t', '\r', '&', '('], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (word is null || word[0] == '#') continue;
            if (part.Contains('"') || part.Contains('\''))
            {
                // 짝이 안 맞는 따옴표 — 그 뒤는 값의 조각일 수 있다. 이 조각의 첫 낱말까지만 믿는다
                if (word.Contains('"') || word.Contains('\'') || Skipped(word)) return none;
            }
            if (Skipped(word)) continue;
            var name = word.Replace('\\', '/').Split('/')[^1];
            return ProgramName().IsMatch(name) ? Clean(name) : none;
        }
        return none;

        static bool Skipped(string word) => word is "cd" or "Set-Location" or "export" or "set";
    }

    private static string ShortPath(string path, string? cwd)
    {
        var p = path.Replace('\\', '/');
        var root = (cwd ?? "").Replace('\\', '/').TrimEnd('/');
        if (root.Length > 0 && p.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase)) p = p[(root.Length + 1)..];
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // 끝 세 마디면 어느 파일인지 안다. 이름이 길면 앞을 줄인다
        p = parts.Length > 3 ? "…/" + string.Join('/', parts[^3..]) : p;
        // 파일 이름은 길고 숫자가 섞여도 키가 아니다 — 긴 덩어리 가리기는 하지 않는다
        p = Secret().Replace(Spaces().Replace(p, " "), "${k}…");
        return p.Length > NameLength ? "…" + p[^(NameLength - 1)..] : p;
    }

    /// <summary>화면에 보일 이름: 한 줄로, 비밀 값 모양은 가리고, 짧게.</summary>
    private static string Clean(string text)
    {
        var one = Spaces().Replace(text.Length > 400 ? text[..400] : text, " ").Trim();
        one = Secret().Replace(one, "${k}…");
        one = LongToken().Replace(one, "…");
        return one.Length > NameLength ? one[..(NameLength - 1)] + "…" : one;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[$\w:]+=(?:\s*""[^""]*""|\s*'[^']*'|\S*)")] private static partial Regex Assignment();
    [GeneratedRegex(@"""[^""]*""|'[^']*'")] private static partial Regex Quoted();
    [GeneratedRegex(@"^[\w.\-]+$")] private static partial Regex ProgramName();
    /// <summary>파일에 쓰지 않는 돌리기 (2&gt;&amp;1 · 버리기).</summary>
    [GeneratedRegex(@"\d?>&\d|[\d&*]?>>?\s*(?:/dev/null|\$null)")] private static partial Regex Redirect();
    /// <summary>따옴표를 치운 글의 변수 넣기. `--in-place=.bak` 같은 옵션의 뒷부분은 아니다.</summary>
    [GeneratedRegex(@"(?<![\w$:\-])[$\w:]+=[^\s;&|]*")] private static partial Regex Setting();
    [GeneratedRegex(@"\$\((?:[^()]|\([^()]*\))*\)")] private static partial Regex Substitution();
    [GeneratedRegex(@"^(?:-[a-zA-Z]*i|--in-place)")] private static partial Regex InPlace();
    /// <summary>이름 뒤의 값 (`=` · `:` · is 뒤는 무엇이든 — 인증 방식 이름과 따옴표로 묶은 값까지, 그냥 띄어 쓴 것은 숫자가 든 낱말만).</summary>
    [GeneratedRegex(@"(?<k>(?:key|token|secret|passw(?:or)?d|pwd|authorization|비밀번호|암호)[""']?\s*(?:[=:]|\bis\b)\s*)(?:(?:bearer|basic|token)\s+)?(?:""[^""]*""?|'[^']*'?|\S+)|(?<k>(?:key|token|secret|passw(?:or)?d|pwd|bearer|basic|비밀번호|암호)\s+)(?=\S*\d)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
    /// <summary>글자와 숫자가 섞인 긴 덩어리 (API 키 모양). 경로의 / · . 은 끊는 자리라 보통 파일 이름은 걸리지 않는다.</summary>
    [GeneratedRegex(@"(?=[A-Za-z_\-+=]*\d)(?=[\d_\-+=]*[A-Za-z])[A-Za-z0-9_\-+=]{28,}")] private static partial Regex LongToken();

    // ── JSON ───────────────────────────────────────────────────────────────

    private static JsonElement? Prop(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

    private static string? Str(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.String } v ? Text(v) : null;

    /// <summary>글자 가운데서 잘린 이모지(짝 없는 서로게이트)는 GetString이 거절한다 — 그때는 적힌 그대로 센다.</summary>
    private static string Text(JsonElement v)
    {
        try { return v.GetString()!; }
        catch (InvalidOperationException) { return v.GetRawText(); }
    }

    private static HashSet<string> Strings(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.Array } list
        ? list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(Text).ToHashSet(StringComparer.Ordinal) : [];

    private static bool Flag(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.True };

    private static long Num(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? n : 0;
}
