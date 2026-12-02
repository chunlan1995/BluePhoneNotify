using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.UI.Theme;

internal static class ThemePalette
{
    // Layered Fluent Dark neutrals
    public static readonly Color Sidebar = Color.FromArgb(23, 24, 28);
    public static readonly Color Background = Color.FromArgb(30, 32, 37);
    public static readonly Color Surface = Color.FromArgb(39, 42, 49);
    public static readonly Color SurfaceElevated = Color.FromArgb(46, 50, 59);
    public static readonly Color Hover = Color.FromArgb(52, 57, 68);
    public static readonly Color Pressed = Color.FromArgb(62, 68, 82);
    public static readonly Color Border = Color.FromArgb(56, 61, 74);
    public static readonly Color Divider = Color.FromArgb(43, 46, 55);

    // Typography
    public static readonly Color Text = Color.FromArgb(242, 244, 248);
    public static readonly Color TextSecondary = Color.FromArgb(196, 202, 214);
    public static readonly Color Muted = Color.FromArgb(142, 150, 166);

    // Accent & Semantic states
    public static readonly Color Accent = Color.FromArgb(79, 140, 255);
    public static readonly Color AccentHover = Color.FromArgb(104, 158, 255);
    public static readonly Color AccentPressed = Color.FromArgb(59, 116, 224);
    public static readonly Color AccentSoft = Color.FromArgb(36, 48, 72);

    // Message bubbles
    public static readonly Color SentBubble = Color.FromArgb(34, 47, 68);
    public static readonly Color SentBubbleBorder = Color.FromArgb(53, 75, 110);
    public static readonly Color ReceivedBubble = Color.FromArgb(39, 42, 49);

    // Status indicators
    public static readonly Color Success = Color.FromArgb(63, 185, 80);
    public static readonly Color Warning = Color.FromArgb(227, 179, 65);
    public static readonly Color WarningSurface = Color.FromArgb(54, 45, 28);
    public static readonly Color WarningBorder = Color.FromArgb(110, 88, 40);
    public static readonly Color Danger = Color.FromArgb(248, 81, 73);
}

internal static class Typography
{
    private const string Family = "Microsoft YaHei UI";

    public static readonly Font Caption = new(Family, 8.5f);
    public static readonly Font Small = new(Family, 9f);
    public static readonly Font SmallBold = new(Family, 9f, FontStyle.Bold);
    public static readonly Font Body = new(Family, 9.75f);
    public static readonly Font BodyBold = new(Family, 9.75f, FontStyle.Bold);
    public static readonly Font CardBody = new(Family, 10.5f);
    public static readonly Font CardHeading = new(Family, 10.5f, FontStyle.Bold);
    public static readonly Font MetricValue = new(Family, 11.5f, FontStyle.Bold);
    public static readonly Font SectionTitle = new(Family, 12.5f, FontStyle.Bold);
    public static readonly Font Brand = new(Family, 13.5f, FontStyle.Bold);
    public static readonly Font ToolbarTitle = new(Family, 14.5f, FontStyle.Bold);
    public static readonly Font PageTitle = new(Family, 18f, FontStyle.Bold);
}

internal static class ThemeApplier
{
    private static readonly ConditionalWeakTable<Control, object> WiredControls = new();

    public static bool ApplyCaption(Form form)
    {
        int dark = 1;
        // COLORREF is 0x00BBGGRR matching ThemePalette.Background (#1E2025)
        int background = 0x0025201E;
        int foreground = 0x00F8F4F2;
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
        public override Color MenuItemBorder => ThemePalette.Border;
        public override Color ToolStripDropDownBackground => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientBegin => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientMiddle => ThemePalette.SurfaceElevated;
        public override Color ImageMarginGradientEnd => ThemePalette.SurfaceElevated;
        public override Color MenuBorder => ThemePalette.Border;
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
