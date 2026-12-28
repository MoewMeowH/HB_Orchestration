using Microsoft.Extensions.Options;

namespace HB.Chat;

/// <summary>지휘자 표정 상태 (시안 B에서 가져옴). 실행 중 단계 · 끝난 턴 · 쉼.</summary>
public enum Face
{
    Idle,
    Thinking,
    Writing,
    Tool,
    Approval,
    /// <summary>질문 카드가 답을 기다림 (3차 a).</summary>
    Question,
    Done,
    Failed,
    Stopped,
    Sleep,
}

/// <summary>
/// 표정 → 그림 주소. 사용자가 고른 스티커 태그(설정 화면 · 설정 Chat:Expressions의 상태 이름 → 태그)가 먼저이고, 고르지 않았으면 팩의 얼굴 그림, 그것도 없으면 기본 태그의 스티커
/// (사용자 결정 2026-10-28 "추천대로": 쉼 대기 · 생각 중 생각 · 답 쓰는 중 설명 · 도구 검색 · 승인 요청 · 끝남 긍정 · 실패 당황 · 중지 미안 · 오래 쉼 잠).
/// 그림이 없는 태그면 Url이 null — 화면은 글자 아바타 + 상태 글로 보인다.
/// </summary>
public sealed class FaceCatalog(StickerPacks packs, IOptions<ChatOptions> options, ProfileStore profiles)
{
    private static readonly Dictionary<Face, string> DefaultTags = new()
    {
        [Face.Idle] = "대기", [Face.Thinking] = "생각", [Face.Writing] = "설명", [Face.Tool] = "검색", [Face.Approval] = "요청", [Face.Question] = "질문",
        [Face.Done] = "긍정", [Face.Failed] = "당황", [Face.Stopped] = "미안", [Face.Sleep] = "잠",
    };

    public static string Label(Face face) => face switch
    {
        Face.Idle => "쉬는 중",
        Face.Thinking => "생각 중…",
        Face.Writing => "답 쓰는 중…",
        Face.Tool => "도구 실행 중",
        Face.Approval => "승인 기다림",
        Face.Question => "답 기다림",
        Face.Done => "끝남",
        Face.Failed => "실패",
        Face.Stopped => "중지됨",
        Face.Sleep => "오래 쉼",
        _ => face.ToString(),
    };

    /// <summary>표정 → 태그: 설정 화면 프로필(3차 e) → 설정 파일 Chat:Expressions → 기본값.</summary>
    public string Tag(Face face) =>
        profiles.FaceTag(face) ?? SetTag(face) ?? DefaultTags[face];

    private string? SetTag(Face face) =>
        options.Value.Expressions.TryGetValue(face.ToString(), out var tag) && !string.IsNullOrWhiteSpace(tag) ? tag.Trim() : null;

    /// <summary>설정 화면에서 고르지 않았을 때 보일 그림의 이름 (설정 화면이 "기본 (…)"으로 보인다).</summary>
    public string DefaultName(Face face, string? pack) =>
        SetTag(face) ?? (packs.FaceUrl(pack, face) is null ? DefaultTags[face] : "얼굴");

    /// <summary>작은 얼굴(방 머리 · 방 목록 · 설정)의 그림 주소. pack이 null이면 기본 팩. 그림이 없으면 null.</summary>
    public string? Url(Face face, string? pack = null) =>
        (profiles.FaceTag(face) ?? SetTag(face)) is null && packs.FaceUrl(pack, face) is { } drawn ? drawn : StickerUrl(face, pack);

    /// <summary>
    /// 그 표정의 스티커 주소 — 바탕이 투명해 바탕화면 펫이 쓴다 (기본 /sticker/, 팩이면 /sticker-pack/{팩}/, 4차 D2). 스티커 그림이 없으면 지휘자 프로필 그림(3차 e),
    /// 그것도 없으면 null.
    /// </summary>
    public string? StickerUrl(Face face, string? pack = null)
    {
        var catalog = packs.For(pack);
        return catalog.FileFor(Tag(face)) is not null ? catalog.Options.UrlBase + Uri.EscapeDataString(Tag(face))
            : profiles.Get(ProfileStore.Conductor).Image is { } image && profiles.ImagePath(image) is not null ? "/profile-image/" + image
            : null;
    }

    /// <summary>고를 수 있는 스티커 태그 (설정 화면 · 저장 검사).</summary>
    public IReadOnlyList<string> KnownTags
    {
        get
        {
            var o = packs.For(null).Options;
            return [.. o.Files.Keys.Concat(o.Aliases.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
    }
}
