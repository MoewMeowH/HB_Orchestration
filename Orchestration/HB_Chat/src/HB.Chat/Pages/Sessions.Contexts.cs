using HB.Orchestration.Records;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

public sealed record ContextItemJson(string Name, long Tokens, int Count);

/// <summary>컨텍스트를 채운 갈래 하나. Items는 방 하나를 볼 때만, 큰 것부터 몇 개이고 나머지는 Rest · RestTokens로 묶는다.</summary>
public sealed record ContextGroupJson(string Kind, long Tokens, IReadOnlyList<ContextItemJson> Items, int Rest, long RestTokens);

/// <summary>
/// 방 하나의 컨텍스트. Total이 null이면 Why가 까닭이다. Limit은 자동으로 압축되는 곳(100%), Saves는 지금 압축하면 비울 만한 양, Max는 모델의 최대.
/// Measured가 아니면 방금 압축해 아직 어림한 크기다. Unused는 도구 정의만 싣고 쓰지 않은 MCP 서버.
/// </summary>
public sealed record ContextUseJson(string Room, string Session, string Title, string Folder, string? Dir, bool Running, DateTimeOffset? At, string? Why, long? Total, long Limit, double Fill, bool Heavy, bool Measured,
    long Saves, long? Max, IReadOnlyList<string> Unused, IReadOnlyList<ContextGroupJson> Groups);

public sealed partial class SessionsModel
{
    /// <summary>최근 24시간 안에 돈 방들, 많이 찬 순.</summary>
    public async Task<IActionResult> OnGetContextsJsonAsync()
    {
        var list = new List<RoomContext>();
        foreach (var room in contexts.ActiveRooms().Where(r => InList(r.RoomId))) // 방마다 줄을 다시 선다 — 그 사이에 연 세션이 모든 방을 기다리지 않게
            if (await scan.InTurnAsync(() => contexts.Find(room.RoomId), HttpContext.RequestAborted) is { } found) list.Add(found);
        return Json(list.OrderByDescending(c => c.Fill).Select(c => Of(c, items: false)).ToList());
    }

    public async Task<IActionResult> OnGetContextJsonAsync(string room) =>
        InList(room) && await scan.InTurnAsync(() => contexts.Find(room), HttpContext.RequestAborted) is { } found ? Json(Of(found, items: true)) : NotFound("방을 찾지 못했어요.");

    /// <summary>폰에서 보이지 않는 방인지는 방 목록과 같다.</summary>
    private bool InList(string room) => store.Get(room) is { } r && !(r.Quick && OnPhone);

    private static ContextUseJson Of(RoomContext c, bool items) => new(c.Room.RoomId, c.Room.SessionId, string.IsNullOrWhiteSpace(c.Room.Title) ? "이름 없는 방" : c.Room.Title, FolderName.Of(c.Room.Folder), c.Room.Folder,
        c.Room.Running, c.Room.LastRunAt, c.Why, c.Usage?.Total, c.Limit, c.Fill, c.IsHeavy, c.Usage?.Measured ?? true, c.CompactSaves, c.Room.ContextWindow, c.Usage?.UnusedServers ?? [],
        [.. (c.Usage?.Groups ?? []).Select(g => Of(g, items))]);

    private static ContextGroupJson Of(ContextGroup g, bool items)
    {
        if (!items) return new(g.Kind.ToString(), g.Tokens, [], 0, 0);
        var shown = g.Items.Count == ContextLedger.ItemsShown + 1 ? g.Items.Count : ContextLedger.ItemsShown; // 하나만 남으면 "그 밖 1개"로 접지 않는다
        return new(g.Kind.ToString(), g.Tokens, [.. g.Items.Take(shown).Select(i => new ContextItemJson(i.Name, i.Tokens, i.Count))], Math.Max(0, g.Items.Count - shown), g.Items.Skip(shown).Sum(i => i.Tokens));
    }
}
