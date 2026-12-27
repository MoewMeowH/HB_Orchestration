using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>답이 바꾼 파일 (JSON). Why가 있으면 줄은 볼 수 없다.</summary>
public sealed record AnswerFileJson(string Path, string? Why);

/// <summary>답 하나 (JSON). Line은 그 답을 부른 내 말의 줄, Ask는 그 말의 첫 줄. Hidden은 .hbchatignore로 숨긴 파일 수.</summary>
public sealed record TurnChangesJson(int Line, DateTimeOffset At, string Ask, int Commands, int Hidden, IReadOnlyList<AnswerFileJson> Files);

/// <summary>파일이나 명령이 있는 답들, 오래된 것부터.</summary>
public sealed record AnswerChangesJson(IReadOnlyList<TurnChangesJson> Answers);

/// <summary>답 하나가 파일 하나에서 바꾼 줄 (JSON). 줄을 줄 수 없으면 Lines가 비고 Note가 까닭.</summary>
public sealed record AnswerDiffJson(string? Note, IReadOnlyList<DiffLine> Lines);

/// <summary>변경 탭의 답 하나 보기 (<see cref="AnswerChanges"/>).</summary>
public sealed partial class RoomModel
{
    private async Task<(IReadOnlyList<AnswerChange> Answers, IReadOnlySet<string> Hidden)> AnswerChangesAsync()
    {
        if (Room.IsCodexConductor || Transcript is not { } transcript) return ([], new HashSet<string>());
        var marks = new RoomUndo(() => options.Value.DataFolder).Marks(Room.Id);
        var answers = AnswerChanges.List(WorkspacePath, transcript.Entries, marks);
        var hidden = WorkspacePath is { } folder
            ? await git.HiddenAsync(folder, [.. answers.SelectMany(a => a.Files).Select(f => f.Mark.Path).Distinct(StringComparer.OrdinalIgnoreCase)], HttpContext.RequestAborted)
            : new HashSet<string>();
        return (answers, hidden);
    }

    public async Task<IActionResult> OnGetAnswerChangesJson(string id)
    {
        if (!Load(id)) return NotFound();
        var (answers, hidden) = await AnswerChangesAsync();
        return Json(new AnswerChangesJson([.. answers.Select(a =>
        {
            var files = a.Files.Where(f => !hidden.Contains(f.Mark.Path)).Select(f => new AnswerFileJson(f.Path, f.Why)).ToList();
            return new TurnChangesJson(a.Line, a.At, a.Ask, a.Commands, a.Files.Count - files.Count, files);
        })]));
    }

    /// <summary>path는 그 답의 목록에 있는 것만 받는다 — 임의 파일을 읽지 않게.</summary>
    public async Task<IActionResult> OnGetAnswerDiffJson(string id, int line, string? path)
    {
        if (!Load(id)) return NotFound();
        var (answers, hidden) = await AnswerChangesAsync();
        if (answers.FirstOrDefault(a => a.Line == line)?.Files.FirstOrDefault(f => f.Path == path) is not { } file || hidden.Contains(file.Mark.Path)
            || transcripts.Find(Room.SessionId) is not { } transcript) return NotFound();
        if (file.Why is { } why) return Json(new AnswerDiffJson(why, []));
        var copies = options.Value.FileHistoryRoot is { } root ? Path.Combine(root, Room.SessionId) : null;
        var (before, after, note) = AnswerChanges.Texts(transcript, copies, WorkspacePath, Transcript!.Entries, line, file.Mark);
        if (before is null || after is null) return Json(new AnswerDiffJson(note, []));
        var (text, cut) = await git.CompareAsync(before, after, HttpContext.RequestAborted);
        if (text is null) return Json(new AnswerDiffJson(cut, []));
        string?[] notes = [cut ?? note ?? (text.Length == 0 ? "바뀐 줄이 없어요." : null), file.Mixed ? "서브에이전트도 고친 파일이라 그 줄은 빠졌을 수 있어요." : null];
        return Json(new AnswerDiffJson(notes.Any(n => n is not null) ? string.Join(' ', notes.Where(n => n is not null)) : null, text.Length == 0 ? [] : DiffLines.Parse(text, untracked: false)));
    }
}
