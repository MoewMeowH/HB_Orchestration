using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace HB.Chat.Tests;

/// <summary>앱 MCP(hb-chat) 도구 × 방 단계: 어느 방에서 어느 도구가 숨고(없음) · 카드로 묻고 · 묻지 않고 도는지.</summary>
public sealed class AppToolsTests
{
    private const string Head = "mcp__hb-chat__";
    private static readonly string[] Terminal =
        ["terminal_list", "terminal_read", "terminal_stop", "browser_click", "browser_type", "browser_key", "browser_scroll", "browser_resize", "browser_screenshot", "browser_read"];
    private static readonly string[] Memory = ["room_search", "room_read", "room_memo_read", "room_memo_write", "user_todo"];

    private static RunSpec Spec(PermissionLevel level, bool agy) =>
        new(level, "opus", "15eb061e-7153-4c14-83ba-083385ed6945", false, "C:/data/mcp.json", "hb-orchestration", "규칙")
            { TerminalMcpConfigPath = "C:/data/mcp-terminal-r.json", RoomMemory = true, AgyRelay = agy };

    /// <summary>인자 목록에서 그 옵션(가변 인자)의 앱 도구 이름.</summary>
    private static string[] Section(IReadOnlyList<string> args, string option)
    {
        var found = new List<string>();
        for (var i = 0; i < args.Count; i++)
            if (args[i] == option)
                while (++i < args.Count && !args[i].StartsWith("--", StringComparison.Ordinal))
                    if (args[i].StartsWith(Head, StringComparison.Ordinal)) found.Add(args[i][Head.Length..]);
        return [.. found];
    }

    [Theory]
    [InlineData(PermissionLevel.Read, false)]
    [InlineData(PermissionLevel.Command, false)]
    [InlineData(PermissionLevel.Command, true)]
    [InlineData(PermissionLevel.App, false)]
    [InlineData(PermissionLevel.App, true)]
    public void ClaudeRoom_HiddenAndQuiet(PermissionLevel level, bool agy)
    {
        var args = ClaudeArgs.Build(Spec(level, agy), ["opus"]);
        string[] hidden = level == PermissionLevel.Read ? ["terminal_start", "browser_open", .. Terminal, "agy_run", "room_report"] : agy ? ["room_report"] : ["agy_run", "room_report"];
        hidden = [.. hidden, "schedule_notify"];
        string[] quiet = level == PermissionLevel.Read ? ["room_subs", "room_merge", .. Memory] : [.. Terminal, "room_subs", "room_merge", .. Memory];
        Assert.Equal(hidden, Section(args, "--disallowedTools"));
        Assert.Equal(quiet, Section(args, "--allowedTools")); // 둘 다 아니면 카드: room_open · room_send · room_link, 명령 · 앱 방은 terminal_start · browser_open · (켰으면) agy_run
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppLevel_CardTools_AreAskRules(bool agy)
    {
        // auto 모드는 ask 규칙이 없으면 호스트에 묻지 않는다 — 카드 도구가 빠지면 카드 없이 돈다
        string[] cards = ["terminal_start", "browser_open", "room_open", "room_send", "room_link", "file_show", .. agy ? ["agy_run"] : Array.Empty<string>()];
        Assert.Equal(cards.Order().Select(c => Head + c), ClaudeArgs.AppAskTools(Spec(PermissionLevel.App, agy)).Where(t => t.StartsWith(Head, StringComparison.Ordinal)).Order());
    }

    [Theory]
    [InlineData(PermissionLevel.Read, false)]
    [InlineData(PermissionLevel.Command, false)]
    [InlineData(PermissionLevel.Command, true)]
    [InlineData(PermissionLevel.App, true)]
    public void CodexRoom_Hidden(PermissionLevel level, bool agy)
    {
        var set = CodexMcp.Build(level, ("http://127.0.0.1:5290", "t"), agy, null, []);
        string[] hidden = level == PermissionLevel.Read ? ["room_open", "terminal_start", "browser_open", .. Terminal, "agy_run"] : agy ? ["room_open"] : ["room_open", "agy_run"];
        hidden = [.. hidden, "room_send", "room_link", "room_subs", "room_merge", "room_report", "schedule_notify"];
        Assert.Equal(hidden.Order(), ((JsonArray)set.Servers["hb-chat"]!["disabled_tools"]!).Select(t => (string)t!).Order());
    }

    /// <summary>방 열기 · 하위 방에 보내기 · 넣고 빼기 · 목록은 보통 방에만 보인다 — 하위 방과 총괄이 사라진 하위 방은 어느 단계에서도 못 본다.</summary>
    [Theory]
    [InlineData(PermissionLevel.Read)]
    [InlineData(PermissionLevel.Command)]
    [InlineData(PermissionLevel.App)]
    public void SubRoom_CannotOpenRooms(PermissionLevel level)
    {
        foreach (var role in new[] { RoomRole.Sub, RoomRole.DetachedSub })
        {
            foreach (var tool in new[] { "room_open", "room_send", "room_link", "room_subs", "room_merge" })
            {
                Assert.Contains(tool, Section(ClaudeArgs.Build(Spec(level, false) with { Role = role }, ["opus"]), "--disallowedTools"));
                Assert.DoesNotContain(tool, RoomRules.For(level, terminal: true, memory: true, role: role));
            }
        }
        // 보고는 총괄 방이 있는 하위 방에서만, 묻지 않고
        var sub = ClaudeArgs.Build(Spec(level, false) with { Role = RoomRole.Sub }, ["opus"]);
        Assert.Contains("room_report", Section(sub, "--allowedTools"));
        Assert.DoesNotContain("room_report", Section(sub, "--disallowedTools"));
        Assert.Contains("room_report로 보고한다", RoomRules.For(level, terminal: true, memory: true, role: RoomRole.Sub));
        var detached = ClaudeArgs.Build(Spec(level, false) with { Role = RoomRole.DetachedSub }, ["opus"]);
        Assert.DoesNotContain("room_report", Section(detached, "--allowedTools"));
        Assert.Contains("room_report", Section(detached, "--disallowedTools"));
        Assert.DoesNotContain("room_report", RoomRules.For(level, terminal: true, memory: true, role: RoomRole.DetachedSub));
        Assert.Contains("room_open", RoomRules.For(level, terminal: true, memory: true));
        // 하위 방 목록 보기 안내는 하위 방이 딸린 방에만
        Assert.DoesNotContain("room_subs", RoomRules.For(level, terminal: true, memory: true));
        Assert.Contains("room_subs", RoomRules.For(level, terminal: true, memory: true, subs: true));
    }

    /// <summary>알리기 도구는 예약 작업이 돌리는 턴에만 보이고, 묻지 않고 돈다.</summary>
    [Theory]
    [InlineData(PermissionLevel.Read)]
    [InlineData(PermissionLevel.App)]
    public void ScheduleNotify_OnlyInScheduledTurns(PermissionLevel level)
    {
        var args = ClaudeArgs.Build(Spec(level, false) with { Schedule = true }, ["opus"]);
        Assert.Contains("schedule_notify", Section(args, "--allowedTools"));
        Assert.DoesNotContain("schedule_notify", Section(args, "--disallowedTools"));
    }

    [Fact]
    public void Table_MatchesToolsInCode_AndRegistered()
    {
        // 도구를 코드에만 더하고 표에 안 적으면 여기서 떨어진다 (형식을 새로 만들었을 때도)
        var types = typeof(AppTools).Assembly.GetTypes().Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null).ToList();
        Assert.Equal(types.Select(t => t.Name).Order(), AppTools.Types.Select(t => t.Name).Order());
        var inCode = types.SelectMany(t => t.GetMethods()).Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name).OfType<string>().Order().ToList();
        Assert.Equal(inCode, AppTools.All.Select(t => t.Name).Order());

        var services = new ServiceCollection();
        services.AddMcpServer().WithTools(AppTools.Types);
        Assert.Equal(inCode, services.BuildServiceProvider().GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).Order());
    }

    /// <summary>ToolSearch는 세 단계에 모두 있고, 지휘자가 스스로 챙길 도구만 설명을 처음부터 싣는다 (나머지는 찾아서 불러온다).</summary>
    [Fact]
    public void ToolSearch_EveryLevel_KeepsSelfStartedToolsLoaded()
    {
        foreach (var level in Enum.GetValues<PermissionLevel>())
        {
            var args = ClaudeArgs.Build(Spec(level, false), ["opus"]).ToList();
            Assert.Contains("ToolSearch", args[args.IndexOf("--tools") + 1].Split(','));
        }

        var services = new ServiceCollection();
        services.AddMcpServer().WithTools(AppTools.Types);
        var loaded = services.BuildServiceProvider().GetServices<McpServerTool>()
            .Where(t => t.ProtocolTool.Meta?["anthropic/alwaysLoad"]?.ToJsonString() == "true").Select(t => t.ProtocolTool.Name); // 글자 "true"가 아니라 참값이어야 CLI가 읽는다
        Assert.Equal(["file_show", "room_memo_read", "room_memo_write", "room_read", "room_report", "room_search", "user_todo"], loaded.Order());
    }

    [Fact]
    public void Constants_PointAtTable()
    {
        foreach (var name in new[] { TerminalMcp.StartTool, TerminalMcp.BrowserOpenTool, AgyTools.RunTool, RoomOpen.Tool, RoomRelay.SendToolFull, RoomRelay.LinkToolFull, FileTools.ShowTool })
            Assert.True(AppTools.All.Single(t => t.Full == name).Card, name);
        Assert.Equal(7, AppTools.All.Count(t => t.Card)); // 카드 도구를 더하면 ToolGate에 처리도 — 없으면 늘 거절된다
    }

    [Fact]
    public void RuleTexts_NameOnlyToolsInTable()
    {
        var texts = new List<string>();
        foreach (var level in Enum.GetValues<PermissionLevel>())
        {
            texts.Add(RoomRules.For(level, terminal: true, memory: true, agy: true, subs: true));
            texts.Add(RoomRules.For(level, terminal: true, memory: true, project: true));
            texts.Add(RoomRules.For(level, terminal: true, memory: true, role: RoomRole.Sub));
            texts.Add(CodexRoomRules.For(level, terminal: true, memory: true, agy: true));
        }
        var named = texts.SelectMany(t => Regex.Matches(t, @"\b(?:terminal|browser|room|file)_[a-z_]+|\bagy_run").Select(m => m.Value)).Distinct().ToList();
        Assert.NotEmpty(named);
        Assert.All(texts, t => Assert.Contains("file_show", t)); // 모든 방 · 단계에서 쓴다
        Assert.All(named, n => Assert.Contains(n, AppTools.All.Select(t => t.Name)));
    }
}
