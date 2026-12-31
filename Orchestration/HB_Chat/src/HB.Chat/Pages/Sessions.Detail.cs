using HB.Orchestration.ChatUi;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;
using Speaker = HB.Orchestration.Records.RoomRole;
using SessionFile = HB.Orchestration.Records.ClaudeSessionsService.SessionFile;

namespace HB.Chat.Pages;

/// <summary>세션에서 부른 실행 하나. Link는 어떻게 이었는지, Sure가 아니면 눈에 띄게. CallId는 눌러서 열 호출, Source는 결과를 찾은 곳.</summary>
public sealed record SessionRunJson(DateTimeOffset? At, string? Mode, string? RunId, string? CallId, string Link, bool Sure, string? Source);

/// <summary>불러온 지침 파일. 크기 · 해시는 세션 기록에 남은 내용의 것이고, State는 지금 디스크의 파일과 견준 것 (Same이 null이면 견주지 못함).</summary>
public sealed record SessionGuideJson(string Path, string? Type, long Bytes, string Sha, string State, bool? Same);

/// <summary>지침을 불러온 때 하나 (세션에 여러 번 있을 수 있다). Line은 세션 기록의 줄.</summary>
public sealed record SessionGuidesJson(DateTimeOffset? At, int Line, IReadOnlyList<SessionGuideJson> Files);

/// <summary>세션 하나. Room이 있으면 대화는 그 방에서 본다. PastRoom은 이 세션을 되돌리기 전까지 쓰던 방. OtherId는 파일 이름과 다르게 기록 안에 적힌 세션 ID, Unread는 추정 연결을 보이기까지 읽을 기록 수.</summary>
public sealed record SessionJson(string Id, string Title, bool App, string? Room, string Folder, string? Dir, DateTimeOffset? StartedAt, DateTimeOffset At, long Bytes, string? Version, string? Problem, int Bad,
    string? PastRoom, string? OtherId, int RunCount, IReadOnlyList<SessionRunJson> Runs, IReadOnlyList<SessionGuidesJson> Guides, int Unread);

/// <summary>
/// 대화의 말 하나. Html은 서버가 SafeMarkdown으로 그린 본문이고, Fold면 접어 둔다 (Chars는 원문 글자 수). Tools는 이 말 앞에 쓴 도구 수.
/// Run은 이 말부터 시작하는 실행, Estimated면 시각 · 모드로 추정해 이은 실행이다.
/// </summary>
public sealed record SessionMessageJson(int Index, DateTimeOffset? At, string Role, string Name, string? Detail, string Html, bool Fold, int Chars, string? Sticker, bool Failed, int Tools,
    string? Run, bool Estimated, string? Link, string? LinkLabel);

/// <summary>대화의 From번째부터 To번째 앞까지. Problem은 본문을 읽지 못한 까닭.</summary>
public sealed record SessionChatJson(int From, int To, int Total, string? Problem, IReadOnlyList<SessionMessageJson> Messages);

public sealed partial class SessionsModel
{
    /// <summary>한 번에 주는 말 수.</summary>
    internal const int ChatPage = 100;

    public async Task<IActionResult> OnGetDetailJsonAsync(string id)
    {
        if (Calls() is not { } calls) return Unreadable();
        if (await OpenAsync(id, calls) is not var (file, session, look)) return NotFound(NoSession);
        var room = RoomOf(Rooms(), file.SessionId);
        var title = room?.Title ?? scan.LabelOf(file)?.Title ?? ChatRoomBuilder.TitleOf(await scan.ChatAsync(file, session, HttpContext.RequestAborted));
        scan.ReadRest(look, []);

        var firstCalls = calls.Where(c => c.RunId is not null).GroupBy(c => c.RunId!).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Timestamp).ThenBy(c => c.Step).First().Id);
        var links = look.Links[session];
        var linked = links.Where(l => l.RunId is not null).Select(l => l.RunId).ToHashSet();
        var runs = links.Select(l => new SessionRunJson(l.Call.Timestamp, l.Call.Mode, l.RunId, l.RunId is null ? null : firstCalls.GetValueOrDefault(l.RunId), LinkText(l, look.Unread),
                l.Kind is RunLinkKind.Confirmed or RunLinkKind.None, l.Call.ResultSource))
            .Concat(session.VerdictRunIds.Where(r => !linked.Contains(r)).Select(r => new SessionRunJson(null, null, r, firstCalls.GetValueOrDefault(r), "판정", true, null)));
        return Json(new SessionJson(file.SessionId, title, room is not null, OpenRoom(room), FolderName.Of(session.Cwd), session.Cwd, session.StartedAt, file.WriteUtc, file.Bytes, session.Version,
            session.FormatError, session.UnknownLines, PastRoom(file.SessionId), session.SessionId is { } other && !string.Equals(other, file.SessionId, StringComparison.OrdinalIgnoreCase) ? other : null,
            ChatRoomService.RunIdsFor(session, look.Links).Count, [.. runs], [.. session.Instructions.Select(i => new SessionGuidesJson(i.Timestamp, i.Line, [.. i.Files.Select(Guide)]))], look.Unread));
    }

    private static string LinkText(RunLink l, int unread) => l.Kind switch
    {
        RunLinkKind.Confirmed => "확정",
        RunLinkKind.Estimated => "추정",
        RunLinkKind.Ambiguous => $"후보 {l.Candidates}개",
        RunLinkKind.Contested => $"겹침 (호출 {l.Candidates}개가 같은 실행을 추정)",
        _ when l.Call.ResultSource == ClaudeTranscriptReader.RejectedSource => "실행 전 거절",
        _ => unread > 0 ? "찾는 중" : "연결 없음",
    };

    private static SessionGuideJson Guide(TranscriptInstructionFile f)
    {
        if (!IsLocal(f.Path)) return new(f.Path, f.Type, f.Bytes, f.Sha256, "견주지 않음", null);
        // 끝 줄바꿈 하나까지만 같은 것으로 보므로, 크기가 그보다 다르면 읽지 않는다
        var match = new FileInfo(f.Path) is { Exists: true } disk && disk.Length != f.Bytes && disk.Length != f.Bytes + 1 ? InstructionDiskMatch.Different : InstructionDiskCompare.Compare(f);
        return new(f.Path, f.Type, f.Bytes, f.Sha256, InstructionDiskCompare.Label(match),
            match switch { InstructionDiskMatch.Same or InstructionDiskMatch.TrailingNewlineOnly => true, InstructionDiskMatch.Different => false, _ => null });
    }

    /// <summary>기록에 적힌 경로는 바깥 입력이다 — 이 PC의 드라이브에 있는 것만 연다 (\\서버 · \\?\ · 네트워크 드라이브는 열기만 해도 밖으로 접속한다).</summary>
    private static bool IsLocal(string path)
    {
        if (path is not [var drive, ':', '\\' or '/', ..] || !char.IsAsciiLetter(drive)) return false;
        try { return new DriveInfo(path[..1]).DriveType is not (DriveType.Network or DriveType.NoRootDirectory); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// 대화. 아무것도 정하지 않으면 끝의 한 쪽이다. 실행 · 판정은 늦게 이어져 앞쪽에 끼기도 하므로 번째는 답 하나 안에서만 맞다 — 화면은 앞뒤를 더 볼 때 보던 것까지 한 번에 다시 받는다.
    /// </summary>
    /// <param name="from">이 번째부터.</param>
    /// <param name="take">말 수.</param>
    /// <param name="run">이 실행이 시작하는 말부터.</param>
    public async Task<IActionResult> OnGetChatJsonAsync(string id, int? from = null, int take = ChatPage, string? run = null)
    {
        if (Calls() is not { } calls) return Unreadable();
        if (await OpenAsync(id, calls) is not var (file, session, look)) return NotFound(NoSession);
        var chat = await scan.ChatAsync(file, session, HttpContext.RequestAborted);
        var results = (await LoadAsync(calls)).Views;
        var estimated = ChatRoomService.EstimatedRunIds(session, look.Links);
        var messages = ChatRoomBuilder.Build(chat, ChatRoomService.RunIdsFor(session, look.Links), calls, results, verdicts.Latest, stickers.ForSituation).Messages;
        var total = messages.Count;
        if (run is not null && messages.Index().FirstOrDefault(m => m.Item.RunId == run) is { Item: not null } at) from = Math.Max(0, at.Index - 1); // 부른 까닭이 바로 앞에 있다
        take = Math.Clamp(take, 1, Math.Max(1, total));
        var start = Math.Clamp(from ?? total - take, 0, total);
        var end = Math.Min(total, start + take);
        var starts = messages.Index().Where(m => m.Item.RunId is not null).DistinctBy(m => m.Item.RunId).Select(m => m.Index).ToHashSet();
        return Json(new SessionChatJson(start, end, total, chat.FormatError, [.. messages.Skip(start).Take(end - start).Select((m, i) => Message(m, start + i, starts.Contains(start + i), estimated))]));
    }

    private SessionMessageJson Message(RoomMessage m, int index, bool startsRun, HashSet<string> estimated)
    {
        var html = StickerRenderer.Replace(SafeMarkdown.ToHtml(m.Markdown, m.Role == Speaker.User ? SafeMarkdown.KeepLineBreaks : SafeMarkdown.Default), stickers);
        return new(index, m.At, m.Role.ToString().ToLowerInvariant(), m.Name, m.Detail, html, m.Role is not (Speaker.User or Speaker.Conductor or Speaker.System) && m.Markdown.Length > RoomModel.RunFoldChars,
            m.Markdown.Length, m.Sticker is { } sticker ? StickerRenderer.Html(sticker, stickers) : null, m.IsError, m.ToolsBefore,
            startsRun ? m.RunId : null, startsRun && estimated.Contains(m.RunId!), Here(m.Link), m.LinkLabel);
    }

    /// <summary>대시보드 주소로 만들어진 링크를 이 화면의 주소로.</summary>
    private static string? Here(string? link) => link?.Replace("/Call/", "/Runs/").Replace("/Subagents?Id=", "/Sessions?show=agents&id=");

    /// <summary>세션 ID로 기록 파일을 찾아 읽는다. 기록 폴더에 있는 이름과 견주기만 하므로 다른 파일은 열리지 않는다.</summary>
    private async Task<(SessionFile File, TranscriptSummary Session, SessionScan.Look Look)?> OpenAsync(string id, IReadOnlyList<CallRecord> calls)
    {
        if (Hidden().Contains(id)) return null;
        var look = scan.See(calls);
        if (look.Files.FirstOrDefault(f => string.Equals(f.SessionId, id, StringComparison.OrdinalIgnoreCase)) is not { } file) return null;
        var session = await scan.ReadAsync(file, HttpContext.RequestAborted);
        if (!look.Links.ContainsKey(session)) look = scan.See(calls);
        return look.Of(file) is { } read ? (file, read, look) : null;
    }
}
