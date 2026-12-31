using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HB.Chat.Pages;

/// <summary>프로필 한 줄 — Name · Color는 저장한 값(없으면 null = 기본값), Letter는 그림이 없을 때 글자.</summary>
public sealed record ProfileRowJson(string Key, string Label, string DefaultName, string? Name, string? Color, string? ImageUrl, string Letter);

public sealed record SnippetJson(string Name, string Text);

/// <summary>설정 "일반" 탭.</summary>
public sealed record GeneralJson(string Theme, IReadOnlyList<OptionJson> Themes, bool NotifyBody, bool IdleCompact, string? IdleCompactError, string? ProfilesError, IReadOnlyList<ProfileRowJson> Profiles,
    int MaxProfileName, int MaxImageKb, IReadOnlyList<SnippetJson> Snippets, int MaxSnippetName, int MaxSnippetText, int MaxSnippets);

/// <param name="Mcp">그 폴더 .mcp.json의 서버 항목 (<see cref="RepoAdder.McpState"/>).</param>
public sealed record WorkspaceRowJson(string Name, string Path, bool FromConfig, bool Exists, string? Unusable, string Mcp, string? McpCommand, bool HasHooks, int Rooms);

/// <summary>앱 단계 폴더 밖 쓰기.</summary>
public sealed record AppWritesJson(bool Ask, string? LoadError, IReadOnlyList<string> Warnings, IReadOnlyList<string> Folders);

public sealed record UnityRowJson(string Name, string Path, bool FromConfig, bool Exists, string? Unusable, int Rooms, bool Measure);

/// <summary>방 이름 바꾸기 줄 — Title은 저장한 이름(없으면 null), Shown은 화면에 보이는 이름.</summary>
public sealed record RoomTitleJson(string Id, string? Title, string Shown, string Workspace, string Level);

/// <summary>설정 "작업" 탭.</summary>
public sealed record WorkJson(string McpServer, string? WorkspacesError, IReadOnlyList<string> WorkspaceWarnings, IReadOnlyList<WorkspaceRowJson> Workspaces,
    AppWritesJson? AppWrites, string ChromeBrowser, string? UnityCli, string? UnityError, IReadOnlyList<string> UnityWarnings, IReadOnlyList<UnityRowJson> Unity, bool UnityCheck, string? UnityCheckError,
    IReadOnlyList<RoomTitleJson> Rooms);

/// <summary>CLI 도구 한 줄. Command는 설치할 때 확인 창에 보일 명령(+ 안내), WhyNot은 올릴 수 없는 까닭.</summary>
public sealed record CliToolJson(string Name, string Label, string? Exe, string? Installed, string? Latest, bool CanaryAgain, bool Install, string? InstallText, string? WhyNot);

public sealed record CliUpdateJson(string Label, DateTimeOffset At, bool Install, string? Before, string? After, bool Ok, string Output);

public sealed record CliStepJson(string Name, string State, string? Detail);

public sealed record CliTestJson(DateTimeOffset At, string? Version, bool Passed, string? Error, IReadOnlyList<CliStepJson> Steps);

/// <summary>claude CLI 판과 카드 자가 시험.</summary>
public sealed record CliJson(string? Seen, string? Checked, DateTimeOffset? CheckedAt, bool NeedsCheck, bool Running, CliTestJson? LastTest);

/// <summary>agy 절. Settings로 끝나는 것은 파일 경로. CanaryFailed는 앱을 켠 뒤 돌린 마지막 카나리가 통과하지 못한 까닭.</summary>
public sealed record AgyJson(bool Enabled, bool TelemetryOff, string? LoadError, string? Exe, string? Version, bool Verified, string? VerifiedVersion, DateTimeOffset? VerifiedAt,
    string CurrentFolder, string? RelayProblem, string RunModeFolder, bool Busy, bool CanaryGoing, int ArchiveCount, string RelaySettings, IReadOnlyList<string> Problems, string? RelayText,
    string GlobalSettings, IReadOnlyList<string> Warnings, string SuggestedText, bool OpenSuggestion, string? LastCanary, string? CanaryFailed);

/// <summary>Codex 방을 만들 수 있는 작업 폴더.</summary>
public sealed record CodexFolderJson(string Name, bool On);

/// <summary>밖에 물어볼 수 있는 작업 폴더. Reads는 두 AI가 그 폴더의 파일을 읽을 수 있는지.</summary>
public sealed record OutsideFolderJson(string Name, bool On, bool Reads);

/// <summary>앱에서 더한 MCP 서버 한 줄 — env · headers는 이름만 (Command는 AppMcpStore.Describe).</summary>
public sealed record AppMcpJson(string Name, string Transport, string Command, int Rooms, IReadOnlyList<string> Secrets, bool AlwaysOn);

public sealed record McpImportJson(string Scope, string Name, string Command, bool Added);

/// <summary>설정 "연결" 탭.</summary>
public sealed record ConnectJson(IReadOnlyList<CliToolJson> Tools, bool ToolsBusy, DateTimeOffset? ToolsCheckedAt, CliUpdateJson? LastUpdate,
    IReadOnlyList<PathJson> Paths, string? PathsError, CliJson Cli, AgyJson Agy,
    string? CodexError, string? CodexExe, IReadOnlyList<string> CodexModels, IReadOnlyList<CodexFolderJson> CodexFolders,
    string? OutsideError, string? OutsideGeminiOff, IReadOnlyList<OutsideFolderJson> OutsideFolders,
    string? McpError, IReadOnlyList<string> McpWarnings, IReadOnlyList<AppMcpJson> Mcp, IReadOnlyList<McpImportJson> Imports);

/// <summary>상태 하나의 표정 — Tag는 저장한 스티커(없으면 null).</summary>
public sealed record FaceRowJson(string Name, string Label, string? Tag, string DefaultName, string? Url);

/// <summary>스티커 팩 카드 하나 — Value가 비면 기본. Note는 그림 수나 못 쓰는 까닭, Url은 '쉼' 표정 그림(없으면 null).</summary>
public sealed record PackJson(string Value, string Label, string? Note, string? Url);

/// <summary>설정 "꾸미기" 탭. Packs가 비면 팩 폴더가 없다.</summary>
public sealed record DecorJson(string Pack, IReadOnlyList<PackJson> Packs, IReadOnlyList<FaceRowJson> Faces, IReadOnlyList<string> Tags);

/// <summary>설정 "데이터" 탭 — 지금 백업하면 담길 것.</summary>
public sealed record DataJson(int Files, int Sessions, long Bytes, int RunningRooms);

/// <summary>
/// 설정 왼쪽 분류에 보일 지금 상태 — 설정을 열 때마다 받으므로 가벼운 것만 (폴더 훑기 · 백업 크기 계산 · 실행 파일 찾기 없음).
/// …Warns는 그 분류에서 봐야 할 것의 수 (claude CLI 확인은 화면이 방 목록 칸의 값으로 더한다. agy 설정 검사 · 중계 폴더는 파일을 쓰고 훑는 일이라 세지 않는다 — 연결 탭의 카드에서만). Phones는 등록한 기기 수, 폰 입구가 닫혀 있으면 null.
/// </summary>
public sealed record SettingsSummaryJson(string Theme, bool NotifyBody, string Pack, int Workspaces, int Unity, bool AsksOutside, int Mcp, int? Phones, int GeneralWarns, int WorkWarns, int ConnectWarns);

/// <summary>React 설정 화면의 JSON — 탭마다 따로 받는다. 계산과 바꾸기는 Settings.cshtml.cs (바꾸기의 답은 <see cref="JsonPosts"/>).</summary>
public sealed partial class SettingsModel
{
    private JsonResult Json(object value)
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(value, JsonSerializerOptions.Web);
    }

    public override void OnPageHandlerExecuted(PageHandlerExecutedContext context) => JsonPosts.Answer(context, () => Error, code =>
    {
        Done = code;
        return (DoneText, code switch
        {
            "cli" => Cli.LastTest is { Passed: false },
            "cli-updated" => CliTools.LastUpdate is { Ok: false },
            _ => false,
        });
    });

    public IActionResult OnGetSummaryJson()
    {
        var (saved, o, state) = (profiles.Store, options.Value, AgyState);
        static int Count(params ReadOnlySpan<bool> bad)
        {
            var n = 0;
            foreach (var b in bad) if (b) n++;
            return n;
        }
        return Json(new SettingsSummaryJson(saved.Theme(), saved.NotifyBody(), packs.Name(saved.StickerPack()), o.AllWorkspaces.Count(), o.AllUnityProjects.Count(), AppWrites?.Ask ?? true,
            o.AppMcp?.All().Count ?? 0, PhoneAddress is null ? null : remoteDevices.All().Count,
            Count(saved.LoadError is not null, o.IdleCompact?.LoadError is not null),
            Count(WorkspaceLoadError is not null, UnityLoadError is not null, o.UnityCheck?.LoadError is not null, AppWrites?.LoadError is not null),
            Count(entrance.Closed is not null, remoteDevices.LoadError is not null, McpLoadError is not null, o.AppPaths?.LoadError is not null, codexSettings.LoadError is not null, (outsideSettings.LoadError ?? outsideReads.LoadError) is not null,
                AgyLoadError is not null || state.Enabled && agy.LastVersion is { } v && !AgyRelay.Verified(state, v))));
    }

    public IActionResult OnGetGeneralJson()
    {
        FillProfiles();
        var saved = profiles.Store;
        return Json(new GeneralJson(saved.Theme(), [.. ProfileStore.Themes.Select(t => new OptionJson(t, ThemeName(t)))], saved.NotifyBody(), options.Value.IdleCompact?.On ?? false, options.Value.IdleCompact?.LoadError, saved.LoadError,
            [.. ProfileRows.Select(r =>
            {
                var p = saved.Get(r.Key);
                return new ProfileRowJson(r.Key, r.Label, r.DefaultName, p.Name, p.Color, profiles.ImageUrl(r.Key), profiles.Letter(r.Key, p.Name ?? r.DefaultName));
            })],
            ProfileStore.MaxNameChars, ProfileStore.MaxImageBytes / 1024,
            [.. SnippetList.Select(s => new SnippetJson(s.Name, s.Text))], Snippets.MaxName, Snippets.MaxText, Snippets.MaxCount));
    }

    public IActionResult OnGetWorkJson()
    {
        FillWork();
        return Json(new WorkJson(McpServer, WorkspaceLoadError, WorkspaceWarnings,
            [.. Workspaces.Select(w => new WorkspaceRowJson(w.Entry.Name, w.Entry.Path, w.Entry.FromConfig, w.Exists, w.Unusable, RepoAdder.McpState(w.Entry.Path, McpServer), w.McpCommand, w.HasHooks, w.Rooms))],
            AppWrites is { } writes ? new(writes.Ask, writes.LoadError, writes.LoadWarnings, writes.SavedFolders()) : null, profiles.Store.ChromeBrowser() ?? "",
            UnityCli, UnityLoadError, UnityWarnings,
            [.. UnityRows.Select(u => new UnityRowJson(u.Entry.Name, u.Entry.Path, u.Entry.FromConfig, u.Exists, u.Unusable, u.Rooms, u.Measure))],
            options.Value.UnityCheck?.On ?? false, options.Value.UnityCheck?.LoadError,
            [.. Rooms.Select(r => new RoomTitleJson(r.Room.Id, r.Room.Title, r.Title, r.Room.Workspace, RoomRules.LevelName(r.Room.Level)))]));
    }

    public IActionResult OnGetConnectJson()
    {
        FillMcp();
        return Json(new ConnectJson([.. CliTools.Tools.Select(t => ToolRow(t.Name, t.Label))], cliTools.Busy, cliTools.LastCheck?.At,
            cliTools.LastUpdate is { } u ? new(CliToolLabel(u.Tool), u.At, u.Install, u.Before, u.After, u.Ok, u.Output) : null,
            PathRows(), options.Value.AppPaths!.LoadError, CliRow(), AgyRow(),
            codexSettings.LoadError, CodexExe, [.. CodexModelList.Select(m => m.Name)],
            [.. AllWorkspaceList.Select(w => new CodexFolderJson(w.Name, CodexWorkspaces.Contains(w.Name, StringComparer.OrdinalIgnoreCase)))],
            outsideSettings.LoadError ?? outsideReads.LoadError, agy.WhyNotAsk(reads: AllWorkspaceList.Any(w => outsideSettings.Allowed(w.Name) && outsideReads.Allowed(w.Name))),
            [.. AllWorkspaceList.Select(w => new OutsideFolderJson(w.Name, outsideSettings.Allowed(w.Name), outsideSettings.Allowed(w.Name) && outsideReads.Allowed(w.Name)))],
            McpLoadError, McpWarnings, [.. McpRows.Select(m => new AppMcpJson(m.Name, m.Transport, m.Command, m.Rooms, m.Secrets, m.AlwaysOn))],
            [.. McpImports.Select(i => new McpImportJson(i.Scope, i.Name, AppMcpStore.Describe(i.Entry),
                McpRows.Any(m => string.Equals(m.Name, i.Name, StringComparison.OrdinalIgnoreCase))))]));
    }

    private CliToolJson ToolRow(string name, string label)
    {
        var paths = cliTools.CurrentPaths;
        var versions = cliTools.LastCheck?.Tools.GetValueOrDefault(name);
        var (command, whyNot) = CliTools.UpdateCommand(name, paths);
        var install = CliTools.Installs(name, paths);
        return new(name, label, paths.Exe(name), versions?.Installed, versions?.Latest,
            name == CliTools.Agy && versions?.Installed is { } agyInstalled && !AgyRelay.Verified(AgyState, agyInstalled), install,
            install && command is not null ? command.Display + (CliTools.InstallNote(name) is { } note ? "\n\n" + note : "") : null, whyNot);
    }

    private CliJson CliRow()
    {
        var cli = Cli;
        return new(cli.Seen, cli.Checked, cli.CheckedAt, cli.NeedsCheck, CliTestRunning,
            cli.LastTest is { } t ? new(t.At, t.Version, t.Passed, t.Error, [.. t.Steps.Select(s => new CliStepJson(s.Name, s.State, s.Detail))]) : null);
    }

    private AgyJson AgyRow()
    {
        var state = AgyState;
        var check = AgyChecked;
        var version = agy.LastVersion;
        var verified = AgyRelay.Verified(state, version);
        return new(state.Enabled, state.TelemetryOffAt is not null, AgyLoadError, options.Value.ResolveAgy(), version, verified,
            state.VerifiedVersion, state.VerifiedAt, agy.CurrentFolder, AgyRelayProblem, agy.RunModeFolder, agy.Busy, agy.CanaryGoing, agy.ArchiveCount, agy.RelaySettingsPath,
            check.Problems, check.RelayJson, agy.SettingsPath, check.Warnings, check.SuggestedJson, check.OpenSuggestion, state.LastCanary, !verified && agy.LastResult is { Passed: false } failed ? failed.Text : null); // 그 뒤 RND 사이클이 스스로 통과시켰을 수 있다
    }

    public IActionResult OnGetDecorJson()
    {
        var saved = profiles.Store;
        var pack = saved.StickerPack();
        var list = packs.List();
        var total = packs.Total();
        var shown = packs.Effective((string?)null);
        string? Picture(string? id) => faces.Url(Face.Idle, id);
        List<PackJson> options = list.Count == 0 && pack is null ? []
            : [new("", packs.DefaultName(), null, Picture(null)), .. list.Select(p => new PackJson(p.Id, p.Name, $"그림 {p.Files}/{total}", Picture(p.Id)))];
        if (pack is not null && list.All(p => p.Id != pack)) options.Add(new(pack, pack, "폴더 없음 — 기본으로 보임", null));
        return Json(new DecorJson(pack ?? "", options,
            [.. Enum.GetValues<Face>().Select(f => new FaceRowJson(f.ToString(), FaceCatalog.Label(f), saved.FaceTag(f), faces.DefaultName(f, shown), faces.Url(f, shown)))],
            faces.KnownTags));
    }

    public IActionResult OnGetDataJson()
    {
        var plan = BackupPlan;
        return Json(new DataJson(plan.Files.Count, plan.Sessions, plan.Bytes, RunningRooms));
    }
}
