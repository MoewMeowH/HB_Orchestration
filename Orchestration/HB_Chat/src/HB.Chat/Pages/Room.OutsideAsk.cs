using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>고를 수 있는 Codex 모델. Efforts가 비면 강도를 고르지 않는다.</summary>
public sealed record OutsideModelJson(string Slug, string Name, IReadOnlyList<string> Efforts);

/// <summary>묻는 칸에 보일 것. CodexOff · GeminiOff는 지금 물을 수 없는 까닭, CodexPersonal은 Codex에 개인 지침도 같이 나가는지, Reads는 두 AI가 작업 폴더의 파일을 읽을 수 있는지, Going은 이어 물을 대화가 있는 AI.</summary>
public sealed record OutsideChoicesJson(IReadOnlyList<OutsideModelJson> Codex, string? CodexOff, bool CodexPersonal, bool Reads, string? GeminiOff, IReadOnlyList<string> Going, int MaxQuotes, int MaxChars);

/// <summary>agy가 쓸 수 있는 Gemini 모델. Error는 목록을 받지 못한 까닭.</summary>
public sealed record OutsideGeminiJson(IReadOnlyList<GeminiModel> Models, string? Error);

/// <summary>Gemini에 물으려면 돌려야 하는 카나리. Needed는 지금 돌리면 풀리는지, Text는 앱을 켠 뒤 돌린 마지막 것의 결과, Leaked는 전에 막은 것이 풀린 판이면 그 판.</summary>
public sealed record CanaryJson(bool Needed, bool Going, bool Passed, string? Text, string? Leaked);

/// <summary>밖에 물어보기 (<see cref="OutsideAsks"/>). 답은 outside-ask 알림으로 온다.</summary>
public sealed partial class RoomModel
{
    /// <summary>밖에 물은 것의 자리.</summary>
    public OutsidePlacement OutsidePlaces => _outside ??= OutsidePlacement.Place(Transcript?.Entries ?? [], hub.OutsideAsks.All(Room.Id));
    private OutsidePlacement? _outside;

    public IActionResult OnGetOutsideChoices(string id)
    {
        Response.Headers.CacheControl = "no-store";
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return Json(new OutsideChoicesJson([.. CodexModels.Available().Select(m => new OutsideModelJson(m.Slug, m.Name, m.Efforts))],
            hub.WhyNoOutsideCodex(id), OutsideCodex.SendsPersonal(options.Value.CodexHomeDir()), hub.OutsideReads(id) is not null, hub.WhyNoOutsideGemini(id), hub.OutsideAsks.Going(id), OutsideAsks.MaxQuotes, OutsideAsks.MaxChars));
    }

    /// <summary>agy에 목록을 묻는다 — 처음 한 번은 몇 초 걸려 묻는 칸을 연 뒤 따로 받는다.</summary>
    public async Task<IActionResult> OnGetOutsideGemini(string id, [FromServices] AgyRelay agy)
    {
        Response.Headers.CacheControl = "no-store";
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return NotFound();
        if (!hub.CanAskOutside(room)) return BadRequest("이 작업 폴더에서는 밖에 물어보기를 켜지 않았어요.");
        var (models, error) = await agy.AskModelsAsync(HttpContext.RequestAborted);
        return Json(new OutsideGeminiJson(models, error));
    }

    public async Task<IActionResult> OnGetCanaryJson(string id, [FromServices] AgyRelay agy)
    {
        Response.Headers.CacheControl = "no-store";
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        var needed = hub.NeedsCanary(id);
        return Json(new CanaryJson(needed, agy.CanaryGoing, agy.LastResult?.Passed == true, agy.LastResult?.Text, needed ? await agy.LeakedVersionAsync() : null));
    }

    /// <summary>카나리를 뒤에서 돌린다 — 폰에서는 설정 화면을 열 수 없어 못 쓴다는 글이 뜬 자리에서 바로 돌린다.</summary>
    public IActionResult OnPostCanary(string id, [FromServices] AgyRelay agy, [FromServices] IHostApplicationLifetime app)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return agy.StartCanary(app.ApplicationStopping) is { } error ? BadRequest(error) : new JsonResult(new { ok = true });
    }

    /// <summary>물음 하나 — 끊겼다 다시 붙은 화면이 그 사이 끝난 답을 받을 때.</summary>
    public IActionResult OnGetOutsideAsk(string id, string? ask)
    {
        Response.Headers.CacheControl = "no-store";
        if (!RoomStore.IsRoomId(id) || store.Get(id) is null) return NotFound();
        return hub.OutsideAsks.Get(id, ask) is { } found ? Json(found) : NotFound();
    }

    /// <param name="quotes">옮긴 글 (<see cref="OutsideQuote"/> 목록의 JSON). 없으면 물음만 보낸다.</param>
    /// <param name="ai">물을 AI들 (<see cref="OutsideAsks.Codex"/> · <see cref="OutsideAsks.Gemini"/>).</param>
    /// <param name="codex">Codex 모델. 비면 Codex 기본.</param>
    public IActionResult OnPostOutsideAsk(string id, string? question, string? quotes, string[]? ai, string? codex, string? effort, string? gemini, bool fresh)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        List<OutsideQuote>? moved;
        try { moved = string.IsNullOrEmpty(quotes) ? [] : JsonSerializer.Deserialize<List<OutsideQuote>>(quotes, JsonSerializerOptions.Web); }
        catch (JsonException) { moved = null; }
        if (moved is null || moved.Any(q => q is not { Who: not null, When: not null } || string.IsNullOrWhiteSpace(q.Text))) return BadRequest("옮긴 글을 읽지 못했어요.");
        return hub.AskOutside(id, question, moved, ai?.Contains(OutsideAsks.Codex) == true ? codex ?? "" : null, effort, ai?.Contains(OutsideAsks.Gemini) == true ? gemini ?? "" : null, fresh) is { } error
            ? BadRequest(error) : new JsonResult(new { ok = true });
    }

    public IActionResult OnPostOutsideAskAgain(string id, string? ask, string? ai)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        return hub.AskOutsideAgain(id, ask, ai) is { } error ? BadRequest(error) : new JsonResult(new { ok = true });
    }

    public IActionResult OnPostOutsideAskStop(string id, string? ask, string? ai)
    {
        if (!RoomStore.IsRoomId(id)) return NotFound();
        hub.OutsideAsks.Stop(id, ask, ai);
        return new JsonResult(new { ok = true });
    }

    /// <summary>지휘자와 같이 볼 파일을 첨부로 만든다 — 화면이 입력칸에 붙이고, 사용자가 보내야 지휘자가 읽는다.</summary>
    public Task<IActionResult> OnPostOutsideAskShare(string id, string? ask)
    {
        if (!RoomStore.IsRoomId(id) || store.Get(id) is not { } room) return Task.FromResult<IActionResult>(NotFound());
        if (room.DeletedAt is not null) return Task.FromResult<IActionResult>(BadRequest("휴지통에 있는 방이에요."));
        if (hub.OutsideAsks.Get(id, ask) is not { } found) return Task.FromResult<IActionResult>(BadRequest(OutsideAsks.GoneError));
        if (found.Answers.All(a => a.Text.Length == 0)) return Task.FromResult<IActionResult>(BadRequest("아직 온 답이 없어요."));
        return SaveAttachment(id, "밖에 물은 답.md", new MemoryStream(Encoding.UTF8.GetBytes(OutsideAsks.Share(found))));
    }
}
