using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HB.Chat;
using HB.Chat.Pages;
using HB.Orchestration.Shared;
using Microsoft.Extensions.DependencyInjection;
using static HB.Chat.Tests.ReactScreenTests;

namespace HB.Chat.Tests;

/// <summary>답 하나가 바꾼 파일과 줄 — 기록 · CLI 사본 · 지문을 진짜 모양(CLI 2.1.358)으로 만들어 처리기로 본다. 화면은 맨 아래.</summary>
public sealed class AnswerChangesTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private const string NoCopy = "고치기 전 사본이 없어 줄은 볼 수 없어요.", Changed = "그 뒤에 또 바뀌어 줄은 볼 수 없어요.";
    private readonly string _in = Guid.NewGuid().ToString("N")[..8]; // 작업 폴더를 같이 쓰는 시험끼리 이름이 겹치지 않게
    private string Ws(string name) => Path.Combine(app.Dir, "ws", _in, name);
    private string Rel(string name) => $"{_in}/{name}";

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Ws(name))!);
        File.WriteAllText(Ws(name), text);
        return Ws(name);
    }

    private static JsonObject Backup(string? copy) => new() { ["backupFileName"] = copy, ["version"] = 1 };

    /// <summary>말을 시작할 때의 사본들 (앞서 고친 파일).</summary>
    private static string Snapshot(params (string Path, string? Copy)[] files) => new JsonObject
    {
        ["type"] = "file-history-snapshot",
        ["snapshot"] = new JsonObject { ["trackedFileBackups"] = new JsonObject(files.Select(f => KeyValuePair.Create(f.Path, (JsonNode?)Backup(f.Copy)))) },
    }.ToJsonString();

    /// <summary>그 말에서 처음 고친 파일의 사본.</summary>
    private static string Delta(string path, string? copy) => new JsonObject { ["type"] = "file-history-delta", ["trackingPath"] = path, ["backup"] = Backup(copy) }.ToJsonString();

    private static string CopyName(int n, int version = 1) => $"{n:x16}@v{version}";

    private void Keep(Room room, string name, string text)
    {
        var folder = Path.Combine(app.Dir, "file-history", room.SessionId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private void Mark(Room room, int second, int commands, params FileMark[] files) =>
        new RoomUndo(() => Path.Combine(app.Dir, "data")).AddMark(room.Id, new TurnMark(ChatApp.Base.AddSeconds(second), files, commands));

    private static async Task<IReadOnlyList<TurnChangesJson>> AnswersAsync(AppClient client, Room room) =>
        (await client.GetAsync<AnswerChangesJson>($"/Room/{room.Id}?handler=AnswerChangesJson")).Answers;

    private static string DiffUrl(Room room, int line, string path) => $"/Room/{room.Id}?handler=AnswerDiffJson&line={line}&path={Uri.EscapeDataString(path)}";

    /// <summary>"안내|-뺀 줄|+더한 줄".</summary>
    private static async Task<string> DiffAsync(AppClient client, Room room, int line, string path)
    {
        var diff = await client.GetAsync<AnswerDiffJson>(DiffUrl(room, line, path));
        return string.Join('|', diff.Lines.Where(l => l.Kind is DiffKind.Add or DiffKind.Del).Select(l => l.Text).Prepend(diff.Note ?? ""));
    }

    [Fact]
    public async Task Lines_OfEachAnswer_FirstEdit_Again_New_Gone()
    {
        var a = Write("a.txt", "하나\n둘째\n셋\n");
        var made = Write("새 파일.txt", "새 글\n");
        var room = app.Room("답 둘",
            ChatApp.User("> 인용\n\n첫 말", 1), Snapshot(), Delta($"{_in}\\a.txt", CopyName(1)), ChatApp.Conductor("답", 2),
            ChatApp.User("명령만", 10), Snapshot((a, CopyName(1, 2))), ChatApp.Conductor("답", 11),
            ChatApp.User("셋째", 20), Snapshot((a, CopyName(1, 3))), Delta(made, null), Delta(Ws("gone.txt"), CopyName(3)), Delta(Ws("잠깐.txt"), null), ChatApp.Conductor("답", 21),
            ChatApp.User("아무것도", 30), ChatApp.Conductor("답", 31));
        Keep(room, CopyName(1), "하나\n둘\n");
        Keep(room, CopyName(1, 2), "하나\n둘째\n");
        Keep(room, CopyName(1, 3), "하나\n둘째\n");
        Keep(room, CopyName(3), "지울 글\n");
        Mark(room, 5, 0, new FileMark(a, Hash("하나\n둘째\n")));
        Mark(room, 15, 2);
        Mark(room, 25, 1, new FileMark(a, Hash("하나\n둘째\n셋\n")), new(made, Hash("새 글\n")), new(Ws("gone.txt"), RoomUndo.Gone), new(Ws("잠깐.txt"), RoomUndo.Gone));
        Mark(room, 35, 0);

        using var client = new AppClient(app);
        var answers = await AnswersAsync(client, room);
        Assert.Equal([(1, "첫 말", 0, 1), (5, "명령만", 2, 0), (8, "셋째", 1, 4)], answers.Select(x => (x.Line, x.Ask, x.Commands, x.Files.Count)));
        Assert.All(answers.SelectMany(x => x.Files), f => Assert.Null(f.Why));

        // 뒤에 또 바뀐 첫 답은 다음 말 앞에 뜬 사본에서 고친 뒤 글을 찾는다
        Assert.Equal("|-둘|+둘째", await DiffAsync(client, room, 1, Rel("a.txt")));
        Assert.Equal("|+셋", await DiffAsync(client, room, 8, Rel("a.txt")));
        Assert.Equal("새로 만든 파일이에요.|+새 글", await DiffAsync(client, room, 8, Rel("새 파일.txt")));
        Assert.Equal("지운 파일이에요.|-지울 글", await DiffAsync(client, room, 8, Rel("gone.txt")));
        Assert.Equal("이 답 안에서 만들었다가 지운 파일이에요.", await DiffAsync(client, room, 8, Rel("잠깐.txt")));

        // 그 답의 목록에 없는 경로는 읽지 않는다
        foreach (var (line, path) in new[] { (5, Rel("a.txt")), (1, Rel("새 파일.txt")), (99, Rel("a.txt")), (1, a), (1, "../data/rooms.json"), (1, "") })
            Assert.Equal(HttpStatusCode.NotFound, (await client.Http.GetAsync(DiffUrl(room, line, path))).StatusCode);

        // 마지막 답의 파일이 밖에서 바뀌면 줄을 지어내지 않는다
        File.WriteAllText(a, "딴 글\n");
        Assert.Equal(Changed, await DiffAsync(client, room, 8, Rel("a.txt")));
    }

    [Fact]
    public async Task Lines_WithoutUsableCopy_SayWhy()
    {
        string[] names = ["적힌 적 없음.txt", "사본 지워짐.txt", "이상한 이름.txt", "그림.png", "큰.txt", "그대로.txt", "커짐.txt", "잠김.txt"];
        foreach (var name in names) Write(name, "뒤\n");
        File.WriteAllBytes(Ws("그림.png"), [1, 0, 2]);
        var big = new string('a', AnswerChanges.MaxBytes + 1);
        File.WriteAllText(Ws("커짐.txt"), big);
        var room = app.Room("까닭", ChatApp.User("말", 1), Snapshot(), "{\"type\":\"file-history-delta\",\"trackingPath\":",
            Delta(Ws("사본 지워짐.txt"), CopyName(1)), Delta(Ws("이상한 이름.txt"), "../../../ws/.mcp.json"), Delta(Ws("그림.png"), CopyName(2)),
            Delta(Ws("큰.txt"), CopyName(3)), Delta(Ws("그대로.txt"), CopyName(4)), Delta(Ws("커짐.txt"), CopyName(4)), Delta(Ws("잠김.txt"), CopyName(4)), ChatApp.Conductor("답", 2));
        Keep(room, CopyName(2), "x");
        Keep(room, CopyName(3), big);
        Keep(room, CopyName(4), "뒤\n");
        Mark(room, 5, 0, [.. names.Select(n => new FileMark(Ws(n), n == "그림.png" ? Convert.ToHexString(SHA256.HashData([1, 0, 2])) : n == "커짐.txt" ? Hash(big) : Hash("뒤\n")))]);

        using var held = new FileStream(Ws("잠김.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var client = new AppClient(app);
        Assert.Equal(8, Assert.Single(await AnswersAsync(client, room)).Files.Count);
        Assert.Equal([NoCopy, NoCopy, NoCopy, "글 파일이 아니라 줄은 보이지 않아요.", "파일이 커서 줄은 보이지 않아요.", "바뀐 줄이 없어요.", "파일이 커서 줄은 보이지 않아요.", "지금 파일을 읽지 못해 줄은 볼 수 없어요."],
            await Task.WhenAll(names.Select(n => DiffAsync(client, room, 1, Rel(n)))));
    }

    [Fact]
    public async Task Files_NamesOnly_OutsideSecretAgentLink()
    {
        var outside = Path.Combine(app.Dir, "밖-" + _in);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "o.txt"), "뒤\n");
        Write("agent.txt", "뒤\n");
        Write(".env", "KEY=1\n");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", Ws("link"), outside]) { CreateNoWindow = true, UseShellExecute = false })!) p.WaitForExit();
        string[] paths = [Path.Combine(outside, "o.txt"), Ws(".env"), Ws("agent.txt"), Ws("link\\o.txt")];
        var room = app.Room("이름만", [ChatApp.User("말", 1), .. paths.Select((p, i) => Delta(p, CopyName(i + 1))), ChatApp.Conductor("답", 2)]);
        for (var i = 1; i <= paths.Length; i++) Keep(room, CopyName(i), "앞\n");
        Mark(room, 5, 0, [.. paths.Select(p => new FileMark(p, Hash(File.ReadAllText(p)), Agent: p.EndsWith("agent.txt")))]);

        using var client = new AppClient(app);
        var files = Assert.Single(await AnswersAsync(client, room)).Files;
        Assert.Equal(4, files.Count);
        foreach (var (path, why) in new[] { (paths[0], "작업 폴더 밖"), (Rel(".env"), "비밀"), (Rel("agent.txt"), "서브에이전트"), (Rel("link/o.txt"), "링크") })
        {
            Assert.Contains(why, Assert.Single(files, f => f.Path == path).Why);
            var diff = await client.GetAsync<AnswerDiffJson>(DiffUrl(room, 1, path));
            Assert.Empty(diff.Lines);
            Assert.Contains(why, diff.Note);
        }
    }

    /// <summary>백그라운드 일이 끝나 이어진 턴도, 도는 턴에 끼어든 말 뒤도 같은 답이다 — 고치기 전은 첫 턴의 것, 고친 뒤는 마지막 턴의 것.</summary>
    [Fact]
    public async Task FollowUpTurn_AndSteeredWords_AreOneAnswer()
    {
        var a = Write("a.txt", "3\n");
        var room = app.Room("이어짐", ChatApp.User("말", 1), Snapshot(), Delta(a, CopyName(1)), ChatApp.Conductor("답", 2), ChatApp.Conductor("이어서", 8));
        Keep(room, CopyName(1), "1\n");
        Mark(room, 5, 1, new FileMark(a, Hash("2\n")));
        Mark(room, 9, 1, new FileMark(a, Hash("3\n")));
        using var client = new AppClient(app);
        var one = Assert.Single(await AnswersAsync(client, room));
        Assert.Equal((1, 2, 1), (one.Line, one.Commands, one.Files.Count));
        Assert.Equal("|-1|+3", await DiffAsync(client, room, 1, Rel("a.txt")));

        // 그 사이 서브에이전트도 고쳤으면 그 줄은 사본에 이미 들어 있어 빠질 수 있다
        var mixed = app.Room("섞임", ChatApp.User(new string('가', 79) + "😀끝", 1), Snapshot(), Delta(a, CopyName(1)), ChatApp.Conductor("답", 2));
        Keep(mixed, CopyName(1), "1\n");
        Mark(mixed, 5, 0, new FileMark(a, Hash("2\n"), Agent: true));
        Mark(mixed, 9, 0, new FileMark(a, Hash("3\n")));
        Assert.Equal(new string('가', 79) + "…", Assert.Single(await AnswersAsync(client, mixed)).Ask);
        Assert.Equal("서브에이전트도 고친 파일이라 그 줄은 빠졌을 수 있어요.|-1|+3", await DiffAsync(client, mixed, 1, Rel("a.txt")));

        var steered = new JsonObject
        {
            ["type"] = "attachment", ["uuid"] = "a1", ["timestamp"] = ChatApp.Base.AddSeconds(3).ToString("O"),
            ["attachment"] = new JsonObject { ["type"] = "queued_command", ["prompt"] = "끼어듦", ["commandMode"] = "prompt" },
        }.ToJsonString();
        var other = app.Room("끼어듦", ChatApp.User("말", 1), Snapshot(), Delta(a, CopyName(1)), steered, ChatApp.Conductor("답", 4));
        Keep(other, CopyName(1), "1\n");
        Mark(other, 5, 0, new FileMark(a, Hash("3\n")));
        var answer = Assert.Single(await AnswersAsync(client, other));
        Assert.Equal("끼어듦", answer.Ask);
        Assert.Equal("|-1|+3", await DiffAsync(client, other, answer.Line, Rel("a.txt")));
    }

    /// <summary>.hbchatignore는 저장소에 없는 파일만 숨긴다 (변경 탭과 같게). 이름의 대소문자 · 글롭 글자는 상관없다.</summary>
    [Fact]
    public async Task HiddenFiles_AreCounted_NotNamed()
    {
        using var own = new ChatApp(); // 저장소인지는 잠깐 기억해 둔다 — 다른 시험이 먼저 물은 폴더는 쓰지 않는다
        var ws = Path.Combine(own.Dir, "ws");
        TestGit.Init(ws);
        File.WriteAllText(Path.Combine(ws, ".hbchatignore"), "숨김*/\n!숨김?2?/\n");
        File.WriteAllText(Path.Combine(ws, ".gitignore"), "*.gone\n"); // 저장소의 무시 규칙은 상관없다
        string[] paths = [Path.Combine(ws, "숨김[1]", "A.txt"), Path.Combine(ws, "숨김[1]", "tracked.txt"), Path.Combine(ws, "보임.txt")];
        Directory.CreateDirectory(Path.GetDirectoryName(paths[0])!);
        foreach (var path in paths) File.WriteAllText(path, "글\n");
        var dropped = Path.Combine(ws, "숨김[1]", "추적하다 지움.txt");
        File.WriteAllText(dropped, "글\n");
        TestGit.Run(ws, "add", "-f", "--", ":(literal)숨김[1]/tracked.txt", ":(literal)숨김[1]/추적하다 지움.txt");
        File.Delete(dropped);
        var room = own.Room("숨김", ChatApp.User("말", 1), ChatApp.Conductor("답", 2));
        string[] marked = [Path.Combine(ws, "숨김[1]", "a.TXT"), paths[1], paths[2], dropped, Path.Combine(ws, "숨김[1]", "지움.gone"), Path.Combine(ws, "숨김[2]", "지움.txt"), Path.Combine(ws, "지움.gone")];
        new RoomUndo(() => Path.Combine(own.Dir, "data")).AddMark(room.Id, new TurnMark(ChatApp.Base.AddSeconds(5), [.. marked.Select(p => new FileMark(p, Hash("글\n")))], 0));

        using var client = new AppClient(own);
        var answer = Assert.Single(await AnswersAsync(client, room));
        Assert.Equal(new[] { "보임.txt", "숨김[1]/tracked.txt", "숨김[1]/추적하다 지움.txt", "숨김[2]/지움.txt", "지움.gone" }.Order(), answer.Files.Select(f => f.Path).Order());
        Assert.Equal(2, answer.Hidden);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Http.GetAsync(DiffUrl(room, 1, "숨김[1]/a.TXT"))).StatusCode);
    }

    // ---- 화면 ----

    [ReactFact]
    public async Task Screen_FromAnswerToLines_AndBack()
    {
        var hub = app.Services.GetRequiredService<RoomHub>();
        var room = app.Room("바꾼 것");
        var name = $"edit-{_in}.txt";
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, "#text");
        const string made = "document.querySelector('.answer-acts .made')";
        Assert.Null(hub.Send(room.Id, $"edit {name}=하나"));
        await page.WaitForAsync($"{made}?.textContent === '바꾼 파일 1개'", "첫 답", ChatPage.TurnWait);
        Assert.Null(hub.Send(room.Id, $"edit {name}=둘"));
        await page.WaitForAsync($"{made}?.textContent === '바꾼 파일 1개' && document.querySelectorAll('.history .msg.user').length === 2", "둘째 답", ChatPage.TurnWait);

        await page.EvalAsync($"{made}.click()");
        const string pick = "document.querySelector('.answer-pick')";
        await page.WaitForAsync($"{pick}?.selectedOptions[0].textContent.endsWith('edit {name}=둘') && {pick}.options.length === 3", "변경 탭이 그 답으로");
        await page.EvalAsync($"document.querySelector('[data-answer-file=\"{name}\"]').click()");
        const string lines = "[...document.querySelectorAll('.answer-diff .dl .code')].map(c => c.textContent)";
        await page.WaitForAsync($"{lines}.includes('-하나') && {lines}.includes('+둘')", "줄");
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, "answer-changes.png"));

        // 앞의 답 → 저장소 전체. 고른 뒤 다시 눌러도 열린다
        const string choose = "((i) => { const s = document.querySelector('.answer-pick'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, s.options[i].value); s.dispatchEvent(new Event('change', { bubbles: true })); })";
        await page.EvalAsync($"{choose}(2)");
        await page.WaitForAsync($"{pick}.selectedIndex === 2 && !!document.querySelector('[data-answer-file]')", "앞의 답");
        await page.EvalAsync($"{choose}(0)");
        await page.WaitForAsync($"{pick}.selectedIndex === 0 && !document.querySelector('[data-answer-file]')", "저장소 전체");
        await page.EvalAsync($"{made}.click()");
        await page.WaitForAsync($"{pick}.selectedIndex === 1 && !!document.querySelector('[data-answer-file]')", "다시 그 답");
        page.AssertNoErrors();

        await using var mini = await browser.OpenAsync(app.NewUrl($"/Room/{room.Id}?view=mini"), 420, 700, "#text");
        await mini.WaitForAsync("document.querySelectorAll('.answer-acts button').length === 3", "미니 창에는 다시 묻기만");
        mini.AssertNoErrors();
    }

    /// <summary>답 글 없이 멈춘 턴은 내 말 아래에 단추가 붙고, 펴 둔 줄은 답이 이어지면 새로 받는다.</summary>
    [ReactFact]
    public async Task Screen_StoppedTurn_AndOpenLinesFollow()
    {
        var hub = app.Services.GetRequiredService<RoomHub>();
        var a = Write("a.txt", "2\n");
        var room = app.Room("멈춤", ChatApp.User("고쳐", 1), Snapshot(), Delta(a, CopyName(1)));
        Keep(room, CopyName(1), "1\n");
        Mark(room, 5, 0, new FileMark(a, Hash("2\n")));
        await using var page = await browser.OpenAsync(app.NewUrl("/Room/" + room.Id), 1440, 900, "#text");
        await page.WaitForAsync("document.querySelector('.msg.user .answer-acts')?.textContent === '바꾼 파일 1개'", "내 말 아래");
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, "answer-stopped.png"));
        await page.EvalAsync("document.querySelector('.answer-acts .made').click()");
        await page.WaitForAsync("document.querySelector('[data-answer-file]')", "변경 탭");
        await page.EvalAsync("document.querySelector('[data-answer-file]').click()");
        const string lines = "[...document.querySelectorAll('.answer-diff .dl:is(.add, .del) .code')].map(c => c.textContent).join('|')";
        await page.WaitForAsync($"{lines} === '-1|+2'", "줄");

        Write("a.txt", "3\n");
        Mark(room, 9, 0, new FileMark(a, Hash("3\n")));
        Assert.Null(hub.Send(room.Id, "say 1"));
        await page.WaitForAsync($"{lines} === '-1|+3'", "이어진 답의 줄", ChatPage.TurnWait);
        page.AssertNoErrors();
    }
}
