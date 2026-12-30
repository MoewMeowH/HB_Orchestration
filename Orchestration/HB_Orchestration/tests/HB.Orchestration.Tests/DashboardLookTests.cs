using HB.Orchestration.Agents;
using HB.Orchestration.Dashboard;
using HB.Orchestration.Records;
using HB.Orchestration.Dashboard.Pages;
using HB.Orchestration.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HB.Orchestration.Tests;

/// <summary>대시보드 화면이 보이는 값: 첫 화면 요약 · 거르기 주소, 모드 흐름 카드, 머리줄 채택률, 공용 파일.</summary>
public sealed class DashboardLookTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hb-look-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private IndexModel Index()
    {
        var options = Options.Create(new RecordReadOptions { LogPath = Path.Combine(_dir, "calls.jsonl"), McpConfigDir = _dir, ClaudeProjectsDir = Path.Combine(_dir, "projects") });
        return new IndexModel(options, new CallLogCache(options, NullLogger<CallLogCache>.Instance), new VerdictLogCache(options),
            new SubagentResultsService(options, new ClaudeSessionsService(options, NullLogger<ClaudeSessionsService>.Instance), NullLogger<SubagentResultsService>.Instance),
            new ModesConfigService(options, _ => null));
    }

    private Task Add(string id, bool success = true, long? input = null, long? cached = null, string? provider = null, int daysAgo = 0) =>
        CallLog.AppendAsync(new CallRecord
        {
            Id = id, Timestamp = DateTimeOffset.Now.AddDays(-daysAgo), Tool = "review", Model = "m", Prompt = "p", Success = success,
            Error = success ? null : "[실패] x", InputTokens = input, CachedInputTokens = cached, OutputTokens = input is null ? null : 10, Provider = provider,
        }, Path.Combine(_dir, "calls.jsonl"));

    [Fact]
    public async Task Cache_rate_leaves_out_calls_without_a_cache_value()
    {
        await Add("a", input: 100, cached: 80);
        await Add("b", input: 100, cached: 0);
        await Add("c", input: 5000); // 제공사가 값을 주지 않음
        var m = Index();
        m.OnGet();

        Assert.Equal(0.4, m.CacheRate!.Value, 3);
    }

    [Fact]
    public async Task Cache_rate_is_empty_when_no_call_has_one()
    {
        await Add("a", input: 100);
        var m = Index();
        m.OnGet();

        Assert.Null(m.CacheRate);
    }

    [Fact]
    public async Task Fail_filter_keeps_only_failures_and_stays_in_the_links()
    {
        await Add("ok");
        await Add("bad", success: false);
        var m = Index();
        m.Fail = true;
        m.View = "table";
        m.OnGet();

        Assert.Equal("bad", Assert.Single(m.Calls).Id);
        Assert.Equal("?Days=7&P=2&Fail=true&View=table", m.PageUrl(2));
        Assert.Equal("?Days=30&P=1&View=table", m.Url(days: 30, fail: false));
        Assert.Equal("?Days=7&P=1&Fail=true", m.Url(table: false));
        Assert.Equal(("?Run=r%261&Days=0&View=table", "?Days=7&View=table"), (m.RunUrl("r&1"), m.ClearUrl));
        m.Run = "r1";
        Assert.Equal("?Days=7&P=1&Fail=true&View=table", m.Url(run: ""));
    }

    [Fact]
    public async Task Free_providers_are_counted_apart_and_today_is_not_in_the_average()
    {
        await Add("paid", input: 90, provider: "openai");
        await Add("free", input: 990, provider: "local"); // 기본 FreeProviders
        await Add("old", input: 690, provider: "openai", daysAgo: 2);
        var m = Index();
        m.OnGet();

        Assert.Equal((100L, 1000L, 100L), (m.TodayCounted, m.TodayFree, m.WeekDailyAverage));
        Assert.Equal((90L, 10L), m.TodaySplit);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(999, "999")]
    [InlineData(202_600, "203K")]
    [InlineData(999_499, "999K")]
    [InlineData(999_500, "1.0M")]
    [InlineData(1_240_000, "1.2M")]
    public void Short_tokens(long tokens, string expected) => Assert.Equal(expected, IndexModel.Short(tokens));

    [Theory]
    [InlineData("codex_cli_sol", "SO")]
    [InlineData("x", "X")]
    [InlineData("__", "?")]
    public void Initials_use_the_last_part_of_the_name(string name, string expected) => Assert.Equal(expected, IndexModel.Initials(name));

    private static StepDefinition Step(string id, params string[] from) => new() { Id = id, Role = "r", Agent = id, From = from.Length == 0 ? null : [.. from] };

    private static string Shape(ModeFlow flow, params StepDefinition[] steps) =>
        string.Join(" > ", ModesModel.StagesOf(new ModeDefinition { Flow = flow, Steps = [.. steps] }).Select(s => string.Join("+", s.Select(x => x.Id))));

    [Fact]
    public void Flow_card_puts_steps_that_run_together_in_one_stage()
    {
        Assert.Equal("a > b > c", Shape(ModeFlow.Sequential, Step("a"), Step("b"), Step("c")));
        Assert.Equal("a+b", Shape(ModeFlow.Concurrent, Step("a"), Step("b")));
        Assert.Equal("a+b > c", Shape(ModeFlow.Debate, Step("a"), Step("b"), Step("c")));
        Assert.Equal("a+b > c > d", Shape(ModeFlow.Graph, Step("a"), Step("b", "input"), Step("c", "a", "b"), Step("d", "input", "C")));
        Assert.Equal("a+b", Shape(ModeFlow.Graph, Step("a"), Step("b", [null!]))); // 손으로 고친 파일의 null
    }

    [Fact]
    public void Adoption_rate_adds_the_rows_up_before_dividing()
    {
        var rate = VerdictStats.Rate([new VerdictRow("a") { Adopted = 9, Rejected = 1 }, new VerdictRow("b") { Partial = 2, Rejected = 8, Deferred = 50 }]);

        Assert.Equal((9 + 2 * Verdicts.PartialWeight) / 20, rate!.Value, 3);
        Assert.Null(VerdictStats.Rate([]));
    }

    [Theory]
    [InlineData("dashboard.css", "--bg:")] // 말풍선 · 모드 편집기가 읽는 이름
    [InlineData("dashboard.js", "data-drawer")]
    public void Shared_look_files_are_served(string name, string part)
    {
        using var stream = LibFiles.Open(name)!.Value.Content;
        Assert.Contains(part, new StreamReader(stream).ReadToEnd());
    }
}
