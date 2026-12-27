using System.Net.Http.Json;
using System.Runtime.InteropServices;

namespace HB.Chat.Desktop;

/// <summary>빠른 질문(방 없이 바로 묻기)을 여는 데 쓰는 서버 요청. 못 하면 까닭이 든 예외.</summary>
public sealed class QuickAsk(Uri chatUrl, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient _http = new(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(30) }; // 큰 화면 그림도 올린다

    private sealed record FolderList(IReadOnlyList<string>? Folders);
    private sealed record PostToken(string? Token);
    private sealed record Opened(string? Id);
    private sealed record Attached(string? Name);

    /// <summary>열 수 있는 작업 폴더 — 맨 앞이 마지막에 본 방의 폴더.</summary>
    public async Task<IReadOnlyList<string>> FoldersAsync(string? lastRoom, CancellationToken ct) =>
        (await _http.GetFromJsonAsync<FolderList>(new Uri(chatUrl, "/?handler=QuickFoldersJson" + (lastRoom is null ? "" : "&room=" + lastRoom)), ct))?.Folders ?? [];

    /// <summary>그 폴더의 빠른 질문 방 ID.</summary>
    public async Task<string> OpenAsync(string folder, CancellationToken ct) =>
        (await PostAsync<Opened>("/?handler=Quick", new StringContent(folder), "workspace", null, ct)).Id is { } id && MainForm.IsRoomId(id)
            ? id : throw new InvalidOperationException("서버가 방을 알려 주지 않았어요.");

    /// <summary>찍은 그림을 그 방의 첨부로 올린다. 저장된 이름을 준다.</summary>
    public async Task<string> AttachAsync(string room, byte[] png, CancellationToken ct) =>
        (await PostAsync<Attached>($"/Room/{room}?handler=Attach", new ByteArrayContent(png), "file", "capture.png", ct)).Name
            ?? throw new InvalidOperationException("그림을 올리지 못했어요.");

    private async Task<T> PostAsync<T>(string path, HttpContent value, string name, string? file, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        if (file is null) form.Add(value, name);
        else form.Add(value, name, file);
        form.Add(new StringContent((await _http.GetFromJsonAsync<PostToken>(new Uri(chatUrl, "/v2/token"), ct))?.Token ?? ""), "__RequestVerificationToken");
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(chatUrl, path)) { Content = form };
        req.Headers.Add("Origin", chatUrl.GetLeftPart(UriPartial.Authority)); // 서버는 같은 출처의 요청만 받는다
        using var res = await _http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var why = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(why.Length is > 0 and < 300 ? why : $"서버가 거절했어요 ({(int)res.StatusCode}).");
        }
        return await res.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidOperationException("서버의 답을 읽지 못했어요.");
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>작업 폴더를 고르는 메뉴 (마우스 옆, 키보드로도).</summary>
internal sealed class FolderMenu : IDisposable
{
    /// <summary>메뉴의 키보드를 받을 숨은 창 — 큰 창을 앞으로 부르면 하던 일을 가린다 (트레이 아이콘의 메뉴도 이렇게 한다).</summary>
    private readonly NativeWindow _owner = new();

    public FolderMenu() => _owner.CreateHandle(new CreateParams());

    /// <summary>고른 폴더. 그만두면 null. 하나뿐이면 묻지 않는다.</summary>
    public async Task<string?> PickAsync(IReadOnlyList<string> folders)
    {
        if (folders.Count == 1) return folders[0];
        using var menu = new ContextMenuStrip { ShowImageMargin = false };
        foreach (var folder in folders) menu.Items.Add(new ToolStripMenuItem(folder.Replace("&", "&&")) { Tag = folder });
        var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        menu.ItemClicked += (_, e) => picked.TrySetResult((string?)e.ClickedItem?.Tag); // 닫힘보다 먼저 온다
        menu.Closed += (_, _) => picked.TrySetResult(null);
        ForegroundWindow.Set(_owner.Handle);
        menu.Show(Cursor.Position);
        menu.Items[0].Select();
        return await picked.Task;
    }

    public void Dispose() => _owner.DestroyHandle();
}

/// <summary>앞에 있는 창을 기억했다가 그만두면 돌려준다.</summary>
internal static class ForegroundWindow
{
    public static IntPtr Now => GetForegroundWindow();

    public static void Set(IntPtr window) => SetForegroundWindow(window);

    /// <summary>하던 창을 다시 앞으로. 그 사이 사용자가 다른 프로그램을 눌렀으면 두고 건드리지 않는다.</summary>
    public static void GiveBack(IntPtr window)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        if (process is 0 || process == Environment.ProcessId) SetForegroundWindow(window);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
}
