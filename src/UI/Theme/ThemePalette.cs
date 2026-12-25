using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.CompilerServices;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.UI.Theme;

internal static class ThemePalette
{
    // Calibrated Obsidian Carbon & Sapphire Studio dark palette
    public static readonly Color ViewportBackdrop = Color.FromArgb(11, 13, 18);
    public static readonly Color Sidebar = Color.FromArgb(18, 21, 28);
    public static readonly Color Background = Color.FromArgb(24, 27, 35);
    public static readonly Color Surface = Color.FromArgb(32, 37, 48);
    public static readonly Color SurfaceElevated = Color.FromArgb(40, 46, 60);
    public static readonly Color Hover = Color.FromArgb(48, 55, 72);
    public static readonly Color Pressed = Color.FromArgb(58, 66, 86);
    public static readonly Color Border = Color.FromArgb(56, 65, 84);
    public static readonly Color BorderSubtle = Color.FromArgb(44, 50, 65);
    public static readonly Color Divider = Color.FromArgb(38, 43, 56);

    // Typography
    public static readonly Color Text = Color.FromArgb(244, 247, 252);
    public static readonly Color TextSecondary = Color.FromArgb(196, 204, 220);
    public static readonly Color Muted = Color.FromArgb(136, 146, 168);

    // Electric Sapphire Accent & Gradients
    public static readonly Color Accent = Color.FromArgb(59, 130, 246);
    public static readonly Color AccentGradientBottom = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(82, 148, 255);
    public static readonly Color AccentPressed = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentSoft = Color.FromArgb(30, 47, 78);
    public static readonly Color AccentGlow = Color.FromArgb(96, 165, 250);

    // Message bubbles
    public static readonly Color SentBubble = Color.FromArgb(28, 45, 74);
    public static readonly Color SentBubbleBorder = Color.FromArgb(54, 84, 134);
    public static readonly Color ReceivedBubble = Color.FromArgb(32, 37, 48);

    // Semantic indicators
    public static readonly Color Success = Color.FromArgb(52, 211, 153);
    public static readonly Color SuccessSoft = Color.FromArgb(22, 54, 46);
    public static readonly Color Warning = Color.FromArgb(251, 191, 36);
    public static readonly Color WarningSurface = Color.FromArgb(54, 44, 24);
    public static readonly Color WarningBorder = Color.FromArgb(120, 92, 36);
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);
    public static readonly Color DangerSoft = Color.FromArgb(62, 30, 36);
}

internal static class Typography
{
    private const string Family = "Microsoft YaHei UI";

    public static readonly Font Badge = new(Family, 8f, FontStyle.Bold);
    public static readonly Font Caption = new(Family, 8.5f);
    public static readonly Font Small = new(Family, 9f);
    public static readonly Font SmallBold = new(Family, 9f, FontStyle.Bold);
    public static readonly Font Body = new(Family, 9.75f);
    public static readonly Font BodyBold = new(Family, 9.75f, FontStyle.Bold);
    public static readonly Font CardBody = new(Family, 10.5f);
    public static readonly Font CardHeading = new(Family, 10.5f, FontStyle.Bold);
    public static readonly Font MetricValue = new(Family, 12f, FontStyle.Bold);
    public static readonly Font SectionTitle = new(Family, 12f, FontStyle.Bold);
    public static readonly Font Brand = new(Family, 13f, FontStyle.Bold);
    public static readonly Font ToolbarTitle = new(Family, 14f, FontStyle.Bold);
    public static readonly Font PageTitle = new(Family, 17.5f, FontStyle.Bold);
}

internal static class BrandVisuals
{
    private static Icon? _cachedAppIcon;

    public static Icon AppIcon
    {
        get
        {
            if (_cachedAppIcon != null)
            {
                return _cachedAppIcon;
            }

            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
                if (stream != null)
                {
                    _cachedAppIcon = new Icon(stream);
                    return _cachedAppIcon;
                }
            }
            catch
            {
            }

            _cachedAppIcon = SystemIcons.Application;
            return _cachedAppIcon;
        }
    }

    public static void DrawEmblem(Graphics g, RectangleF bounds)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float r = bounds.Width * 0.26f;
        using var bgPath = ThemeApplier.CreateRoundedRect(bounds, r);
        using var bgBrush = new LinearGradientBrush(
            bounds,
            Color.FromArgb(38, 62, 112),
            Color.FromArgb(19, 28, 52),
            LinearGradientMode.ForwardDiagonal);
        g.FillPath(bgBrush, bgPath);

        using var borderPen = new Pen(ThemePalette.Accent, Math.Max(1f, bounds.Width * 0.055f));
        g.DrawPath(borderPen, bgPath);

        float pw = bounds.Width * 0.44f;
        float ph = bounds.Height * 0.62f;
        var phoneRect = new RectangleF(bounds.X + (bounds.Width - pw) / 2f, bounds.Y + (bounds.Height - ph) / 2f, pw, ph);
        using var phonePath = ThemeApplier.CreateRoundedRect(phoneRect, bounds.Width * 0.09f);
        using var phoneBrush = new LinearGradientBrush(phoneRect, ThemePalette.AccentHover, ThemePalette.AccentGradientBottom, LinearGradientMode.Vertical);
        g.FillPath(phoneBrush, phonePath);

        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float cr = bounds.Width * 0.115f;
        using var ringPen = new Pen(Color.White, Math.Max(1f, bounds.Width * 0.05f));
        g.DrawEllipse(ringPen, cx - cr, cy - cr, cr * 2f, cr * 2f);
    }
}

internal static class ThemeApplier
{
    private static readonly ConditionalWeakTable<Control, object> WiredControls = new();

    public static bool ApplyCaption(Form form)
    {
        int dark = 1;
        // COLORREF is 0x00BBGGRR matching ThemePalette.Sidebar (#12151C -> 0x001C1512)
        int background = (ThemePalette.Sidebar.B << 16) | (ThemePalette.Sidebar.G << 8) | ThemePalette.Sidebar.R;
        int foreground = (ThemePalette.Text.B << 16) | (ThemePalette.Text.G << 8) | ThemePalette.Text.R;
        NativeMethods.DwmSetWindowAttribute(form.Handle, NativeMethods.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        bool bgOk = NativeMethods.DwmSetWindowAttribute(form.Handle, NativeMethods.DwmwaCaptionColor, ref background, sizeof(int)) == 0;
        bool fgOk = NativeMethods.DwmSetWindowAttribute(form.Handle, NativeMethods.DwmwaTextColor, ref foreground, sizeof(int)) == 0;
        return bgOk && fgOk;
    }

    public static void Apply(Control control)
    {
        bool firstTime = WiredControls.TryAdd(control, new object());

        if (control is Form form)
        {
            form.BackColor = ThemePalette.Background;
            form.ForeColor = ThemePalette.Text;

            void RefreshCaption()
            {
                if (!form.IsDisposed && form.IsHandleCreated && form.TopLevel)
                {
                    ApplyCaption(form);
                }
            }

            if (firstTime)
            {
                form.HandleCreated += (_, _) => RefreshCaption();
                form.Activated += (_, _) => RefreshCaption();
                form.Deactivate += (_, _) => RefreshCaption();
            }

            RefreshCaption();
        }

        bool needsDarkExplorer =
            control is TextBox or ComboBox or ListBox or NumericUpDown ||
            (control is ScrollableControl scrollable && scrollable.AutoScroll);

        if (needsDarkExplorer)
        {
            if (control.IsHandleCreated)
            {
                NativeMethods.SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            }

            if (firstTime)
            {
                control.HandleCreated += (_, _) =>
                    NativeMethods.SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            }
        }

        switch (control)
        {
            case TextBox text when text.BorderStyle != BorderStyle.None:
                text.BackColor = ThemePalette.Surface;
                text.ForeColor = ThemePalette.Text;
                text.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ComboBox combo:
                combo.BackColor = ThemePalette.Surface;
                combo.ForeColor = ThemePalette.Text;
                combo.FlatStyle = FlatStyle.Flat;
                break;
            case NumericUpDown number:
                number.BackColor = ThemePalette.Surface;
                number.ForeColor = ThemePalette.Text;
                number.BorderStyle = BorderStyle.FixedSingle;
                break;
            case CheckBox check:
                check.ForeColor = ThemePalette.TextSecondary;
                check.FlatStyle = FlatStyle.Flat;
                break;
            case ContextMenuStrip menu:
                menu.BackColor = ThemePalette.SurfaceElevated;
                menu.ForeColor = ThemePalette.Text;
                menu.ShowImageMargin = false;
                menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable());
                break;
        }

        foreach (Control child in control.Controls)
        {
            Apply(child);
        }
    }

    public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height)));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color MenuItemSelected => ThemePalette.Hover;
        public override Color MenuItemBorder => ThemePalette.Accent;
        public override Color ToolStripDropDownBackground => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientBegin => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientMiddle => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientEnd => ThemePalette.SurfaceElevated;
        public override Color MenuBorder => ThemePalette.Border;
        public override Color SeparatorDark => ThemePalette.Divider;
        public override Color SeparatorLight => ThemePalette.Divider;
    }
}

internal static class UiAsyncHelper
{
    public static void RunSafe(Control owner, Func<Task> action, Action<Exception>? onError = null)
    {
        _ = ExecuteAsync(owner, action, onError);
    }

    private static async Task ExecuteAsync(Control owner, Func<Task> action, Action<Exception>? onError)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            if (!owner.IsDisposed)
            {
                onError?.Invoke(ex);
            }
        }
    }

    public static void MarshalToUi(Control control, Action action)
    {
        if (control.IsDisposed)
        {
            return;
        }

        if (!control.IsHandleCreated)
        {
            if (SynchronizationContext.Current is WindowsFormsSynchronizationContext ||
                Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                action();
            }

            return;
        }

        if (control.InvokeRequired)
        {
            try
            {
                control.BeginInvoke((Action)(() =>
                {
                    if (!control.IsDisposed)
                    {
                        action();
                    }
                }));
            }
            catch (InvalidOperationException)
            {
            }
        }
        else
        {
            action();
        }
    }
}
