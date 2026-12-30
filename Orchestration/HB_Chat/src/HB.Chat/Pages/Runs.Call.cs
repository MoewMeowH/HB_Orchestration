using System.Text;
using HB.Orchestration.Agents;
using HB.Orchestration.ChatUi;
using HB.Orchestration.Records;
using HB.Orchestration.Shared;
using Microsoft.AspNetCore.Mvc;
using RecordFiles = HB.Orchestration.Records.Attachments;

namespace HB.Chat.Pages;

/// <summary>판정 하나. Who는 지적을 낸 단계들이고 지휘자만 찾은 것이면 null, CallId는 눌러서 열 호출.</summary>
public sealed record RunVerdictJson(string RunId, string Key, string Mode, string Verdict, string Label, string? Who, bool Shared, string Summary, string? Reason, string? Severity, string? File, string? CallId)
{
    internal static RunVerdictJson Of(VerdictView v) => new(v.Verdict.RunId, v.Verdict.FindingKey, v.Mode, v.Verdict.Verdict, HB.Orchestration.Shared.Verdicts.Label(v.Verdict.Verdict),
        v.Verdict.IsClaudeOnly ? null : string.Join(", ", v.Agents), !v.Verdict.IsClaudeOnly && v.Verdict.ClaudeAlsoFound, v.Verdict.Summary, v.Verdict.Reason, v.Verdict.Severity, v.Verdict.File, v.FirstCallId);
}

/// <summary>기록에 적힌 파일 하나 (Kind는 context · files, Index는 그 목록의 순번). Why는 열 수 없는 까닭, 열 수 있으면 null.</summary>
public sealed record RunFileJson(string Kind, int Index, string Name, string? Why);

/// <summary>보낸 그림. State는 지금 파일이 보낸 그림과 같은지, Same이 아니면 눈에 띄게. Shown이면 그림을 보일 수 있다.</summary>
public sealed record RunImageJson(int Index, string Name, string Detail, string State, bool Same, bool Shown);

/// <summary>파일의 지금 내용. Start · End는 보낸 줄 범위, Cut은 커서 앞부분만 읽은 것.</summary>
public sealed record RunFileTextJson(string Text, int? Start, int? End, bool Cut);

/// <summary>호출 상세. Html은 그린 답, HasRaw면 답의 원문(JSON)이 따로 있다. 프롬프트 · 원문 · 파일 내용은 펼칠 때 따로 받는다.</summary>
public sealed record CallJson(string Id, string? RunId, string Mode, string? Role, int? Step, string Agent, string Provider, string Model, string? Effort, DateTimeOffset At, long Ms,
    long? In, long? Cached, long? Out, long? Reasoning, string? Estimate, bool Ok, string? ErrorKind, string? Error, int Attempt, int? Attempts, string Project, string? Folder,
    string? Reason, string? OwnReviewHtml, string? Note, string Html, bool HasRaw, IReadOnlyList<string> Warnings, IReadOnlyList<RunStepJson> Steps, IReadOnlyList<RunVerdictJson> Verdicts,
    IReadOnlyList<RunFileJson> Files, IReadOnlyList<RunImageJson> Images, WebSearchRecord? Web, IReadOnlyList<ProvenanceRow> Sources, IReadOnlyList<string> SourceErrors);

public sealed partial class RunsModel
{
    public IActionResult OnGetCallJson(string id)
    {
        if (Read() is not { } all || Judged() is not { } latest) return Unreadable();
        if (Find(all, id) is not { } call) return NotFound(NoCall);
        var mcp = modes.McpOptions();
        var run = call.RunId is { } runId ? all.Where(c => c.RunId == runId).OrderBy(c => c.Step).ThenBy(c => c.Attempt ?? 1).ToList() : [call];
        var attempts = Attempts(run);
        var structured = call.Structured is { Parsed: true };
        var step = Step(call, attempts);
        return Json(new CallJson(call.Id, call.RunId, call.Tool, call.Role, call.Step, step.Agent, CallQuery.ProviderOf(call), call.Model, call.ReasoningEffort, call.Timestamp, call.ElapsedMs,
            call.InputTokens, call.CachedInputTokens, call.OutputTokens, call.ReasoningTokens, step.Estimate, call.Success, call.ErrorKind, call.Error, step.Attempt, step.Attempts,
            FolderName.Of(call.ProjectDir), call.ProjectDir, call.Reason, string.IsNullOrWhiteSpace(call.OwnReview) ? null : SafeMarkdown.ToHtml(call.OwnReview), Note(call),
            structured ? SafeMarkdown.ToHtml(FindingRenderer.Render(call.Structured!), SafeMarkdown.KeepLineBreaks) : SafeMarkdown.ToHtml(call.Response ?? ""), structured, call.Warnings,
            [.. run.Select(c => Step(c, attempts))], [.. VerdictStats.ForRun(latest, run, call.RunId ?? "").Select(RunVerdictJson.Of)],
            [.. Files(call, AttachmentKind.Context, mcp), .. Files(call, AttachmentKind.Files, mcp)], Images(call, mcp), call.WebSearch,
            call.Provenance is { } p ? ProvenanceView.Rows(p) : [], call.Provenance?.StoreErrors ?? []));
    }

    /// <summary>에이전트가 받은 요청 글 그대로.</summary>
    public IActionResult OnGetPrompt(string id)
    {
        if (Read() is not { } all) return Unreadable();
        if (Find(all, id) is not { } call) return NotFound(NoCall);
        var (text, missing) = CallLog.FullPrompt(call, options.Value.ResolvedLogPath);
        return Json(missing ? "(원문 파일이 없어 기록에 남은 앞부분만 보여요)\n\n" + text : text);
    }

    /// <summary>답의 원문 — 구조화된 답은 화면에 그린 글로 보이므로.</summary>
    public IActionResult OnGetAnswer(string id) =>
        Read() is not { } all ? Unreadable() : Find(all, id) is { } call ? Json(call.Response ?? "") : NotFound(NoCall);

    /// <summary>에이전트가 받은 지침 · 설정의 원문. 이 기록이 가리키는 해시만 열고, 폴더 밖을 가리킬 수 있는 링크는 열지 않는다.</summary>
    public IActionResult OnGetSource(string id, string sha)
    {
        if (Read() is not { } all) return Unreadable();
        if (!BlobStore.IsValidSha(sha) || Find(all, id)?.Provenance is not { BlobFolder: { } folder } p || !ProvenanceView.AllowedShas(p).Contains(sha)) return NotFound("이 기록의 원문이 아니에요.");
        try
        {
            var file = new FileInfo(BlobStore.PathFor(folder, sha));
            return file.Exists && file.LinkTarget is null ? Json(System.IO.File.ReadAllText(file.FullName)) : NotFound("원문 파일이 없어요.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return NotFound("원문 파일을 읽지 못했어요."); }
    }

    /// <summary>기록에 적힌 코드 · 관련 파일의 지금 내용. 임의의 경로는 받지 않는다 (종류와 순번만).</summary>
    public IActionResult OnGetFileJson(string id, string kind, int i)
    {
        if (Read() is not { } all) return Unreadable();
        var mcp = modes.McpOptions();
        if (Find(all, id) is not { } call || !RecordFiles.TryParseKind(kind, out var k) || k == AttachmentKind.Images || Target(call, k, i, mcp) is not { } target) return NotFound(NoFile);
        if (target.Error is { } why) return NotFound(why);
        try
        {
            using var stream = new FileStream(target.FullPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[Math.Min(stream.Length, mcp!.Context.MaxFileBytes > 0 ? mcp.Context.MaxFileBytes : long.MaxValue)];
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            using var reader = new StreamReader(new MemoryStream(bytes, 0, read), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            return text.Contains('\0') ? NotFound("글이 아닌 파일이에요.") : Json(new RunFileTextJson(text.ReplaceLineEndings("\n"), target.StartLine, target.EndLine, stream.Length > bytes.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return NotFound("파일이 없거나 읽지 못했어요."); }
    }

    /// <summary>기록에 적힌 파일을 이 PC의 Rider로 (보낸 첫 줄).</summary>
    public async Task<IActionResult> OnPostLaunch(string id, string kind, int i, [FromServices] Launcher launcher)
    {
        if (Read() is not { } all) return Unreadable();
        if (Find(all, id) is not { } call || !RecordFiles.TryParseKind(kind, out var k) || Target(call, k, i, modes.McpOptions()) is not { } target) return NotFound(NoFile);
        if (target.Error is { } why) return NotFound(why);
        if (launcher.FindRider() is not { } exe) return BadRequest("이 PC에서 Rider를 찾지 못했어요.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root!));
        return await launcher.TryRunAsync(() => Launcher.OpenRider(exe, root, target.FullPath!, target.StartLine)) is { } error ? BadRequest(error) : new JsonResult(new { ok = true });
    }

    /// <summary>기록에 적힌 그림. png · jpeg 머리가 맞을 때만.</summary>
    public IActionResult OnGetImage(string id, int i)
    {
        if (Read() is not { } all) return Unreadable();
        if (Find(all, id) is not { } call || modes.McpOptions() is not { } mcp || Target(call, AttachmentKind.Images, i, mcp) is not { } target
            || RecordFiles.ReadImage(target, mcp.Images.MaxBytes) is not { Bytes: { } bytes, MediaType: { } type }) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "no-store"; // 파일이 바뀌면 바로 보이게 — 같은 그림인지 적은 글과 어긋나지 않게
        return File(bytes, type);
    }

    private const string NoCall = "기록에 없는 호출이에요.", NoFile = "이 기록에 없는 파일이에요.";

    private static CallRecord? Find(IReadOnlyList<CallRecord> all, string id) => all.FirstOrDefault(c => c.Id == id);

    /// <summary>답이 어떻게 나온 것인지 한 줄 — 자료를 보충해 다시 물은 것, 정해 준 모양으로 답한 것.</summary>
    private static string? Note(CallRecord c)
    {
        var again = c.FollowUpOf is { } step ? $"{step}단계 답에 자료를 보충해 다시 물음 ({string.Join(", ", c.FollowUpRequests ?? [])}{(c.FollowUpSkipped is { Count: > 0 } skipped ? $" · 보내지 않음 {string.Join(", ", skipped)}" : "")})" : null;
        var shape = c.Structured is { } s ? $"구조화 출력 {s.Format} · {s.State}{(s.Error is { } why ? $" ({why})" : "")}" : null;
        return again is null && shape is null ? null : string.Join(" · ", new[] { again, shape }.OfType<string>());
    }

    /// <summary>
    /// 기록에 적힌 항목이 가리키는 파일, 순번이 틀리면 null. 외부로 보낼 때 막는 것에 더해 방의 파일 보기가 막는 이름도 열지 않는다.
    /// 막을 이름을 더 적어 둔 MCP 설정을 읽지 못했으면(mcp가 null) 아무것도 열지 않는다.
    /// </summary>
    private static AttachmentTarget? Target(CallRecord call, AttachmentKind kind, int i, OrchestrationOptions? mcp)
    {
        if (RecordFiles.Find(call, kind, i, mcp?.Context.AllDenyPatterns ?? []) is not { } target) return null;
        var why = mcp is null ? "MCP 서버 설정을 읽지 못해 파일을 열지 않아요."
            : target.CanOpen && WorkspaceFiles.IsSecret(Path.GetRelativePath(target.Root!, target.FullPath!).Replace('\\', '/')) ? "비밀이 들었을 수 있는 파일이라 열지 않아요." : null;
        return why is null ? target : target with { FullPath = null, Error = why };
    }

    private static IEnumerable<RunFileJson> Files(CallRecord call, AttachmentKind kind, OrchestrationOptions? mcp) =>
        RecordFiles.Items(call, kind).Select((raw, i) => new RunFileJson(kind.ToString().ToLowerInvariant(), i, raw, Target(call, kind, i, mcp)!.Error));

    private static IReadOnlyList<RunImageJson> Images(CallRecord call, OrchestrationOptions? mcp) => [.. (call.Images ?? []).Select((raw, i) =>
    {
        var (path, _) = RecordFiles.SplitImageRecord(raw);
        var target = Target(call, AttachmentKind.Images, i, mcp)!;
        var match = RecordFiles.ReadImage(target, mcp?.Images.MaxBytes ?? 0).Match;
        return new RunImageJson(i, path, raw[path.Length..].Trim().Trim('(', ')'), target.Error ?? RecordFiles.Describe(match), match == ImageMatch.Same, match is ImageMatch.Same or ImageMatch.Changed);
    })];
}
