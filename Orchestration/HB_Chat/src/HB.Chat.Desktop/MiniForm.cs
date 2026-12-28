using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;

namespace HB.Chat.Desktop;

/// <summary>
/// 미니 창 (시안 C): 화면 구석 항상 위 작은 창. 같은 방 화면을 `?view=mini` 작은 배치로 띄운다 —
/// 표정 · 상태 글 · 말풍선 · 승인 카드 · 입력칸이 그대로 동작한다 (서버 로직 없음). WebView2 규칙은 큰 창과 같다(MainForm이 설정).
/// 방 고르기("자동" = 승인 기다림 방 → 가장 최근 활동 방, 아니면 고정) · 큰 창에서 열기는 화면의 머리줄이 메시지로 부탁하고, 지금 고정은 이 창이 화면에 알린다. 닫기(X)는 숨김.
/// </summary>
public sealed class MiniForm : Form
{
    public static readonly Size StartSize = new(380, 560), MinSizeMini = new(300, 320);

    private readonly Uri _chatUrl;
    private readonly string _placementPath;
    private IReadOnlyList<RoomState> _given = [], _last = []; // 받은 목록 · 거기서 빠른 질문을 뺀 것
    private readonly HashSet<string> _quick = [];
    private bool _appClosing, _dark;

    private readonly MiniChoice _choice = new();

    private readonly MiniTrip _trip = new();

    /// <summary>지금 띄운 방 — 미니 화면의 실제 주소를 따라간다 (SourceChanged).</summary>
    public string? Current { get; private set; }

    public WebView2 View { get; } = new() { Dock = DockStyle.Fill };

    /// <summary>"큰 창에서 열기" — 지금 방을 큰 창으로.</summary>
    public event Action<string?>? OpenInMain;

    public MiniForm(Uri chatUrl, string placementPath)
    {
        _chatUrl = chatUrl;
        _placementPath = placementPath;
        Text = "HB Chat 미니";
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        TopMost = true;
        ShowInTaskbar = false;
        MinimumSize = MinSizeMini;
        Size = StartSize;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        if (WindowPlacement.Load(_placementPath)?.FitTo(Screen.AllScreens.Select(s => s.WorkingArea), MinSizeMini) is { } p) Bounds = p.Bounds;

        // 쓰는 중이라 미룬 자동 전환은 미니 창에서 나갈 때 다시 본다
        Deactivate += (_, _) => Follow();
        Controls.Add(View);
    }

    /// <summary>WebView2 설정이 끝난 뒤 (큰 창이 부름): 미니 화면이 다른 주소로 가면 따라간다.</summary>
    public void Attach()
    {
        var core = View.CoreWebView2;
        core.Settings.IsWebMessageEnabled = true; // 이 창만 — 머리줄의 부탁 둘. 큰 틀에서 온 것만 여기로 온다
        core.WebMessageReceived += (_, e) => Receive(e.Source, e.WebMessageAsJson);
        core.DOMContentLoaded += (_, _) => TellPin(); // 새로 읽은 화면은 고정을 모른다
        core.SourceChanged += (_, _) => OnSource(core.Source);
        core.NavigationStarting += (_, e) => _trip.Started(MainForm.RoomIdOf(e.Uri, _chatUrl), e.NavigationId);
        // 취소된 이동은 앞 화면이 그대로 있다 — 지금 방을 실제 주소로 되돌린다
        core.NavigationCompleted += (_, e) => { if (_trip.Failed(e.NavigationId)) Current = MainForm.RoomIdOf(core.Source, _chatUrl); };
    }

    /// <summary>
    /// 미니 화면 주소가 바뀜: 방 주소면 그 방을 지금 방으로, ?view=mini가 빠졌으면(오류 때 다시 열기 등) 붙여 다시 연다.
    /// 방이 아닌 채팅 주소(목록 등)로 갔으면 지금 방으로 되돌린다.
    /// </summary>
    private void OnSource(string? source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var u) || !NavigationPolicy.SameOrigin(u, _chatUrl)) return;
        if (MainForm.RoomIdOf(source, _chatUrl) is { } id)
        {
            if (!_trip.Reached(id)) return;
            if (id != Current)
            {
                Current = id;
                if (_quick.Contains(id)) _choice.Held = id; // 목록에 없는 방이라 옮겨 간 방으로 두면 없어진 것으로 본다
                else _choice.Move(id, _last);
                TellPin(); // 고정이 옮겨 갔을 수 있다
            }
            if (!u.Query.Contains("view=mini", StringComparison.OrdinalIgnoreCase)) ShowRoom(id);
        }
        else if (QuickNow is not null)
        {
            LeaveDeleted();
            Follow();
        }
        else if (Current is { } back) ShowRoom(back);
    }

    /// <summary>보던 빠른 질문을 지웠다 — 붙잡기를 풀어 다른 방을 고르게 한다.</summary>
    private void LeaveDeleted()
    {
        _choice.Held = null;
        Current = null;
    }

    /// <summary>지금 보는 방이 빠른 질문이면 그 방.</summary>
    private string? QuickNow => Current is { } id && _quick.Contains(id) ? id : null;

    /// <summary>방 목록이 바뀌었을 때 (UI 스레드).</summary>
    public void UpdateRooms(IReadOnlyList<RoomState> rooms)
    {
        if (!ReferenceEquals(rooms, _given)) // 창을 열 때는 같은 목록을 다시 준다
        {
            // 앞 목록에 있던 것만 — 방금 만든 것은 아직 목록에 없다. 빈 목록은 서버를 다시 켜는 중일 수 있다
            if (QuickNow is { } quick && rooms.Count > 0 && _given.Any(r => r.Id == quick) && rooms.All(r => r.Id != quick)) LeaveDeleted();
            _given = rooms;
            _last = [.. rooms.Where(r => r.Listed)];
            _quick.Clear();
            _quick.UnionWith(rooms.Where(r => r.Quick).Select(r => r.Id));
            _choice.KeepPin(_last);
        }
        TellPin();
        Follow();
    }

    /// <summary>머리줄의 부탁. 앱 화면이 보낸 것만 받고, 모양이 틀리면 버린다. 고른 방으로 가는 것은 화면이 하고(다시 읽지 않는다), 자동이면 갈 방을 여기서 고른다.</summary>
    internal void Receive(string? source, string? json)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var from) || !NavigationPolicy.SameOrigin(from, _chatUrl) || MiniMessage.Parse(json) is not { } ask) return;
        if (ask.OpenMain)
        {
            OpenInMain?.Invoke(Current);
            return;
        }
        if (ask.RoomId is { } picked) _quick.Remove(picked); // 고르는 목록에는 빠른 질문이 없다 — 막 방으로 만들어 이 창만 아직 모르는 것
        _choice.Pin(ask.RoomId, ask.RoomId is null || _last.Any(r => r.Id == ask.RoomId));
        if (ask.RoomId is null && MiniRoom.Next(_last, null, null) is { } id && id != Current) ShowRoom(id);
        TellPin();
    }

    /// <summary>지금 고정한 방을 화면에 알린다 (null = 자동).</summary>
    private void TellPin()
    {
        try
        {
            View.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "pinned", roomId = _choice.Pinned }));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // 화면 엔진이 끝났다 — 다시 읽으면 그때 알린다
        }
    }

    /// <summary>자동 · 고정 규칙으로 방을 바꾼다. 미니 창에서 쓰는 중(앞 창)이면 바꾸지 않는다 — 처음 띄울 때는 바꾼다.</summary>
    private void Follow()
    {
        if (Current is not null && ActiveForm == this) return;
        if (_choice.Next(_last, Current, Visible) is not { } next) return;
        ShowRoom(next);
    }

    /// <param name="shot">입력칸에 붙일 찍은 그림 — 그 방에 올린 첨부의 이름.</param>
    public void ShowRoom(string id, string? shot = null)
    {
        if (!MainForm.IsRoomId(id) || View.CoreWebView2 is null) return;
        Current = id;
        var url = new Uri(_chatUrl, $"/Room/{id}?view=mini{(shot is null ? "" : "&shot=" + Uri.EscapeDataString(shot))}").AbsoluteUri;
        _trip.Start(url == View.CoreWebView2.Source ? null : id); // 같은 주소를 다시 열면 주소가 바뀌었다는 알림이 없다
        View.CoreWebView2.Navigate(url);
    }

    /// <summary>
    /// 화면 테마 (5차 b, 물을 것 2): 테두리는 Windows 것 그대로 두고 제목 줄만 어둡게(DWM). 큰 창이 부른다.
    /// </summary>
    public void ApplyTheme(FrameColors colors, bool dark)
    {
        _dark = dark;
        if (IsHandleCreated)
        {
            WindowFrame.SetDark(Handle, dark);
            WindowFrame.Refresh(Handle); // 떠 있는 동안 바꾸면 제목 줄이 다음 활성화까지 옛 색일 수 있다 — 틀을 다시 그리게
        }
        BackColor = View.DefaultBackgroundColor = colors.Page;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowFrame.SetDark(Handle, _dark);
    }

    public void Toggle()
    {
        if (Visible && WindowState != FormWindowState.Minimized) Hide();
        else
        {
            Follow(); // 숨긴 동안 붙잡기가 풀렸다 — 빠른 질문으로 다시 열리지 않게
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }
    }

    /// <summary>빠른 질문을 연다. 숨길 때까지 다른 방으로 바꾸지 않는다. 이미 보던 것이면 다시 읽지 않는다 (붙일 그림이 있을 때 말고).</summary>
    public void OpenQuick(string id, string? shot)
    {
        _quick.Add(id); // 방금 만든 것은 아직 목록에 없다
        _choice.Held = id;
        if (id != Current || shot is not null) ShowRoom(id, shot);
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        View.Focus(); // 바로 친 글이 화면의 입력칸으로 가게
    }

    /// <summary>
    /// 펫을 눌렀을 때: 보이면 숨기고, 아니면 펫 옆(그 화면 안)에 roomId 방으로 연다. 크기는 지금 크기 그대로.
    /// </summary>
    public void ToggleNear(Rectangle pet, string? roomId)
    {
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            Hide();
            return;
        }
        WindowState = FormWindowState.Normal;
        Bounds = PetPlace.MiniNear(pet, Size, Screen.FromRectangle(pet).WorkingArea);
        _choice.Held = roomId;
        if (roomId is not null && roomId != Current) ShowRoom(roomId);
        Show();
        Activate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _choice.Held = null; // 숨기면 펫으로 연 방 붙잡기를 푼다 — 다음부터 다시 자동
    }

    /// <summary>닫기(X)는 숨김. 앱이 끝날 때(<see cref="CloseForExit"/>)만 진짜 닫힌다.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        new WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, false).Save(_placementPath);
        if (e.CloseReason == CloseReason.UserClosing && !_appClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    /// <summary>앱이 끝날 때 큰 창이 부른다 — 위치를 남기고 진짜 닫는다.</summary>
    public void CloseForExit()
    {
        _appClosing = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) View.Dispose();
        base.Dispose(disposing);
    }
}
