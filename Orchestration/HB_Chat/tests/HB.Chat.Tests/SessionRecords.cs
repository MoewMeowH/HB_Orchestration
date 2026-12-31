using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HB.Orchestration.Records;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>앱 밖에서 연 Claude 세션의 기록 만들기.</summary>
internal static class SessionRecords
{
    public static string Id(int n) => $"00000000-0000-0000-0000-{n:000000000000}";

    public static string FileOf(ChatApp app, string id) => Path.Combine(app.Dir, "projects", "F--outside", id + ".jsonl");

    /// <summary>첫 줄에 세션 ID · 폴더 · 판을 적은 기록. at은 마지막으로 쓴 때.</summary>
    public static string Write(ChatApp app, string id, string cwd, DateTime at, params string[] lines)
    {
        var file = FileOf(app, id);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var first = JsonNode.Parse(lines[0])!.AsObject();
        (first["sessionId"], first["cwd"], first["version"]) = (id, cwd, "2.1.400");
        File.WriteAllText(file, string.Concat(lines.Skip(1).Prepend(first.ToJsonString()).Select(l => l + "\n")), new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(file, at);
        return file;
    }

    public static string Guides(int second, params (string Path, string Content)[] files) => JsonSerializer.Serialize(new
    {
        type = "attachment", timestamp = ChatApp.Base.AddSeconds(second).ToString("O"),
        attachment = new { type = "instructions", files = files.Select(f => new { path = f.Path, type = "Project", content = f.Content }) },
    });

    /// <summary>검토형 서브에이전트가 넘긴 결과 하나.</summary>
    public static void Handback(ChatApp app, string session, string agentId, string type, string about, string text, DateTimeOffset at)
    {
        var folder = Directory.CreateDirectory(Path.Combine(app.Dir, "projects", "F--outside", session, "subagents")).FullName;
        File.WriteAllText(Path.Combine(folder, $"agent-{agentId}.meta.json"), JsonSerializer.Serialize(new { agentType = type, description = about, finished = true }));
        File.WriteAllText(Path.Combine(folder, $"agent-{agentId}.jsonl"), JsonSerializer.Serialize(new
        {
            type = "assistant", sessionId = session, agentId, cwd = @"F:\outside\subagent_in\r1", timestamp = at.ToString("O"),
            message = new { role = "assistant", content = new object[] { new { type = "tool_use", id = "h1", name = "SubagentHandback", input = new { message = text } } } },
        }) + "\n");
    }

    /// <summary>모든 기록을 읽을 때까지.</summary>
    public static async Task ReadAllAsync(ChatApp app)
    {
        var (scan, log) = (app.Services.GetRequiredService<SessionScan>(), app.Services.GetRequiredService<CallLogCache>());
        for (var i = 0; i < 400; i++)
        {
            var look = scan.See(log.All);
            if (look.Unread == 0) return;
            scan.ReadRest(look, []);
            await Task.Delay(25);
        }
        throw new TimeoutException("세션 기록을 다 읽지 못함");
    }
}
