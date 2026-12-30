using System.Text.Json;

namespace HB.Orchestration.Shared;

/// <summary>
/// HB_Chat 앱과 MCP 서버(hb-orchestration) 사이의 약속: 앱이 서버 환경에 넣는 변수 이름, 승인 파일 자리, 도구 이름.
/// 서로 다른 프로세스라 값이 어긋나도 빌드로 드러나지 않는다 — 두 쪽 모두 여기 이름을 쓴다.
/// </summary>
public static class ChatContract
{
    /// <summary>agy를 켠 방에만 넣는 값: agy --settings 파일 · 작업 폴더 · 전용 폴더(--gemini_dir) · 지금 찾은 실행 파일 · 카나리 결과를 적은 파일(agy.json) · 앱이 막는 방식 이름.
    /// 카나리를 통과한 판은 값으로 넘기지 않는다 (HB_AGY_VERSION이었다) — 실행이 도는 사이 카나리를 새로 통과해도 옛 값이 남으므로, 서버가 부를 때마다 <see cref="VerifiedAgyVersion"/>으로 읽는다.
    /// 설정 파일 이름은 HB_AGY_SETTINGS였다 — 전용 폴더를 모르는 옛 서버가 새 앱의 값으로 agy를 평소 폴더(~/.gemini)로 띄우지 않고 거절하게 바꿨다.</summary>
    public const string AgyPrefix = "HB_AGY_", AgySettings = AgyPrefix + "RELAY_SETTINGS", AgyWorkDir = AgyPrefix + "WORKDIR",
        AgyHome = AgyPrefix + "HOME", AgyExe = AgyPrefix + "EXE", AgyState = AgyPrefix + "STATE", AgyScheme = AgyPrefix + "SCHEME";

    /// <summary>작업 모드를 쓸 수 있는 방에만 넣는 값: 방 작업 폴더 · 방 id · 승인 파일 폴더.</summary>
    public const string WorkPrefix = "HB_WORK_", WorkRoot = WorkPrefix + "ROOT", WorkRoomId = WorkPrefix + "ROOM_ID",
        WorkApprovals = WorkPrefix + "APPROVALS";

    /// <summary>MCP 도구 이름.</summary>
    public const string ListModes = "list_modes", RunMode = "run_mode", SaveResult = "save_result", RecordVerdicts = "record_verdicts",
        WorkRevert = "work_revert", ServerInfo = "server_info";

    /// <summary>작업 모드 승인 파일. 앱이 카드 허가 뒤 쓰고 서버가 읽자마자 지운다.</summary>
    public static string WorkApprovalPath(string approvalsDir, string roomId) => Path.Combine(approvalsDir, roomId + ".json");

    /// <summary>
    /// 앱이 적은 카나리 결과(agy.json)에서 이 실행 파일 · 이 막는 방식으로 통과한 agy 판. 꺼져 있거나, 통과한 기록이 없거나, 파일을 읽지 못하면 null (부르지 않는다).
    /// 칸 이름은 HB_Chat AgyRelay.State와 같다.
    /// </summary>
    public static string? VerifiedAgyVersion(string statePath, string scheme, string exe)
    {
        try
        {
            using var file = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var state = JsonSerializer.Deserialize<AgyChecked>(file, JsonSerializerOptions.Web);
            return state is { Enabled: true, TelemetryOffAt: not null } && state.VerifiedScheme == scheme && string.Equals(state.VerifiedExe, exe, StringComparison.OrdinalIgnoreCase)
                ? state.VerifiedVersion : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private sealed record AgyChecked(bool Enabled, DateTimeOffset? TelemetryOffAt, string? VerifiedVersion, string? VerifiedScheme, string? VerifiedExe);
}
