using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace HB.Chat;

/// <summary>
/// 작업방의 커밋을 이 PC의 기본 브랜치에 합치기 (<see cref="ProjectRoom"/>). 사용자에게 묻지 않으므로 조건을 코드로 막는다: 끝났다고 보고한 쉬는 방 ·
/// 커밋 안 한 변경 없음 · 갈라진 뒤 양쪽이 같은 파일을 고치지 않음 · 합친 커밋이 시험을 통과함. 하나라도 어긋나면 합치지 않고 까닭을 총괄 방에 보고한다.
/// 작업 폴더를 건드리지 않고 합친 커밋을 만들어 시험하고(merge-tree → commit-tree), 통과한 그 커밋으로만 앞으로 옮긴다(ff-only). push는 하지 않는다.
/// </summary>
/// <param name="gate">합친 커밋을 시험하는 스크립트 (HB_Orchestration tools/merge_gate.py).</param>
public sealed class RoomMerge(RoomStore store, RoomHub hub, IOptions<ChatOptions> options, WorktreeService worktrees, WorktreeOverlay overlay, WorktreeGit git, string gate)
{
    /// <summary>시험의 시간 제한 — 이 PC에서 한 번에 하나만 돌아, 다른 커밋의 시험을 기다리는 시간까지.</summary>
    private static readonly TimeSpan TestLimit = TimeSpan.FromHours(1);

    /// <summary>여러 작업방이 함께 끝나도 하나씩 — 앞의 것이 기본 브랜치를 옮기면 뒤의 것은 그 위에서 시험해야 한다.</summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>합친 커밋을 시험한다 (저장소 폴더 · 작업방 워크트리 · 합친 커밋 · 앞 커밋). 통과면 Why가 null. 시험이 바꿔 끼운다.</summary>
    internal Func<string, string, string, string, Task<(string? Why, string Suites)>>? Test { get; init; }

    /// <param name="Main">기본 브랜치의 지금 커밋.</param>
    /// <param name="Tree">둘을 합친 내용.</param>
    private sealed record Plan(string Root, string Branch, string Main, string Head, string Tree, int Commits, int Files);

    /// <summary>바로 볼 수 있는 조건을 보고 뒤에서 시작한다. 결과는 <see cref="RoomHub.EndMerge"/>가 하위 방의 보고로 전한다.</summary>
    public async Task<string> StartAsync(string leadId, string roomId)
    {
        if (store.Get(leadId) is not { ProjectOn: true }) return "[거절] 프로젝트를 켠 총괄 방에서만 쓸 수 있습니다.";
        if (store.Get(roomId) is not { DeletedAt: null, Worktree: { } wt } room || room.Lead != leadId) return "[거절] 이 방에 딸린 워크트리 하위 방이 아닙니다 — room_subs에 나온 방 id를 쓰세요.";
        if (room.Merging) return "[거절] 이미 합치는 중입니다 — 결과는 보고로 옵니다.";
        var (plan, why) = await PrepareAsync(roomId, room.Report?.Id);
        if (plan is null) return "[합치지 않음] " + why;
        if (hub.BeginMerge(roomId) is { } not) return "[거절] " + not;
        _ = Task.Run(() => RunAsync(roomId, wt.Id, room.Report?.Id));
        return $"시작함 — 커밋 {plan.Commits}개(파일 {plan.Files}개)를 시험한 뒤 이 PC의 {plan.Branch}에 합칩니다. 결과는 보고로 오니 기다리지 말고 답을 끝내세요. 그때까지 그 방에 글을 보내면 합치지 않습니다.";
    }

    /// <summary>앱이 꺼져 끝나지 않은 합치기를 보고로 바꾼다 (켤 때).</summary>
    public void Recover()
    {
        foreach (var room in store.All().Where(r => r.Merging))
            hub.EndMerge(room.Id, room.Worktree?.Id, room.Report?.Id, merged: false, "앱이 꺼져 끝까지 가지 못했습니다. 다시 room_merge를 부르세요 — 이미 합쳐졌으면 합칠 커밋이 없다고 나옵니다.");
    }

    private async Task RunAsync(string roomId, string worktreeId, string? reportId)
    {
        await _one.WaitAsync();
        var (merged, text) = (false, "");
        try { (merged, text) = await MergeAsync(roomId, reportId); }
        catch (Exception ex) { text = $"합치다 오류가 났습니다: {ex.Message}"; } // 어떤 까닭이든 총괄 방은 결과를 받아야 한다
        finally { _one.Release(); }
        hub.EndMerge(roomId, worktreeId, reportId, merged, text);
    }

    private async Task<(bool Merged, string Text)> MergeAsync(string roomId, string? reportId)
    {
        for (var tries = 0; ; tries++)
        {
            var (plan, why) = await PrepareAsync(roomId, reportId);
            if (plan is null) return (false, why!);
            var room = store.Get(roomId)!;
            var message = $"작업방 합침: {RoomRelay.OneLine(hub.TitleOf(room))}\n\n브랜치 {room.Worktree!.Branch} · 커밋 {plan.Commits}개 · 파일 {plan.Files}개";
            var made = await git.RunAsync(plan.Root, ["commit-tree", plan.Tree, "-p", plan.Main, "-p", plan.Head, "-m", message], WorktreeGit.ReadTimeout, default, write: true);
            if (!made.Ok) return (false, "합친 커밋을 만들지 못했습니다: " + made.FirstError);
            var commit = made.Output.Trim();

            var (failed, suites) = await (Test ?? TestAsync)(plan.Root, room.Worktree.Root, commit, plan.Main);
            if (failed is not null) return (false, failed);

            // 시험하는 사이 바뀐 것이 없는지 처음부터 다시
            var (now, changed) = await PrepareAsync(roomId, reportId);
            if (now is null) return (false, "시험하는 동안 바뀌었습니다: " + changed);
            if (now.Head != plan.Head) return (false, "시험하는 동안 작업방에 새 커밋이 생겼습니다.");
            if (now.Main != plan.Main)
            {
                if (tries > 0) return (false, $"시험하는 동안 {plan.Branch}가 두 번 움직였습니다 — 조용할 때 다시 부르세요.");
                continue;
            }
            if (worktrees.NoHooksFolder() is not { } noHooks) return (false, "훅을 끄는 빈 폴더를 준비하지 못했습니다.");
            var moved = await git.RunAsync(plan.Root, ["-c", "core.hooksPath=" + noHooks, "-c", "core.fsmonitor=false", "merge", "--ff-only", "--quiet", commit], MoveLimit, default, write: true);
            // 답이 없었어도 옮겨졌을 수 있고, 그 위에 다른 세션이 벌써 커밋했을 수 있다
            if (!(await git.RunAsync(plan.Root, ["merge-base", "--is-ancestor", commit, "HEAD"], WorktreeGit.ReadTimeout, default)).Ok) return (false, $"{plan.Branch}를 옮기지 못했습니다 (작업 폴더의 커밋 안 한 변경과 겹치면 git이 거절합니다):\n{moved.Error.Trim()}");
            return (true, $"이 PC의 {plan.Branch}에 합쳤습니다: {plan.Main[..10]} → {commit[..10]} (커밋 {plan.Commits}개 · 파일 {plan.Files}개). 시험: {suites}. push는 하지 않았습니다. 되돌리기: git revert -m 1 {commit[..10]}"
                + (moved.Ok ? "" : $"\ngit이 남긴 말: {moved.FirstError}"));
        }
    }

    /// <summary>합쳐도 되는지 본다. 되면 합칠 것, 아니면 까닭. 저장소에는 개체만 더한다 (작업 폴더 · 인덱스 · 브랜치는 그대로).</summary>
    private async Task<(Plan? Plan, string? Why)> PrepareAsync(string roomId, string? reportId)
    {
        var room = store.Get(roomId);
        if (room is not { DeletedAt: null, Lead: { } leadId, Worktree: { } wt }) return (null, "작업방이 이 총괄 방에서 빠졌거나 지워졌습니다.");
        if (store.Get(leadId) is not { ProjectOn: true, DeletedAt: null } lead) return (null, "총괄 방의 프로젝트가 꺼졌습니다.");
        if (!ProjectRoom.SameFolder(room.Workspace, lead)) return (null, "다른 작업 폴더의 방입니다.");
        // 갈래 · 되살린 옛 방은 같은 워크트리를 함께 쓴다
        if (store.All().FirstOrDefault(r => r.Worktree?.Id == wt.Id && (hub.IsBusy(r.Id) || hub.HasRestingTasks(r.Id))) is { } working)
            return (null, working.Id == roomId ? "작업방이 아직 일하는 중입니다." : $"같은 워크트리를 쓰는 다른 방('{RoomRelay.OneLine(hub.TitleOf(working))}')이 일하는 중입니다.");
        if (room.Report?.Id != reportId) return (null, "작업방이 새 보고를 남겼습니다.");
        if (room.Report is not { Kind: RoomReportKind.Done or RoomReportKind.NotMerged }) return (null, "작업방의 마지막 보고가 '끝'이 아닙니다.");
        if (room.Cut is not null || room.LastError is not null) return (null, "작업방의 마지막 답이 끝까지 가지 못했습니다: " + (room.LastError ?? RoomHub.CutText(room.Cut!)));
        if (room.Stopped) return (null, "사용자가 작업방의 마지막 답을 중지했습니다 — 합쳐도 되는지 사용자에게 물은 뒤, 작업방이 새로 '끝'을 보고하게 하세요.");
        if (hub.WhyUnsent(roomId) is { } unsent) return (null, "작업방: " + unsent);
        if (!RoomList.Reported(room)) return (null, "작업방이 보고한 뒤 일을 더 받았거나 답을 되돌렸는데 새로 보고하지 않았습니다 — 끝났는지 묻고 새로 보고하게 하세요.");

        if (options.Value.WorkspacePath(lead.Workspace) is not { } folder) return (null, "허용 목록에 없는 작업 폴더입니다.");
        var (repo, repoError) = await git.InspectAsync(folder, default);
        if (repo is null) return (null, repoError);
        if (!string.Equals(repo.CommonDir, Path.TrimEndingDirectorySeparator(Path.GetFullPath(wt.RepoCommonDir)), StringComparison.OrdinalIgnoreCase)) return (null, "작업방의 워크트리가 이 작업 폴더의 저장소 것이 아닙니다.");
        if (await git.WhyNotSameAsync(wt.Root, wt.RepoCommonDir, default) is { } notSame) return (null, notSame);
        var (entries, statusError) = await git.StatusAsync(wt.Root, default);
        if (entries is null) return (null, statusError);
        if (overlay.Classify(wt.Id, wt.Root, entries).Why is { } dirty) return (null, "작업방: " + dirty);

        async Task<string?> Read(params string[] args) => await git.RunAsync(repo.Root, args, WorktreeGit.ReadTimeout, default) is { Ok: true } r ? r.Output.Trim() : null;
        var branch = await Read("symbolic-ref", "--short", "HEAD");
        var origin = await Read("symbolic-ref", "--short", "refs/remotes/origin/HEAD");
        if (branch is null || (origin is not null ? origin != "origin/" + branch : branch is not ("main" or "master")))
            return (null, $"작업 폴더가 기본 브랜치에 있지 않습니다 (지금 {branch ?? "브랜치 아님"}).");
        if (await Read("diff", "--cached", "--quiet") is null) return (null, "작업 폴더에 커밋하려고 올려 둔 변경이 있습니다 (다른 세션이 커밋하는 중일 수 있음).");
        if (await git.RunAsync(wt.Root, ["symbolic-ref", "--short", "HEAD"], WorktreeGit.ReadTimeout, default) is var on && (!on.Ok || on.Output.Trim() != wt.Branch))
            return (null, $"작업방의 워크트리가 제 브랜치({wt.Branch})에 있지 않습니다 (지금 {(on.Ok ? on.Output.Trim() : "브랜치 아님")}).");
        if (await HeadAsync(wt.Root) is not { } head) return (null, "작업방의 HEAD 커밋을 읽지 못했습니다.");
        var main = repo.Head;
        if (!int.TryParse(await Read("rev-list", "--count", $"{main}..{head}"), out var commits)) return (null, "작업방의 커밋을 세지 못했습니다.");
        if (commits == 0) return (null, $"합칠 커밋이 없습니다 — {branch}에 이미 다 들어 있습니다.");

        if (await Read("merge-base", main, head) is not { } from) return (null, $"{branch}와 갈라진 자리를 찾지 못했습니다.");
        // 이름 바꾸기는 지움 + 더함으로 — 옛 이름을 고친 것과도 겹침으로 본다
        async Task<HashSet<string>?> Changed(string to) =>
            (await Read("diff", "--name-only", "--no-renames", "-z", from, to))?.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (await Changed(head) is not { } files || await Changed(main) is not { } others) return (null, "바뀐 파일을 읽지 못했습니다.");
        if (files.Contains(TestConfig)) return (null, $"작업방이 시험 설정({TestConfig})을 고쳤습니다 — 사용자가 보고 합쳐야 합니다.");
        var both = files.Where(others.Contains).Order(StringComparer.Ordinal).ToList();
        if (both.Count > 0) return (null, $"갈라진 뒤 {branch}도 같은 파일을 고쳤습니다: {string.Join(", ", both.Take(10))}{(both.Count > 10 ? $" 외 {both.Count - 10}개" : "")}");
        var tree = await git.RunAsync(repo.Root, ["-c", "merge.renames=false", "-c", "merge.directoryRenames=false", "merge-tree", "--write-tree", "--no-messages", main, head], WorktreeGit.ReadTimeout, default, write: true);
        if (!tree.Ok) return (null, $"{branch}와 충돌합니다: {string.Join(", ", tree.Output.Split('\n').Skip(1).Where(l => l.Length > 0).Take(10))}{tree.Error.Trim()}");
        return (new(repo.Root, branch, main, head, tree.Output.Trim(), commits, files.Count), null);
    }

    private const string TestConfig = "commit-gate.json";

    /// <summary>기본 브랜치를 옮기는 시간 상한. 파일을 쓰는 도중에 끊으면 작업 폴더가 반쯤 바뀐 채 남으므로 넉넉하게.</summary>
    private static readonly TimeSpan MoveLimit = TimeSpan.FromMinutes(30);

    private async Task<string?> HeadAsync(string root) =>
        await git.RunAsync(root, ["rev-parse", "--verify", "HEAD^{commit}"], WorktreeGit.ReadTimeout, default) is { Ok: true } r && r.Output.Trim() is { Length: 40 } sha ? sha : null;

    /// <summary>워크트리 폴더로 시험을 건다 — 작업 폴더로 걸면 다른 세션의 다음 커밋이 기다리던 시험을 이어받아 이 커밋은 건너뛴다.</summary>
    private async Task<(string? Why, string Suites)> TestAsync(string root, string worktree, string commit, string main)
    {
        var runner = Path.Combine(root, ".claude", "scripts", "commit_gate.py");
        if (!File.Exists(runner)) return ("커밋 시험(commit_gate.py)이 없는 저장소입니다.", "");
        var (_, output) = await CliTools.RunProcessAsync(new("python", ["-I", "-X", "utf8", gate, runner, worktree, commit, main]), TestLimit, default);
        try
        {
            var result = JsonNode.Parse(output.Split('\n').Last(l => l.StartsWith("{\"state\"", StringComparison.Ordinal)))!;
            var detail = (string?)result["detail"];
            return (string?)result["state"] switch
            {
                "passed" => (null, result["suites"] is JsonArray { Count: > 0 } ran ? string.Join(" · ", ran.Select(s => (string?)s)) + " 통과" : "돌릴 것 없음 (문서만 바뀜)"),
                "failed" => ("합친 커밋의 시험이 떨어졌습니다:\n" + detail, ""),
                _ => ("시험으로 확인할 수 없습니다: " + detail, ""),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return ("시험 결과를 받지 못했습니다:\n" + CliTools.Tail(output), ""); }
    }
}

/// <summary>프로젝트 총괄 방의 room_merge. 어느 방인지는 요청 헤더의 실행 토큰으로.</summary>
[McpServerToolType]
public sealed class MergeTools(RunTokens tokens, RoomMerge merge, IHttpContextAccessor http)
{
    [McpServerTool(Name = RoomRelay.MergeTool)]
    [Description("프로젝트를 켠 방에서만: '끝'을 보고한 작업방(하위 방)의 커밋을 이 PC의 기본 브랜치에 합친다. 앱이 합친 커밋을 시험하고 통과했을 때만 옮긴다 (push는 하지 않음). " +
                 "겹쳐 고친 파일 · 시험 없음 · 시험 실패면 합치지 않는다. 바로 돌아오고 결과는 보고로 온다.")]
    public async Task<string> Merge([Description("작업방 id (보고 · room_subs에 적힌 12자)")] string room) =>
        tokens.RoomFor(http.HttpContext?.Request.Headers[TerminalMcp.TokenHeader]) is { } leadId ? await merge.StartAsync(leadId, room.Trim()) : "[거절] 채팅방 실행에서만 쓸 수 있습니다.";
}
