using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HB.Chat;

/// <summary>
/// RND 사이클 (<see cref="Room.RndOn"/>): 사용자가 없어도 한 주제를 이어 가게, 켠 방의 <see cref="Modes"/> 요청만 카드 없이 허용한다.
/// 나머지는 자동 압축을 늦추고(<see cref="ContextUse.Window"/>), 한도에 끊긴 답을 풀리면 잇게 예약하고(<see cref="RoomHub.NextCut"/>), 멈추는 조건을 방 규칙에 넣는 것(<see cref="RoomRules"/>)이다.
/// 실수로 끝없이 도는 것을 막는 장치이지 보안 경계는 아니다 — 앱 단계 방은 원래 명령을 자유롭게 돌린다.
/// </summary>
public static partial class RndCycle
{
    /// <summary>카드 없이 허용하는 모드: 한 바퀴의 점검 · 조건서를 고정하기 전의 점검.</summary>
    public static readonly IReadOnlyList<string> Modes = ["rnd_main", "rnd_check"];

    /// <summary>모든 방 · 두 모드를 합쳐 하루에 카드 없이 허용하는 수.</summary>
    public const int MaxPerDay = 20;

    /// <summary>Claude 5시간 · 7일 한도를 이만큼 썼으면 부르지 않는다 (%). <see cref="LimitWait"/> 안에 풀리면 기다렸다 부르고, 아니면 카드로 묻는다.</summary>
    public const double LimitPercent = 90;

    /// <summary>한도가 이 안에 풀리면 사용자 없이 기다린다 — 5시간 한도는 늘, 7일 한도는 끝 무렵에만. 카드는 기다리다 사라져 사이클이 끝난다.</summary>
    public static readonly TimeSpan LimitWait = TimeSpan.FromHours(5);

    /// <summary>한도에 끊긴 답을 사용자 없이 잇달아 잇는 수. 넘으면 끊긴 채로 둔다.</summary>
    public const int MaxResumes = 3;

    /// <summary>켠 방의 자동 압축 창 (토큰). 앞 바퀴의 결과를 더 오래 기억하게 기본 설정보다 넓다.</summary>
    public const int AutoCompactWindow = 400_000;

    /// <summary>카드 없이 허용하는 run_mode 인자. 그 밖(에이전트 교체 · 강도 · 그림 · 재질문 · 종류 …)이 값을 가지면 카드.</summary>
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal) { "mode", "input", "context", "files", "reason", "ownReview" };

    /// <summary>이 요청을 카드로 물어야 하는 까닭 (횟수 · 한도는 따로). 없으면 null.</summary>
    public static string? WhyCard(ModeCard card, ModeList list, string inputJson) =>
        list.Error is not null ? "모드 목록을 읽지 못함"
        // 작업 폴더의 모드 파일은 방이 고칠 수 있어, 같은 이름으로 다른 일을 시킬 수 있다
        : !list.ServerDefault ? $"서버의 기본 모드 파일이 아님 ({ModeCatalog.ProjectFileName}이나 따로 지정한 파일)"
        : card.Error is not null ? $"서버의 모드 파일에 {card.Mode} 모드가 없음 (트레이 메뉴 \"새 판 받고 다시 켜기\"나 HB_Orchestration.bat modes로 새 모드 파일을 넣어야 해요)"
        : JsonNode.Parse(inputJson) is JsonObject input && input.FirstOrDefault(p => !Plain.Contains(p.Key) && !Empty(p.Value)) is { Key: { } extra } ? $"인자 {extra}가 있음"
        : card.Files.FirstOrDefault(f => SecretName().IsMatch(f)) is { } secret ? $"비밀이 들었을 수 있는 파일이 붙음 ({secret})"
        : null;

    private static bool Empty(JsonNode? value) => value is null or JsonArray { Count: 0 } || value.GetValueKind() == JsonValueKind.False;

    /// <summary>비밀이 들었을 법한 파일 이름: 점으로 시작하는 파일 · 폴더, SSH 키, token · secret · password가 든 설정 파일. 카드가 없으면 붙인 파일을 볼 사람이 없다.</summary>
    [GeneratedRegex(@"(?:^|[/\\])(?:\.[^./\\]|id_(?:rsa|dsa|ecdsa|ed25519)|[^/\\]*(?:token|secret|password)[^/\\]*\.(?:json|ya?ml|toml|ini|xml|txt)(?::|$))", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();
}

/// <summary>오늘 카드 없이 허용한 수 — 데이터 폴더의 파일 하나(rnd.json · project.json). 앱을 다시 켜도 이어 세고, 날이 바뀌면 0부터.</summary>
public static class DailyCalls
{
    private sealed record Calls(string Day, int Count);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Lock Gate = new();

    /// <summary>하나를 센다. 셀 수 없으면(다 씀 · 못 읽음 · 못 씀) 까닭, 세었으면 null.</summary>
    public static string? Take(string path, int max, DateTimeOffset now)
    {
        lock (Gate)
        {
            var file = new JsonFile<Calls>(path, Json);
            var read = file.Read();
            if (read.State is not (JsonState.Ok or JsonState.Missing)) return file.Refusal(read.Error);
            var day = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var used = read.Value is { } last && last.Day == day ? last.Count : 0;
            return used >= max ? $"오늘 {max}번을 다 씀" : file.TryWrite(new Calls(day, used + 1));
        }
    }
}
