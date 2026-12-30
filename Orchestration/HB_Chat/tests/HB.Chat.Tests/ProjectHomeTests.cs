using HB.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace HB.Chat.Tests;

/// <summary>프로젝트가 기본 화면: 방 목록의 폴더 묶음과 새 방 화면. 폰은 <see cref="ReactPhoneTests"/>.</summary>
public sealed class ProjectHomeTests(ChatApp app, ChatBrowser browser) : IClassFixture<ChatApp>, IClassFixture<ChatBrowser>
{
    private Task<ChatPage> OpenAsync(string path) => browser.OpenAsync(app.NewUrl(path), 1440, 900, ".hdr-title");
    private static string Row(Room r) => $"document.querySelector('[data-room=\"{r.Id}\"]')";

    private static async Task ShotAsync(ChatPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("HB_SHOTS") is { } shots) await page.ScreenshotAsync(Path.Combine(shots, name + ".png"));
    }

    [ReactFact]
    public async Task List_FolderOpensProject_AndFoldsFinishedWorkers()
    {
        var plain = app.Store.Create("ToolWithCS", PermissionLevel.Command, "opus", "프로젝트 없는 폴더의 방");
        var project = app.Store.Create("ws", PermissionLevel.App, "opus", "목록 프로젝트", shape: r => r with { Project = true });
        Room Sub(string title, RoomReportKind? kind, params string[] lines)
        {
            var room = app.Room(title, lines);
            return app.Store.Update(room.Id, r => r with { IsSub = true, Lead = project.Id, Report = kind is { } k ? new("r1", k, "보고", ChatApp.Base.AddSeconds(5)) : null })!;
        }
        var working = Sub("일하는 방", null);
        var blocked = Sub("막힌 방", RoomReportKind.Blocked);
        var done = Sub("끝난 방", RoomReportKind.Done, ChatApp.User("해 줘", 1));
        var merged = Sub("합친 방", RoomReportKind.Merged, ChatApp.User("해 줘", 1));
        var again = Sub("더 받은 방", RoomReportKind.Done, ChatApp.User("해 줘", 1), ChatApp.User("하나 더", 9));
        app.Store.Update(again.Id, r => r with { AskedAt = ChatApp.Base.AddSeconds(9) });
        var newer = app.Store.Create("ws", PermissionLevel.Command, "opus", "따로 연 새 방");

        await using var page = await OpenAsync("/Room/" + plain.Id);
        await page.WaitForAsync($"{Row(working)} && {Row(newer)}", "방 목록");
        Assert.Equal(project.Id, await page.EvalAsync<string>("document.querySelector('[data-ws=ws] [data-room]').dataset.room")); // 더 새 방이 있어도 맨 위
        Assert.True(await page.EvalAsync<bool>($"!!{Row(blocked)} && !!{Row(again)} && !{Row(done)} && !{Row(merged)}"));
        Assert.Equal(("작업방 3", "끝난 작업방 2"), (await page.EvalAsync<string>($"document.querySelector('[data-subs=\"{project.Id}\"]').textContent"), await page.EvalAsync<string>("document.querySelector('[data-finished]').textContent")));
        await ShotAsync(page, "project-list");
        await ReactScreenTests.ClickAsync(page, "[data-finished]");
        await page.WaitForAsync($"{Row(done)} && {Row(merged)}", "끝난 작업방을 폄");

        await ReactScreenTests.ClickAsync(page, "[data-ws=ws] .ws-fold");
        await page.WaitForAsync($"!{Row(project)} && !{Row(working)} && !{Row(done)}", "폴더를 접음");
        Assert.Equal("/Room/" + plain.Id, await page.EvalAsync<string>("location.pathname")); // 접기는 방을 열지 않는다
        await ReactScreenTests.ClickAsync(page, "[data-ws=ws] .ws-head a");
        await page.WaitForAsync($"location.pathname === '/Room/{project.Id}' && document.querySelector('.hdr-title').textContent === '목록 프로젝트'", "프로젝트를 엶");
        await ReactScreenTests.ClickAsync(page, "[data-ws=toolwithcs] .ws-head"); // 프로젝트가 없는 폴더는 접기만
        await page.WaitForAsync($"!{Row(plain)}", "접음");

        // 고르는 동안에는 폴더 이름을 눌러도 방을 열지 않는다
        await ReactScreenTests.ClickAsync(page, ".list-tools .link", "고르기");
        await page.WaitForAsync("document.querySelector('.picking') && !document.querySelector('.ws-head a')", "고르기");
        page.AssertNoErrors();
    }

    [ReactFact]
    public async Task NewRoom_OffersProjectFirst_ThenOpensTheSameOne()
    {
        await using var page = await OpenAsync("/?workspace=ToolWithCS");
        await page.WaitForAsync("document.querySelector('.project-box .btn')?.textContent === '프로젝트 만들기'", "프로젝트 먼저");
        Assert.True(await page.EvalAsync<bool>("!!(document.querySelector('.project-box').compareDocumentPosition(document.querySelector('[name=title]')) & Node.DOCUMENT_POSITION_FOLLOWING) && document.querySelector('.card-form').textContent.includes('따로 방 만들기')"));
        await using var again = await OpenAsync("/?workspace=ToolWithCS"); // 만들기 전에 열어 둔 다른 창
        await again.WaitForAsync("document.querySelector('.project-box .btn')?.textContent === '프로젝트 만들기'", "아직 없음");
        Assert.Contains("push는 하지 않아요", await page.EvalAsync<string>("document.querySelector('.project-box').textContent"));
        await ShotAsync(page, "project-new");
        await ReactScreenTests.ClickAsync(page, ".project-box .btn", "프로젝트 만들기");
        await page.WaitForAsync("document.querySelector('.hdr-title').textContent === 'ToolWithCS 프로젝트'", "만든 프로젝트");
        var made = Assert.Single(app.Store.All(), r => r is { ProjectOn: true, Workspace: "ToolWithCS" });
        Assert.Equal((PermissionLevel.App, "medium"), (made.Level, made.Effort));

        await again.WaitForAsync("document.querySelector('.project-box .btn')?.textContent === '프로젝트 열기'", "있으면 열기");
        await ReactScreenTests.ClickAsync(again, ".project-box .btn", "프로젝트 열기");
        await again.WaitForAsync($"location.pathname === '/Room/{made.Id}'", "그 프로젝트");
        // 다른 창에 남은 옛 화면에서 만들기를 눌러도 하나다
        using var client = new AppClient(app);
        Assert.Equal(made.Id, (await client.DoneAsync("/?handler=Project", ("workspace", "toolwithcs"))).Id);
        Assert.Single(app.Store.All(), r => r is { ProjectOn: true, Workspace: "ToolWithCS" });
        page.AssertNoErrors();
        app.Store.Update(made.Id, r => r with { Project = false }); // 옆 시험은 이 폴더에 프로젝트가 없다고 본다
    }
}
