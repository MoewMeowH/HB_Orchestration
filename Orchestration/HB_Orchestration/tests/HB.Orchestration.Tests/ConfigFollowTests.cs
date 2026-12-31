using System.Text.Json.Nodes;
using HB.Orchestration.Agents;

namespace HB.Orchestration.Tests;

/// <summary>--config-follow: 원본에서 바뀐 값 가운데 이 PC에서 고치지 않은 것만 사용 중 appsettings.json에 넣고, 기준을 옮긴다.</summary>
public sealed class ConfigFollowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hb-config-follow-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string At(string folder) => Path.Combine(_root, folder, "appsettings.json");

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
        Write("baseline", Agents("""{ "Name": "a", "Effort": "medium", "Tries": 1, "Model": "m1", "Note": "옛 설명" }""", """, "PromptsPath": "", "Free": [ "x" ]"""));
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
        Assert.Equal(File.ReadAllBytes(At("src")), File.ReadAllBytes(At("baseline")));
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
