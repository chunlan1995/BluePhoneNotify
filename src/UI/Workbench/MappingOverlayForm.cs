using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.UI.Workbench;

/// <summary>
/// Owned top-level borderless overlay positioned above the DWM video surface.
/// Exclusively uses a persistent zero-copy 32bpp CreateDIBSection buffer with UpdateLayeredWindow across all modes
/// (clearing to alpha=1 transparent in Browse mode) — completely eliminating WS_EX_LAYERED style-toggle DWM ghosting!
/// </summary>
internal sealed class MappingOverlayForm : Form
{
    private bool _showPlayHud = true;
    private bool _redrawQueued;

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int _dibWidth;
    private int _dibHeight;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WsExLayered;
            return cp;
        }
    }

    public WorkbenchMode Mode { get; private set; } = WorkbenchMode.Browse;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowPlayHud
    {
        get => _showPlayHud;
        set
        {
            if (_showPlayHud != value)
            {
                _showPlayHud = value;
                RefreshOverlayVisual(immediate: true);
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<Graphics, Size, int>? RenderOverlay { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<MouseEventArgs>? PointerDown { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<MouseEventArgs>? PointerMove { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<MouseEventArgs>? PointerUp { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<MouseEventArgs>? PointerDoubleClick { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<MouseEventArgs>? PointerWheel { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<IntPtr, Keys, bool>? OverlayCmdKey { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<KeyEventArgs>? OverlayKeyDown { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<KeyPressEventArgs>? OverlayKeyPress { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<IReadOnlyList<string>>? FilesDropped { get; set; }

    public MappingOverlayForm()
    {
        Text = "PhoneNotify · 模拟器交互叠层";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        AllowDrop = true;
        KeyPreview = true;
        ImeMode = ImeMode.Disable;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WmMouseActivate)
        {
            m.Result = (IntPtr)NativeMethods.MaNoActivate;
            return;
        }

        base.WndProc(ref m);
    }

    public void SetMode(WorkbenchMode mode)
    {
        Mode = mode;
        RefreshOverlayVisual(immediate: true);
    }

    public void ClearAndHideImmediately()
    {
        _redrawQueued = false;
        if (IsHandleCreated && !IsDisposed)
        {
            ClearLayeredSurfaceToZeroAlpha();
            if (Visible)
            {
                Hide();
            }
        }
    }

    public void SyncBounds(Rectangle screenBounds)
    {
        if (screenBounds.Width <= 0 || screenBounds.Height <= 0)
        {
            return;
        }

        bool sizeChanged = Width != screenBounds.Width || Height != screenBounds.Height;
        if (Bounds != screenBounds)
        {
            Bounds = screenBounds;
        }

        if (IsHandleCreated && Visible)
        {
            if (sizeChanged)
            {
                RedrawLayeredBitmap();
            }
            else
            {
                UpdateLayeredPositionOnly();
            }
        }
    }

    public void RefreshOverlayVisual(bool immediate = false)
    {
        if (!IsHandleCreated || !Visible || IsDisposed)
        {
            return;
        }

        if (immediate)
        {
            _redrawQueued = false;
            RedrawLayeredBitmap();
        }
        else
        {
            QueueRedraw();
        }
    }

    private void QueueRedraw()
    {
        if (_redrawQueued || IsDisposed || !IsHandleCreated)
        {
            return;
        }

        _redrawQueued = true;
        BeginInvoke((Action)(() =>
        {
            _redrawQueued = false;
            if (!IsDisposed && IsHandleCreated && Visible)
            {
                RedrawLayeredBitmap();
            }
        }));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int disableTransitions = 1;
        _ = NativeMethods.DwmSetWindowAttribute(
            Handle,
            NativeMethods.DwmwaTransitionsForceDisabled,
            ref disableTransitions,
            sizeof(int));

        if (Visible)
        {
            RedrawLayeredBitmap();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RedrawLayeredBitmap();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated)
        {
            RedrawLayeredBitmap();
        }
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (OverlayCmdKey?.Invoke(msg.HWnd, keyData) == true)
        {
            return true;
        }

        if (Mode == WorkbenchMode.Play)
        {
            return true;
        }

        if (Mode == WorkbenchMode.Browse)
        {
            var args = new KeyEventArgs(keyData);
            OverlayKeyDown?.Invoke(args);
            if (args.Handled || args.SuppressKeyPress)
            {
                return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        OverlayKeyDown?.Invoke(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        OverlayKeyPress?.Invoke(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        PointerDown?.Invoke(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        PointerMove?.Invoke(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        PointerUp?.Invoke(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        PointerDoubleClick?.Invoke(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        PointerWheel?.Invoke(e);
    }

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        drgevent.Effect = drgevent.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        if (drgevent.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            FilesDropped?.Invoke(paths);
        }
    }

    private bool EnsurePersistentDibSurface(int width, int height)
    {
        if (_memDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero && _dibBits != IntPtr.Zero &&
            _dibWidth == width && _dibHeight == height)
        {
            return true;
        }

        ReleaseDibSurface();

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            _memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero)
            {
                return false;
            }

            var bmi = new NativeMethods.BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
                biSizeImage = (uint)(width * height * 4)
            };

            _dibBitmap = NativeMethods.CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                ReleaseDibSurface();
                return false;
            }

            _oldBitmap = NativeMethods.SelectObject(_memDc, _dibBitmap);
            _dibWidth = width;
            _dibHeight = height;
            return true;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseDibSurface()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                NativeMethods.SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }

            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        if (_dibBitmap != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }

        _dibBits = IntPtr.Zero;
        _dibWidth = 0;
        _dibHeight = 0;
    }

    private void UpdateLayeredPositionOnly()
    {
        if (_memDc == IntPtr.Zero || _dibWidth != Width || _dibHeight != Height)
        {
            RedrawLayeredBitmap();
            return;
        }

        CommitLayeredDcToScreen(Width, Height);
    }

    private void RedrawLayeredBitmap()
    {
        int width = Width;
        int height = Height;
        if (width <= 0 || height <= 0 || !IsHandleCreated)
        {
            return;
        }

        if (!EnsurePersistentDibSurface(width, height))
        {
            return;
        }

        bool shouldDrawGraphics = Mode == WorkbenchMode.Edit || (Mode == WorkbenchMode.Play && _showPlayHud);

        using (var surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, _dibBits))
        using (var g = Graphics.FromImage(surface))
        {
            // Alpha=1 across full surface: 100% visually transparent while keeping every pixel hit-testable
            g.Clear(Color.FromArgb(1, 0, 0, 0));
            if (shouldDrawGraphics)
            {
                RenderOverlay?.Invoke(g, new Size(width, height), DeviceDpi);
            }
        }

        NativeMethods.GdiFlush();
        CommitLayeredDcToScreen(width, height);
    }

    private void CommitLayeredDcToScreen(int width, int height)
    {
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            var size = new NativeMethods.NativeSize(width, height);
            var sourcePoint = new NativeMethods.NativePoint(0, 0);
            var destPoint = new NativeMethods.NativePoint(Left, Top);
            var blend = new NativeMethods.BlendFunction
            {
                BlendOp = NativeMethods.AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AcSrcAlpha
            };

            NativeMethods.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref destPoint,
                ref size,
                _memDc,
                ref sourcePoint,
                0,
                ref blend,
                NativeMethods.UlwAlpha);
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ClearLayeredSurfaceToZeroAlpha()
    {
        int width = Math.Max(1, Width);
        int height = Math.Max(1, Height);
        if (!IsHandleCreated || !EnsurePersistentDibSurface(width, height))
        {
            return;
        }

        using (var surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, _dibBits))
        using (var g = Graphics.FromImage(surface))
        {
            g.Clear(Color.FromArgb(0, 0, 0, 0));
        }

        NativeMethods.GdiFlush();
        CommitLayeredDcToScreen(width, height);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ClearLayeredSurfaceToZeroAlpha();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (IsHandleCreated)
            {
                ClearLayeredSurfaceToZeroAlpha();
            }

            ReleaseDibSurface();
        }

        base.Dispose(disposing);
    }
}
