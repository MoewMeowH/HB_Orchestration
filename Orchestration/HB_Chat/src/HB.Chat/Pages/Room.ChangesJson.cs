using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace HB.Chat.Pages;

/// <summary>변경 파일 한 줄 (JSON). Status는 화면 한 글자(A · M · D · R · C · U · ?). Gone이면 열 파일이 없다 — Status만으로는 모른다 (더한 뒤 지우면 A).</summary>
public sealed record ChangeFileJson(string Path, string? OldPath, char Status, bool Staged, bool Gone,
    [property: JsonConverter(typeof(JsonStringEnumConverter<ChangeOrigin>))] ChangeOrigin Origin, string? OtherName, int OtherCount)
{
    public static ChangeFileJson From(ChangeRow r) => new(r.Entry.Path, r.Entry.OldPath, r.Entry.Shown, r.Entry.Staged, r.Entry.Gone, r.Origin, r.OtherName, r.OtherCount);
}

/// <summary>변경 목록 (JSON) — <see cref="ChangesView"/>에서 화면이 쓰는 것만. Files는 <see cref="RoomModel.MaxChanges"/>개, StagedNotMine은 <see cref="MaxStagedNotMine"/>개까지, 개수는 전부 기준.
/// Under는 작업 폴더의 저장소 루트 기준 '/' 경로 (루트면 빈 글, 저장소를 못 읽었으면 null) — Files의 경로는 루트 기준이고 파일을 여는 쪽은 작업 폴더 기준이라 화면이 맞춘다.</summary>
public sealed record ChangesJson(string? Root, string? Error, IReadOnlyList<string> Working, IReadOnlyList<RoomEdit> MyEdits,
    int Mine, int Other, int Unknown, bool Truncated, int Hidden, string? FilterNote, IReadOnlyList<ChangeFileJson> Files, IReadOnlyList<ChangeFileJson> StagedNotMine,
    int StagedNotMineCount, IReadOnlyList<DiffComment> Orphans, string? AddCommand, string? AddPrompt, string? Under)
{
    /// <summary>경고에 이름을 보일 개수.</summary>
    public const int MaxStagedNotMine = 20;

    public static ChangesJson From(ChangesView v, string? folder) => new(v.Root, v.Error, [.. v.Working.Select(p => p.Name)], v.MyEdits,
        v.Count(ChangeOrigin.Mine), v.Count(ChangeOrigin.Other), v.Count(ChangeOrigin.Unknown), v.Truncated, v.Hidden, v.FilterNote,
        [.. v.Shown.Select(ChangeFileJson.From)], [.. v.StagedNotMine.Take(MaxStagedNotMine).Select(ChangeFileJson.From)], v.StagedNotMine.Count, v.Orphans, v.Add?.Command, v.Add?.Prompt,
        v.Root is { } root && folder is not null ? UnderRoot(Path.TrimEndingDirectorySeparator(Path.GetRelativePath(root, folder)).Replace('\\', '/')) : null); // 설정에 적은 끝의 '\'가 결과에 남는다

    /// <summary>폴더 연결로 등록한 작업 폴더는 git이 알려 준 루트 밖으로 나온다 — 맞출 수 없으니 null.</summary>
    private static string? UnderRoot(string relative) =>
        relative == "." ? "" : relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
}

/// <summary>파일 하나 diff (JSON). 보일 diff가 없으면 Token은 null · Lines는 빈 목록이고, 코멘트는 그래도 싣는다 (지울 수 있게).</summary>
public sealed record ChangeDiffJson(string Path, string? Note, string? Token, IReadOnlyList<DiffLine> Lines, IReadOnlyList<DiffComment> Comments);

/// <summary>React 화면이 읽는 변경 탭 JSON. 판정 · 경로 검사는 Room.Changes.cs.</summary>
public sealed partial class RoomModel
{
    public async Task<IActionResult> OnGetChangesJson(string id)
    {
        Response.Headers.CacheControl = "no-store";
        return await LoadChangesAsync(id) is { } view ? new JsonResult(ChangesJson.From(view, WorkspacePath), JsonSerializerOptions.Web) : NotFound();
    }

    public async Task<IActionResult> OnGetChangeDiffJson(string id, string? path)
    {
        Response.Headers.CacheControl = "no-store";
        if (await ChangeDiffAsync(id, path) is not { } found) return NotFound();
        var (entry, text, note) = found;
        return new JsonResult(new ChangeDiffJson(entry.Path, note, text is null ? null : DiffLines.Token(text),
            text is null ? [] : DiffLines.Parse(text, entry.Untracked), [.. comments.All(id).Where(c => c.Path == entry.Path)]), JsonSerializerOptions.Web);
    }
}
