using HB.Orchestration.Agents.Work;
using HB.Orchestration.Shared;

namespace HB.Orchestration.Tests;

/// <summary>떠 있는 HB_Chat과 서버는 판이 다를 수 있다 → 약속한 값 자체를 고정한다.</summary>
public sealed class ChatContractTests
{
    [Fact]
    public void Names_shared_with_running_apps_do_not_change()
    {
        Assert.Equal(["HB_AGY_RELAY_SETTINGS", "HB_AGY_WORKDIR", "HB_AGY_HOME", "HB_AGY_EXE", "HB_AGY_STATE", "HB_AGY_SCHEME"],
            new[] { ChatContract.AgySettings, ChatContract.AgyWorkDir, ChatContract.AgyHome, ChatContract.AgyExe, ChatContract.AgyState, ChatContract.AgyScheme });
        Assert.Equal(["HB_WORK_ROOT", "HB_WORK_ROOM_ID", "HB_WORK_APPROVALS"],
            new[] { ChatContract.WorkRoot, ChatContract.WorkRoomId, ChatContract.WorkApprovals });
        Assert.Equal(["list_modes", "run_mode", "save_result", "record_verdicts", "work_revert", "server_info"],
            new[] { ChatContract.ListModes, ChatContract.RunMode, ChatContract.SaveResult, ChatContract.RecordVerdicts, ChatContract.WorkRevert, ChatContract.ServerInfo });
        Assert.Equal(Path.Combine("d", "r1.json"), ChatContract.WorkApprovalPath("d", "r1"));
    }

    /// <summary>앱이 적은 카나리 결과는 켜져 있고 같은 방식 · 같은 실행 파일로 통과했을 때만 판을 준다. 못 읽으면 통과가 아니다.</summary>
    [Fact]
    public void Verified_agy_version_only_when_same_scheme_and_exe()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("agystate_").FullName, "agy.json");
        string? Read() => ChatContract.VerifiedAgyVersion(path, "s1", @"C:\agy\agy.exe");
        const string Passed = """{"enabled":true,"telemetryOffAt":"2026-12-01T00:00:00+09:00","verifiedVersion":"1.6.5","verifiedScheme":"s1","verifiedExe":"c:\\AGY\\agy.exe","lastCanary":"x"}""";

        Assert.Null(Read()); // 파일이 없음
        File.WriteAllText(path, Passed);
        Assert.Equal("1.6.5", Read());
        foreach (var (old, now) in new[] { ("true", "false"), ("\"2026-12-01T00:00:00+09:00\"", "null"), ("\"1.6.5\"", "null"), ("s1", "s0"), ("agy.exe", "agy2.exe"), ("{", "") })
        {
            File.WriteAllText(path, Passed.Replace(old, now));
            Assert.Null(Read());
        }
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    [Fact]
    public void Work_host_needs_all_three_values()
    {
        var env = new Dictionary<string, string> { ["HB_WORK_ROOT"] = "root", ["HB_WORK_ROOM_ID"] = "r1", ["HB_WORK_APPROVALS"] = "a" };

        Assert.Equal(new WorkHost("root", "r1", "a"), WorkHost.Read(env.GetValueOrDefault));
        env.Remove("HB_WORK_ROOM_ID");
        Assert.Null(WorkHost.Read(env.GetValueOrDefault));
    }
}
