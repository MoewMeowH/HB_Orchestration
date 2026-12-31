using System.Text.Json.Nodes;
using HB.Orchestration.Agents;

namespace HB.Orchestration.Tests;

/// <summary>--config-follow: 원본에서 바뀐 값 가운데 이 PC에서 고치지 않은 것만 사용 중 appsettings.json에 넣고, 기준을 옮긴다.</summary>
public sealed class ConfigFollowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hb-config-follow-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string At(string folder) => Path.Combine(_root, folder, "appsettings.json");

    /// <summary>마지막으로 맞춘 때의 원본. "baseline"은 publish에서 확인한 때의 원본이다.</summary>
    private const string Followed = @"baseline\followed";

    private void Write(string folder, string json)
    {
        Directory.CreateDirectory(Path.Combine(_root, folder));
        File.WriteAllText(At(folder), json);
    }

    private (int Code, string[] Lines) Follow()
    {
        var output = new StringWriter();
        var code = ConfigFollow.Run([ConfigFollow.Flag, .. new[] { "src", "publish", "baseline" }.Select(f => Path.Combine(_root, f))], output, output);
        return (code, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Agents(string agents, string rest = "") => $$"""{ "Orchestration": { "Agents": [ {{agents}} ]{{rest}} } }""";

    private static void SameJson(string expected, string path) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(File.ReadAllText(path))), File.ReadAllText(path));

    [Fact]
    public void TakesOnlyWhatThisPcDidNotChange()
    {
        Write(Followed, Agents("""{ "Name": "a", "Effort": "medium", "Tries": 1, "Model": "m1", "Note": "옛 설명" }""", """, "PromptsPath": "", "Free": [ "x" ]"""));
        Write("src", Agents("""{ "Name": "a", "Effort": "high", "Tries": 1, "Model": "m2", "Note": "새 설명", "Schema": true }, { "Name": "b", "Model": "새 모델" }""",
            """, "PromptsPath": "", "Free": [ "x", "y" ]"""));
        // 이 PC: 모델 · 경로를 고쳤고, 원본에 없는 에이전트와 폴더가 있다
        Write("publish", Agents("""{ "Name": "a", "Effort": "medium", "Tries": 1, "Model": "내 모델", "Note": "옛 설명" }, { "Name": "mine" }""",
            """, "PromptsPath": "D:/내 것", "Free": [ "x" ], "Roots": { "r": "D:/r" }"""));

        var (code, lines) = Follow();

        Assert.Equal(0, code);
        SameJson(Agents("""{ "Name": "a", "Effort": "high", "Tries": 1, "Model": "내 모델", "Note": "새 설명", "Schema": true }, { "Name": "mine" }, { "Name": "b", "Model": "새 모델" }""",
            """, "PromptsPath": "D:/내 것", "Free": [ "x", "y" ], "Roots": { "r": "D:/r" }"""), At("publish"));
        Assert.Equal(
        [
            "[맞춤] a의 Effort (사용 중 medium → 원본 high)",
            "[남김] a의 Model (사용 중 내 모델 → 원본 m2)",
            "[맞춤] a의 Schema (새로 생김)",
            "[맞춤] 에이전트 b (새로 생김)",
            "[맞춤] Orchestration.Free (내용 다름)",
        ], lines);
        Assert.Contains("새 모델", File.ReadAllText(At("publish"))); // 한글을 \u로 바꾸지 않는다
        foreach (var folder in (string[])["baseline", Followed]) Assert.Equal(File.ReadAllBytes(At("src")), File.ReadAllBytes(At(folder)));
        Assert.Equal(["appsettings.json"], Directory.GetFiles(Path.Combine(_root, "publish")).Select(Path.GetFileName)); // 임시 파일이 남지 않는다
    }

    [Fact]
    public void DoesNotTakeBackWhatThisPcChangesLater()
    {
        Write("baseline", """{ "Effort": "medium" }""");
        Write("src", """{ "Effort": "high" }""");
        Write("publish", """{ "Effort": "medium" }""");
        Assert.Equal(["[맞춤] Effort (사용 중 medium → 원본 high)"], Follow().Lines);

        Write("publish", """{ "Effort": "medium" }"""); // 맞춘 뒤 일부러 되돌렸다
        var before = File.ReadAllBytes(At("publish"));
        var (code, lines) = Follow();
        Assert.Equal(0, code);
        Assert.Empty(lines);
        Assert.Equal(before, File.ReadAllBytes(At("publish"))); // 넣을 것이 없으면 다시 쓰지도 않는다
    }

    /// <summary>맞춘 때 있던 것이 사용 중에 없으면 이 PC에서 지운 것이다 (대시보드에서 추론 강도를 비우면 칸이 없어진다).</summary>
    [Fact]
    public void DoesNotBringBackWhatThisPcRemoved()
    {
        const string Old = """{ "Orchestration": { "Agents": [ { "Name": "a", "Effort": "high", "Tries": 1 }, { "Name": "b", "Model": "m1" }, { "Name": "c" } ] } }""";
        Write(Followed, Old);
        Write("baseline", "{ }"); // 맞춘 적이 있으면 이쪽은 보지 않는다
        Write("src", Old.Replace("m1", "m2").Replace("\"Tries\": 1", "\"Tries\": 2"));
        Write("publish", Agents("""{ "Name": "a", "Tries": 1 }"""));

        var (code, lines) = Follow();

        Assert.Equal(0, code);
        Assert.Equal(["[맞춤] a의 Tries (사용 중 1 → 원본 2)", "[남김] 에이전트 b (이 PC에서 지움)"], lines); // 원본이 그대로인 것은 알리지 않는다
        SameJson(Agents("""{ "Name": "a", "Tries": 2 }"""), At("publish"));
    }

    /// <summary>아직 맞춘 적이 없으면 기준은 확인만 한 것이라, 다른 값을 모두 한 번 알리고 없는 것은 넣는다.</summary>
    [Fact]
    public void FirstTime_TellsEveryDifference()
    {
        Write("baseline", """{ "X": 2, "Y": 1, "New": 1 }""");
        Write("src", """{ "X": 2, "Y": 2, "New": 1 }""");
        Write("publish", """{ "X": 1, "Y": 1 }""");

        Assert.Equal(["[맞춤] Y (사용 중 1 → 원본 2)", "[맞춤] New (새로 생김)", "[남김] X (사용 중 1 → 원본 2)"], Follow().Lines);
        SameJson("""{ "X": 1, "Y": 2, "New": 1 }""", At("publish"));
        Assert.Empty(Follow().Lines);
    }

    [Fact]
    public void TakesAValueOfAnotherKind_WhenThisPcDidNotChangeIt()
    {
        Write(Followed, """{ "A": null, "B": 1, "c": [ 1 ], "D": "x" }""");
        Write("src", """{ "A": "x", "B": "1", "C": { "k": 1 }, "D": "x" }""");
        Write("publish", """{ "A": null, "B": 2, "c": [ 1 ], "D": null }""");

        Assert.Equal(["[맞춤] A (원본 string, 사용 중 null)", "[남김] B (원본 string, 사용 중 number)", "[맞춤] C (원본 object, 사용 중 array)"], Follow().Lines);
        SameJson("""{ "A": "x", "B": 2, "c": { "k": 1 }, "D": null }""", At("publish"));
    }

    /// <summary>대시보드가 저장하는 중이면 끝난 뒤에 읽는다 — 먼저 읽어 두면 그 저장을 옛 글로 덮는다.</summary>
    [Fact]
    public async Task WaitsForASaveInProgress()
    {
        Write(Followed, """{ "X": 1, "Y": 1 }""");
        Write("src", """{ "X": 2, "Y": 1 }""");
        Write("publish", """{ "X": 1, "Y": 1 }""");
        Task<(int Code, string[])>? follow = null;
        ConfigSaveLock.Run(() =>
        {
            follow = Task.Run(Follow);
            Assert.False(follow.Wait(300));
            Write("publish", """{ "X": 1, "Y": 9 }""");
            return 0;
        }, () => throw new InvalidOperationException("잠금을 얻지 못함"));
        Assert.Equal(0, (await follow!).Code);
        SameJson("""{ "X": 2, "Y": 9 }""", At("publish"));
    }

    [Fact]
    public void WithoutBaseline_OnlyAddsNewOnes()
    {
        Write("src", """{ "X": 2, "New": 1 }""");
        Write("publish", """{ "X": 1 }""");

        var (code, lines) = Follow();

        Assert.Equal(0, code);
        Assert.Equal(["[남김] X (사용 중 1 → 원본 2)", "[맞춤] New (새로 생김)"], lines);
        SameJson("""{ "X": 1, "New": 1 }""", At("publish"));
        Assert.True(File.Exists(At("baseline")));
    }

    [Fact]
    public void WhatItCannotCompare_StaysAndKeepsTheBaseline()
    {
        const string Old = """{ "X": 1, "Agents": [ { "Name": "a", "Tries": 1 } ] }""";
        Write("baseline", Old);
        Write("src", """{ "X": 2, "Agents": [ { "Name": "a", "Tries": 2 } ] }""");
        Write("publish", """{ "X": 1, "Agents": [ { "Name": "a", "Tries": 1 }, { "Name": "A" } ] }""");

        var (code, lines) = Follow();

        Assert.Equal(1, code);
        Assert.Equal(["[맞춤] X (사용 중 1 → 원본 2)", "[남김] Agents (원본은 Name 배열인데 사용 중은 Name으로 짝지을 수 없음)"], lines);
        Assert.Equal(Old, File.ReadAllText(At("baseline"))); // 다음에 다시 본다
        Assert.False(File.Exists(At(Followed)));
    }

    [Theory]
    [InlineData("""{ "X": """)]
    [InlineData(null)]
    public void Unreadable_ChangesNothing(string? live)
    {
        Write("baseline", """{ "X": 1 }""");
        Write("src", """{ "X": 2 }""");
        if (live is not null) Write("publish", live);

        var (code, lines) = Follow();

        Assert.Equal(1, code);
        Assert.StartsWith("[경고] appsettings.json: 맞추지 못했습니다", Assert.Single(lines));
        Assert.Equal(live, live is null ? null : File.ReadAllText(At("publish")));
        Assert.Equal("""{ "X": 1 }""", File.ReadAllText(At("baseline")));
    }

    [Fact]
    public void Usage_ExitCode2() => Assert.Equal(2, ConfigFollow.Run([ConfigFollow.Flag, "a", "b"], new StringWriter(), new StringWriter()));
}
