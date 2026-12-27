using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HB.Chat.Desktop;

/// <summary>찍은 모니터 하나 (화면 좌표).</summary>
public sealed record Shot(Rectangle Bounds, Bitmap Image);

/// <summary>찍을 자리 (화면 좌표, 순수 계산). 왼쪽 · 위 모니터의 좌표는 음수다.</summary>
public static class ShotArea
{
    /// <summary>이보다 적게 움직였으면 끈 것이 아니라 누른 것이다.</summary>
    public const int MinDrag = 4;

    /// <summary>끌어 고른 자리 (양 끝 점 포함). 누른 것이면 null.</summary>
    public static Rectangle? Dragged(Point from, Point to)
    {
        int width = Math.Abs(from.X - to.X), height = Math.Abs(from.Y - to.Y);
        return width < MinDrag || height < MinDrag ? null : new(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), width + 1, height + 1);
    }

    /// <summary>누른 자리의 창 (windows는 위에 있는 것부터). 화면 밖으로 나간 부분은 뺀다. 창이 없으면 그 모니터.</summary>
    public static Rectangle At(Point point, IReadOnlyList<Rectangle> windows, IReadOnlyList<Rectangle> monitors)
    {
        foreach (var window in windows)
            if (window.Contains(point)) return Rectangle.Intersect(window, monitors.Aggregate(Rectangle.Union));
        return monitors.FirstOrDefault(m => m.Contains(point), monitors[0]);
    }

    /// <summary>고른 자리만 잘라 낸다. 여러 모니터에 걸치면 이어 붙이고, 모니터가 없는 자리는 검다.</summary>
    public static Bitmap Crop(IReadOnlyList<Shot> shots, Rectangle area)
    {
        return Draw(area.Size, g =>
        {
            foreach (var shot in shots)
            {
                var part = Rectangle.Intersect(shot.Bounds, area);
                if (!part.IsEmpty) Copy(g, shot.Image, part with { X = part.X - area.X, Y = part.Y - area.Y }, new(part.X - shot.Bounds.X, part.Y - shot.Bounds.Y));
            }
        });
    }

    /// <summary>그림 하나를 만들어 그린다. 그리다 실패하면(화면이 잠김 등) 그림을 바로 놓는다.</summary>
    internal static Bitmap Draw(Size size, Action<Graphics> draw)
    {
        var image = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var g = Graphics.FromImage(image);
            draw(g);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>늘리지 않고 점 그대로 옮긴다.</summary>
    internal static void Copy(Graphics g, Image image, Rectangle to, Point from)
    {
        (g.CompositingMode, g.InterpolationMode, g.PixelOffsetMode) = (CompositingMode.SourceCopy, InterpolationMode.NearestNeighbor, PixelOffsetMode.Half);
        g.DrawImage(image, to, from.X, from.Y, to.Width, to.Height, GraphicsUnit.Pixel);
    }
}

/// <summary>
/// 화면을 찍는다: 모니터마다 먼저 찍어 두고 그 그림으로 덮은 뒤, 끌면 그 자리, 누르면 그 창. Esc · 오른쪽 단추면 그만.
/// 그림은 메모리에만 둔다 (파일 · 클립보드에 남기지 않는다).
/// </summary>
internal static class ScreenShot
{
    /// <summary>고른 자리의 PNG. 그만두면 null.</summary>
    public static async Task<byte[]?> TakeAsync()
    {
        var windows = Windows();
        var shots = new List<Shot>();
        var covers = new List<Cover>();
        try
        {
            foreach (var screen in Screen.AllScreens) shots.Add(Grab(screen.Bounds));
            var pick = new Pick(windows, [.. shots.Select(s => s.Bounds)]);
            foreach (var shot in shots) covers.Add(new Cover(shot, pick));
            foreach (var cover in covers) cover.Show();
            pick.Move(Cursor.Position);
            (covers.Find(c => c.Bounds.Contains(Cursor.Position)) ?? covers[0]).Activate(); // Esc를 받게
            if (await pick.Done.Task is not { } area) return null;
            using var image = ShotArea.Crop(shots, area);
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
        finally
        {
            foreach (var cover in covers) cover.Dispose();
            foreach (var shot in shots) shot.Image.Dispose();
        }
    }

    private static Shot Grab(Rectangle bounds) => new(bounds, ShotArea.Draw(bounds.Size, g => g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size)));

    /// <summary>고르는 중인 것 — 모니터마다 있는 덮개가 함께 본다.</summary>
    private sealed class Pick(IReadOnlyList<Rectangle> windows, IReadOnlyList<Rectangle> monitors)
    {
        private Point? _from;

        /// <summary>지금 단추를 놓으면 찍힐 자리.</summary>
        public Rectangle Area { get; private set; }
        public event Action<Rectangle>? Changed;
        public TaskCompletionSource<Rectangle?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Start(Point at) => _from = at;

        public void Move(Point to)
        {
            var before = Area;
            Area = (_from is { } from ? ShotArea.Dragged(from, to) : null) ?? ShotArea.At(_from ?? to, windows, monitors);
            if (Area == before) return;
            Changed?.Invoke(before);
            Changed?.Invoke(Area);
        }

        public void Finish(Point to)
        {
            if (_from is null) return; // 덮기 전에 누른 단추를 놓은 것
            Move(to);
            Done.TrySetResult(Area);
        }
    }

    /// <summary>모니터 하나를 찍은 그림으로 덮는 창. 고른 자리만 밝다.</summary>
    private sealed class Cover : Form
    {
        private const int Edge = 2;
        private readonly Shot _shot;
        private readonly Pick _pick;
        private readonly Bitmap _dim;

        public Cover(Shot shot, Pick pick)
        {
            (_shot, _pick) = (shot, pick);
            _dim = new Bitmap(shot.Image);
            using (var g = Graphics.FromImage(_dim))
            using (var shade = new SolidBrush(Color.FromArgb(110, Color.Black)))
                g.FillRectangle(shade, 0, 0, _dim.Width, _dim.Height);
            Text = "찍을 자리 고르기";
            (AutoScaleMode, FormBorderStyle, StartPosition, ShowInTaskbar, TopMost, DoubleBuffered) =
                (AutoScaleMode.None, FormBorderStyle.None, FormStartPosition.Manual, false, true, true);
            Cursor = Cursors.Cross;
            Bounds = shot.Bounds;
            pick.Changed += OnPick;
        }

        /// <summary>배율이 다른 모니터로 가도 크기를 바꾸지 않는다 — 찍은 그림과 점이 맞아야 한다.</summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e) => e.Cancel = true;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = _shot.Bounds;
        }

        private Rectangle Local(Rectangle screen) => screen with { X = screen.X - _shot.Bounds.X, Y = screen.Y - _shot.Bounds.Y };

        private void OnPick(Rectangle area) => Invalidate(Rectangle.Inflate(Local(area), Edge, Edge));

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            ShotArea.Copy(g, _dim, e.ClipRectangle, e.ClipRectangle.Location);
            var area = Local(_pick.Area);
            var bright = Rectangle.Intersect(area, e.ClipRectangle);
            if (bright.IsEmpty) return;
            ShotArea.Copy(g, _shot.Image, bright, bright.Location);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            using var pen = new Pen(Color.DeepSkyBlue, Edge) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(pen, area);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _pick.Start(Cursor.Position);
        }

        protected override void OnMouseMove(MouseEventArgs e) => _pick.Move(Cursor.Position);

        // 놓을 때 끝낸다 — 누를 때 덮개를 걷으면 놓은 것이 아래 프로그램으로 간다
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) _pick.Done.TrySetResult(null);
            else if (e.Button == MouseButtons.Left) _pick.Finish(Cursor.Position);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) _pick.Done.TrySetResult(null);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            _pick.Done.TrySetResult(null); // Alt+F4
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _dim.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>보이는 창의 자리, 위에 있는 것부터. 바탕화면과 누르기를 통과시키는 창(화면 위 표시)은 뺀다.</summary>
    private static List<Rectangle> Windows()
    {
        var windows = new List<Rectangle>();
        EnumWindows((handle, _) =>
        {
            if (ScreenWindow.Read(handle) is { Shown: true, Class: not ("Progman" or "WorkerW") } && (GetWindowLong(handle, ExStyle) & ExTransparent) == 0
                && DwmGetWindowAttribute(handle, FrameBounds, out var r, Marshal.SizeOf<Rect>()) == 0 && r.Right > r.Left && r.Bottom > r.Top)
                windows.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private const int ExStyle = -20, ExTransparent = 0x20;
    /// <summary>DWMWA_EXTENDED_FRAME_BOUNDS — 창 크기에 든 보이지 않는 테두리를 뺀 자리.</summary>
    private const int FrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(IntPtr window, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc each, IntPtr param);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);
}
