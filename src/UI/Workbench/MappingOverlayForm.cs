using System.ComponentModel;
using System.Drawing.Imaging;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.UI.Workbench;

/// <summary>
/// Owned top-level borderless overlay positioned above the DWM video surface.
/// Uses GPU-lightweight constant alpha (LWA_ALPHA) in Browse/Play modes and true per-pixel
/// alpha (UpdateLayeredWindow) in Edit mode — eliminating magenta key fringes and split-brain click routing.
/// </summary>
internal sealed class MappingOverlayForm : Form
{
    private bool _usingPerPixelAlpha;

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

    public MappingOverlayForm()
    {
        Text = "PhoneNotify · 串流画布";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
    }

    public void SetMode(WorkbenchMode mode)
    {
        Mode = mode;
        bool wantPerPixel = mode == WorkbenchMode.Edit;

        if (IsHandleCreated)
        {
            if (wantPerPixel != _usingPerPixelAlpha)
            {
                ResetLayeredStyle();
                _usingPerPixelAlpha = wantPerPixel;
            }

            if (_usingPerPixelAlpha)
            {
                RedrawLayeredBitmap();
            }
            else
            {
                ApplyConstantAlpha();
            }
        }
        else
        {
            _usingPerPixelAlpha = wantPerPixel;
        }
    }

    public void SyncBounds(Rectangle screenBounds)
    {
        if (screenBounds.Width <= 0 || screenBounds.Height <= 0)
        {
            return;
        }

        if (Bounds != screenBounds)
        {
            Bounds = screenBounds;
        }

        if (_usingPerPixelAlpha && IsHandleCreated && Visible)
        {
            RedrawLayeredBitmap();
        }
    }

    public void RefreshOverlayVisual()
    {
        if (_usingPerPixelAlpha && IsHandleCreated && Visible)
        {
            RedrawLayeredBitmap();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_usingPerPixelAlpha)
        {
            RedrawLayeredBitmap();
        }
        else
        {
            ApplyConstantAlpha();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_usingPerPixelAlpha)
        {
            RedrawLayeredBitmap();
        }
        else
        {
            ApplyConstantAlpha();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated)
        {
            if (_usingPerPixelAlpha)
            {
                RedrawLayeredBitmap();
            }
            else
            {
                ApplyConstantAlpha();
            }
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Mode == WorkbenchMode.Play)
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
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

    private void ResetLayeredStyle()
    {
        int exStyle = NativeMethods.GetWindowLong(Handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(Handle, NativeMethods.GwlExStyle, exStyle & ~NativeMethods.WsExLayered);
        NativeMethods.SetWindowLong(Handle, NativeMethods.GwlExStyle, exStyle | NativeMethods.WsExLayered);
    }

    private void ApplyConstantAlpha()
    {
        // Alpha=3 (~1.2% black): imperceptible visually, 100% hit-testable for mouse input.
        NativeMethods.SetLayeredWindowAttributes(Handle, 0, 3, NativeMethods.LwaAlpha);
    }

    private void RedrawLayeredBitmap()
    {
        int width = Width;
        int height = Height;
        if (width <= 0 || height <= 0 || !IsHandleCreated)
        {
            return;
        }

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            // Alpha=1 across full surface: completely transparent visually while keeping every pixel hit-testable.
            g.Clear(Color.FromArgb(1, 0, 0, 0));
            RenderOverlay?.Invoke(g, new Size(width, height), DeviceDpi);
        }

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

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
                memDc,
                ref sourcePoint,
                0,
                ref blend,
                NativeMethods.UlwAlpha);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memDc, oldBitmap);
            }

            if (hBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
