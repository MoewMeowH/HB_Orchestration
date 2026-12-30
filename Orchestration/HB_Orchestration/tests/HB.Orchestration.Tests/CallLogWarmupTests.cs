using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HB.Orchestration.Tests;

/// <summary>화면을 열지 않아도 새 호출 기록이 캐시에 들어온다.</summary>
public sealed class CallLogWarmupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hb-call-warmup-").FullName;
    private string Log => Path.Combine(_dir, "calls.jsonl");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<bool> Until(Func<bool> done)
    {
        for (var i = 0; i < 150 && !done(); i++) await Task.Delay(100);
        return done();
    }

    private static CallRecord Call(string id, int minutesAgo, string prompt = "p") => new()
    {
        Id = id, Timestamp = DateTimeOffset.Now.AddMinutes(-minutesAgo), Tool = "review", Model = "m", Prompt = prompt, Success = true, RunId = "aaaaaaaaaa",
    };

    [Fact]
    public async Task Appended_calls_join_the_ones_already_read_newest_first()
    {
        var cache = new CallLogCache(Options.Create(new RecordReadOptions { LogPath = Log }), NullLogger<CallLogCache>.Instance);
        Assert.Empty(cache.All);
        await CallLog.AppendAsync(Call("a", 30), Log);
        await CallLog.AppendAsync(Call("b", 10), Log);
        var before = cache.All;
        Assert.Equal(["b", "a"], before.Select(c => c.Id));

        File.AppendAllText(Log, "{\"id\":\"cut"); // 쓰다 끊긴 줄
        Assert.Equal(["b", "a"], cache.All.Select(c => c.Id));
        await CallLog.AppendAsync(Call("late", 20), Log); // 늦게 붙어도 시각 자리에
        Assert.Equal(["b", "late", "a"], cache.All.Select(c => c.Id));
        Assert.Same(before[0], cache.All[0]); // 이미 읽은 줄은 다시 읽지 않는다
        Assert.Equal(2, before.Count); // 먼저 받아 간 목록은 그대로
    }

    [Theory]
    [InlineData("p")] // 짧아짐 (압축)
    [InlineData("긴 프롬프트로 바뀌어 전보다 길어진 파일 — 긴 프롬프트로 바뀌어 전보다 길어진 파일 — 긴 프롬프트로 바뀌어 전보다 길어진 파일")] // 길어짐 (백업 되돌리기)
    public async Task A_rewritten_file_is_read_from_the_start(string prompt)
    {
        var cache = new CallLogCache(Options.Create(new RecordReadOptions { LogPath = Log }), NullLogger<CallLogCache>.Instance);
        await CallLog.AppendAsync(Call("a", 30, "프롬프트 1"), Log);
        await CallLog.AppendAsync(Call("b", 20, "프롬프트 2"), Log);
        Assert.Equal(2, cache.All.Count);

        File.Delete(Log);
        await CallLog.AppendAsync(Call("c", 10, prompt + prompt + prompt + prompt), Log);
        if (prompt.Length > 1) await CallLog.AppendAsync(Call("d", 5, prompt + prompt), Log);
        Assert.Equal(prompt.Length > 1 ? ["d", "c"] : ["c"], cache.All.Select(c => c.Id));
    }

    /// <summary>길이도 줄 자리도 그대로인데 글만 바뀐 파일.</summary>
    [Fact]
    public async Task A_file_replaced_by_one_of_the_same_length_is_read_from_the_start()
    {
        var cache = new CallLogCache(Options.Create(new RecordReadOptions { LogPath = Log }), NullLogger<CallLogCache>.Instance);
        await CallLog.AppendAsync(Call("a", 30), Log);
        await CallLog.AppendAsync(Call("b", 20), Log);
        Assert.Equal(["b", "a"], cache.All.Select(c => c.Id));

        var length = new FileInfo(Log).Length;
        File.WriteAllText(Log, File.ReadAllText(Log).Replace("\"id\":\"a\"", "\"id\":\"c\"").Replace("\"id\":\"b\"", "\"id\":\"d\""));
        File.SetLastWriteTimeUtc(Log, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(length, new FileInfo(Log).Length);
        Assert.Equal(["d", "c"], cache.All.Select(c => c.Id));
    }

    [Fact]
    public async Task New_calls_are_read_before_a_page_asks()
    {
        var cache = new CallLogCache(Options.Create(new RecordReadOptions { LogPath = Log }), NullLogger<CallLogCache>.Instance);
        using var warmup = new CallLogWarmup(cache, NullLogger<CallLogWarmup>.Instance);
        File.WriteAllText(Log, "");
        Assert.True(cache.IsStale);

        await warmup.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await Until(() => !cache.IsStale));
            await CallLog.AppendAsync(new CallRecord
            {
                Id = "a", Timestamp = DateTimeOffset.Now, Tool = "review", Model = "m", Prompt = "p", Success = true, RunId = "aaaaaaaaaa",
            }, Log);
            Assert.True(cache.IsStale);
            Assert.True(await Until(() => !cache.IsStale));
            Assert.Equal("aaaaaaaaaa", Assert.Single(cache.All).RunId);
        }
        finally
        {
            await warmup.StopAsync(CancellationToken.None);
        }
    }
}
