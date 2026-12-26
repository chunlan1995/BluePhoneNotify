using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace PhoneNotify.UI.Theme;

internal enum ButtonStyleKind
{
    Standard,
    Primary,
    Success,
    DangerSoft,
    Navigation,
    Subtle
}

internal sealed class ModernButton : Button
{
    private bool _hover;
    private bool _pressed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary
    {
        get => StyleKind == ButtonStyleKind.Primary;
        set => StyleKind = value ? ButtonStyleKind.Primary : ButtonStyleKind.Standard;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonStyleKind StyleKind { get; set; } = ButtonStyleKind.Standard;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Compact { get; set; }

    public ModernButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = ThemePalette.Surface;
        ForeColor = ThemePalette.Text;
        Cursor = Cursors.Hand;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12, 6, 12, 6);
        Margin = new Padding(0, 0, 6, 0);
        MinimumSize = new Size(0, 32);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public static ModernButton Create(string text, bool primary = false, bool compact = false)
    {
        var btn = new ModernButton
        {
            Text = text,
            StyleKind = primary ? ButtonStyleKind.Primary : ButtonStyleKind.Standard,
            Compact = compact
        };
        if (compact)
        {
            btn.Padding = new Padding(10, 4, 10, 4);
            btn.MinimumSize = new Size(0, 28);
            btn.Margin = new Padding(0, 0, 5, 0);
        }

        return btn;
    }

    public static ModernButton CreateNavigation(string text, Size size, bool selected = false) => new()
    {
        Text = text,
        StyleKind = ButtonStyleKind.Navigation,
        Selected = selected,
        AutoSize = false,
        Size = size,
        Padding = new Padding(14, 0, 10, 0),
        Margin = new Padding(0, 0, 0, 6),
        BackColor = ThemePalette.Sidebar
    };

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (!AutoSize)
        {
            return Size;
        }

        var fontToUse = StyleKind is ButtonStyleKind.Primary or ButtonStyleKind.Success ? Typography.SmallBold : Font;
        var text = TextRenderer.MeasureText(Text, fontToUse, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        float scale = DeviceDpi / 96f;
        int minH = (int)Math.Round((Compact ? 28 : 32) * scale);
        return new Size(
            Math.Max(MinimumSize.Width, text.Width + Padding.Horizontal + 4),
            Math.Max(Math.Max(MinimumSize.Height, minH), text.Height + Padding.Vertical + 4));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = (Compact ? 6.5f : 8f) * scale;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));

        if (StyleKind == ButtonStyleKind.Navigation)
        {
            PaintNavigation(g, rect, radius, scale);
            return;
        }

        using var path = ThemeApplier.CreateRoundedRect(rect, radius);
        Color textColor;
        Font renderFont = Font;

        if (!Enabled)
        {
            using var fill = new SolidBrush(ThemePalette.Surface);
            using var pen = new Pen(ThemePalette.Divider, 1f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
            textColor = ThemePalette.Muted;
        }
        else if (StyleKind == ButtonStyleKind.Primary)
        {
            renderFont = Compact ? Typography.SmallBold : Typography.BodyBold;
            Color topCol = _pressed ? ThemePalette.AccentPressed : _hover ? ThemePalette.AccentHover : ThemePalette.Accent;
            Color botCol = _pressed ? ThemePalette.AccentPressed : _hover ? ThemePalette.Accent : ThemePalette.AccentGradientBottom;
            using var grad = new LinearGradientBrush(rect, topCol, botCol, LinearGradientMode.Vertical);
            g.FillPath(grad, path);

            using var borderPen = new Pen(_hover ? ThemePalette.AccentGlow : topCol, 1f);
            g.DrawPath(borderPen, path);

            if (!_pressed && Height > 16)
            {
                using var specPen = new Pen(Color.FromArgb(52, 255, 255, 255), 1f);
                g.DrawLine(specPen, rect.X + radius * 0.75f, rect.Y + 1f, rect.Right - radius * 0.75f, rect.Y + 1f);
            }

            textColor = Color.White;
        }
        else if (StyleKind == ButtonStyleKind.Success)
        {
            renderFont = Compact ? Typography.SmallBold : Typography.BodyBold;
            Color topCol = _pressed ? Color.FromArgb(16, 155, 110) : _hover ? Color.FromArgb(56, 224, 164) : Color.FromArgb(34, 197, 138);
            Color botCol = _pressed ? Color.FromArgb(14, 132, 94) : Color.FromArgb(20, 164, 115);
            using var grad = new LinearGradientBrush(rect, topCol, botCol, LinearGradientMode.Vertical);
            g.FillPath(grad, path);
            using var borderPen = new Pen(Color.FromArgb(120, 236, 253, 245), 1f);
            g.DrawPath(borderPen, path);
            textColor = Color.White;
        }
        else if (StyleKind == ButtonStyleKind.DangerSoft)
        {
            Color fillCol = _pressed ? Color.FromArgb(88, 34, 42) : _hover ? ThemePalette.DangerSoft : ThemePalette.SurfaceElevated;
            Color borderCol = _hover || _pressed ? ThemePalette.Danger : ThemePalette.Border;
            using var fill = new SolidBrush(fillCol);
            using var pen = new Pen(borderCol, 1f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
            textColor = _hover || _pressed ? Color.FromArgb(254, 202, 202) : ThemePalette.Danger;
        }
        else if (Selected)
        {
            Color fillCol = _pressed ? ThemePalette.Pressed : _hover ? Color.FromArgb(38, 58, 96) : ThemePalette.AccentSoft;
            using var fill = new SolidBrush(fillCol);
            using var pen = new Pen(ThemePalette.Accent, 1.15f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
            textColor = Color.White;
        }
        else if (StyleKind == ButtonStyleKind.Subtle)
        {
            Color fillCol = _pressed ? ThemePalette.Pressed : _hover ? ThemePalette.SurfaceElevated : Color.Transparent;
            Color borderCol = _hover ? ThemePalette.Border : Color.Transparent;
            if (fillCol != Color.Transparent)
            {
                using var fill = new SolidBrush(fillCol);
                g.FillPath(fill, path);
            }

            if (borderCol != Color.Transparent)
            {
                using var pen = new Pen(borderCol, 1f);
                g.DrawPath(pen, path);
            }

            textColor = _hover ? ThemePalette.Text : ThemePalette.TextSecondary;
        }
        else
        {
            Color topCol = _pressed ? ThemePalette.Pressed : _hover ? ThemePalette.Hover : ThemePalette.SurfaceElevated;
            Color botCol = _pressed ? ThemePalette.Pressed : _hover ? ThemePalette.SurfaceElevated : ThemePalette.Surface;
            using var grad = new LinearGradientBrush(rect, topCol, botCol, LinearGradientMode.Vertical);
            g.FillPath(grad, path);

            Color borderCol = Focused && ShowFocusCues
                ? ThemePalette.Accent
                : _hover
                    ? Color.FromArgb(82, 108, 158)
                    : ThemePalette.Border;
            using var pen = new Pen(borderCol, 1f);
            g.DrawPath(pen, path);

            if (!_pressed && Height > 18)
            {
                using var specPen = new Pen(Color.FromArgb(20, 255, 255, 255), 1f);
                g.DrawLine(specPen, rect.X + radius * 0.75f, rect.Y + 1f, rect.Right - radius * 0.75f, rect.Y + 1f);
            }

            textColor = ThemePalette.Text;
        }

        TextRenderer.DrawText(
            g,
            Text,
            renderFont,
            ClientRectangle,
            textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    private void PaintNavigation(Graphics g, RectangleF rect, float radius, float scale)
    {
        Color fill = Selected
            ? (_hover ? ThemePalette.SurfaceElevated : ThemePalette.Surface)
            : _pressed
                ? ThemePalette.Surface
                : _hover
                    ? Color.FromArgb(28, 32, 42)
                    : Color.Transparent;

        using var path = ThemeApplier.CreateRoundedRect(rect, radius);
        if (fill != Color.Transparent)
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
        }

        if (Selected)
        {
            float pillW = Math.Max(3f, 3f * scale);
            float pillH = Height * 0.48f;
            var pillRect = new RectangleF(2.5f * scale, (Height - pillH) / 2f, pillW, pillH);
            using var pillPath = ThemeApplier.CreateRoundedRect(pillRect, pillW / 2f);
            using var pillBrush = new SolidBrush(ThemePalette.Accent);
            g.FillPath(pillBrush, pillPath);
        }

        var textRect = new Rectangle((int)Math.Round(14 * scale), 0, Width - (int)Math.Round(18 * scale), Height);
        TextRenderer.DrawText(
            g,
            Text,
            Selected ? Typography.BodyBold : Font,
            textRect,
            Selected ? ThemePalette.Text : (_hover ? ThemePalette.Text : ThemePalette.TextSecondary),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

/// <summary>
/// Custom dark-themed CheckBox replacing Win32's bright legacy white/gray tick square with a rounded sapphire toggle box.
/// </summary>
internal sealed class ModernCheckBox : CheckBox
{
    private bool _hover;

    public ModernCheckBox()
    {
        AutoSize = true;
        Cursor = Cursors.Hand;
        ForeColor = ThemePalette.TextSecondary;
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        float scale = DeviceDpi / 96f;
        int box = (int)Math.Round(16 * scale);
        int gap = (int)Math.Round(7 * scale);
        var textSz = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(box + gap + textSz.Width + 4, Math.Max(box + 4, textSz.Height + 4));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        Invalidate();
        base.OnCheckedChanged(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.Clear(Parent?.BackColor ?? ThemePalette.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float boxSize = 15.5f * scale;
        float boxY = (Height - boxSize) / 2f;
        var boxRect = new RectangleF(1f, boxY, boxSize, boxSize);

        using var boxPath = ThemeApplier.CreateRoundedRect(boxRect, 4f * scale);
        if (Checked)
        {
            using var grad = new LinearGradientBrush(boxRect, ThemePalette.AccentHover, ThemePalette.AccentGradientBottom, LinearGradientMode.Vertical);
            g.FillPath(grad, boxPath);
            using var pen = new Pen(ThemePalette.AccentGlow, 1f);
            g.DrawPath(pen, boxPath);

            using var checkPen = new Pen(Color.White, Math.Max(1.6f, 1.7f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(checkPen, [
                new PointF(boxRect.X + boxSize * 0.24f, boxRect.Y + boxSize * 0.52f),
                new PointF(boxRect.X + boxSize * 0.44f, boxRect.Y + boxSize * 0.72f),
                new PointF(boxRect.X + boxSize * 0.78f, boxRect.Y + boxSize * 0.28f)
            ]);
        }
        else
        {
            using var fill = new SolidBrush(_hover ? ThemePalette.SurfaceElevated : ThemePalette.Sidebar);
            using var pen = new Pen(_hover ? ThemePalette.Accent : ThemePalette.Border, 1.1f);
            g.FillPath(fill, boxPath);
            g.DrawPath(pen, boxPath);
        }

        int textLeft = (int)Math.Round(boxSize + 7f * scale);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(textLeft, 0, Math.Max(4, Width - textLeft), Height),
            !Enabled ? ThemePalette.Muted : (_hover || Checked ? ThemePalette.Text : ThemePalette.TextSecondary),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

/// <summary>
/// Crisp pill status badge for connection & active mode indication in commercial dark headers.
/// </summary>
internal sealed class StatusPillBadge : Control
{
    private Color _dotColor = ThemePalette.Muted;
    private Color _pillFill = ThemePalette.Surface;
    private Color _pillBorder = ThemePalette.BorderSubtle;

    public StatusPillBadge()
    {
        AutoSize = true;
        DoubleBuffered = true;
        Font = Typography.Caption;
        ForeColor = ThemePalette.TextSecondary;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void SetBadge(string text, Color dotColor, Color? fillOverride = null, Color? borderOverride = null)
    {
        Text = text;
        _dotColor = dotColor;
        _pillFill = fillOverride ?? ThemePalette.Surface;
        _pillBorder = borderOverride ?? ThemePalette.BorderSubtle;
        Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        float scale = DeviceDpi / 96f;
        var textSz = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(
            textSz.Width + (int)Math.Round(24 * scale),
            Math.Max((int)Math.Round(23 * scale), textSz.Height + (int)Math.Round(6 * scale)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? ThemePalette.Sidebar);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, rect.Height / 2f);
        using var fill = new SolidBrush(_pillFill);
        using var pen = new Pen(_pillBorder, 1f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        float dotR = 3.2f * scale;
        float dotCx = 10f * scale;
        float dotCy = Height / 2f;
        using var glowBrush = new SolidBrush(Color.FromArgb(55, _dotColor));
        g.FillEllipse(glowBrush, dotCx - dotR * 1.7f, dotCy - dotR * 1.7f, dotR * 3.4f, dotR * 3.4f);
        using var dotBrush = new SolidBrush(_dotColor);
        g.FillEllipse(dotBrush, dotCx - dotR, dotCy - dotR, dotR * 2f, dotR * 2f);

        int textLeft = (int)Math.Round(17 * scale);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(textLeft, 0, Math.Max(4, Width - textLeft - 4), Height),
            ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

internal sealed class ModernComboBox : ComboBox
{
    private bool _hover;

    public ModernComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, 7f * scale);
        using var fill = new LinearGradientBrush(
            rect,
            _hover ? ThemePalette.Hover : ThemePalette.SurfaceElevated,
            _hover ? ThemePalette.SurfaceElevated : ThemePalette.Surface,
            LinearGradientMode.Vertical);
        g.FillPath(fill, path);

        Color borderColor = Focused ? ThemePalette.Accent : _hover ? Color.FromArgb(82, 108, 158) : ThemePalette.Border;
        using var border = new Pen(borderColor, 1f);
        g.DrawPath(border, path);

        int padLeft = (int)Math.Round(10 * scale);
        int chevronReserve = (int)Math.Round(26 * scale);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(padLeft, 0, Math.Max(1, Width - padLeft - chevronReserve), Height),
            Enabled ? ThemePalette.Text : ThemePalette.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        using var pen = new Pen(_hover ? ThemePalette.Text : ThemePalette.Muted, 1.5f);
        float cx = Width - 13f * scale;
        float cy = Height / 2f;
        float arm = 3.5f * scale;
        g.DrawLines(pen, [new PointF(cx - arm, cy - arm * 0.55f), new PointF(cx, cy + arm * 0.55f), new PointF(cx + arm, cy - arm * 0.55f)]);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var brush = new SolidBrush(selected ? ThemePalette.AccentSoft : ThemePalette.SurfaceElevated);
        e.Graphics.FillRectangle(brush, e.Bounds);

        if (selected)
        {
            using var bar = new SolidBrush(ThemePalette.Accent);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 2, 3, Math.Max(4, e.Bounds.Height - 4));
        }

        if (e.Index >= 0 && e.Index < Items.Count)
        {
            var bounds = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 12), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                GetItemText(Items[e.Index]),
                selected ? Typography.SmallBold : Font,
                bounds,
                ThemePalette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

internal sealed class RoundedPanel : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = ThemePalette.Surface;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = ThemePalette.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color TopAccentColor { get; set; } = Color.Transparent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius { get; set; } = 9f;

    public RoundedPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = CornerRadius * scale;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, radius);
        using var fill = new SolidBrush(FillColor);
        g.FillPath(fill, path);

        if (TopAccentColor != Color.Transparent)
        {
            using var accentPen = new Pen(TopAccentColor, Math.Max(2f, 2f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(accentPen, rect.X + radius * 0.75f, rect.Y + 1f, rect.Right - radius * 0.75f, rect.Y + 1f);
        }

        if (BorderColor != Color.Transparent)
        {
            using var pen = new Pen(BorderColor, 1f);
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class RoundedFlowPanel : FlowLayoutPanel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = ThemePalette.Surface;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = ThemePalette.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius { get; set; } = 8f;

    public RoundedFlowPanel()
    {
        DoubleBuffered = true;
        BackColor = ThemePalette.Surface;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = CornerRadius * scale;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, radius);
        using var fill = new SolidBrush(FillColor);
        g.FillPath(fill, path);

        if (BorderColor != Color.Transparent)
        {
            using var pen = new Pen(BorderColor, 1f);
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class ModernSearchBox : Panel
{
    private readonly TextBox _inner = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Sidebar,
        ForeColor = ThemePalette.Text,
        Font = Typography.Body,
        ShortcutsEnabled = true
    };

    private bool _focused;

    internal TextBox InnerTextBox => _inner;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _inner.PlaceholderText;
        set => _inner.PlaceholderText = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string QueryText
    {
        get => _inner.Text;
        set
        {
            if (_inner.Text != value)
            {
                _inner.Text = value;
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PrefixIcon { get; set; } = "⌕";

    public event EventHandler? QueryChanged;
    public event KeyEventHandler? InputKeyDown;

    public ModernSearchBox()
    {
        BackColor = ThemePalette.Background;
        Height = 34;
        Cursor = Cursors.IBeam;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        Controls.Add(_inner);
        _inner.TextChanged += (_, e) => QueryChanged?.Invoke(this, e);
        _inner.KeyDown += (_, e) => InputKeyDown?.Invoke(this, e);
        _inner.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        _inner.LostFocus += (_, _) => { _focused = false; Invalidate(); };
        MouseDown += (_, _) =>
        {
            if (!_inner.Focused)
            {
                _inner.Focus();
            }
        };
    }

    public void FocusInput(bool selectAll = true)
    {
        _inner.Focus();
        if (selectAll)
        {
            _inner.SelectAll();
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_inner == null)
        {
            return;
        }

        float scale = DeviceDpi / 96f;
        int left = PrefixIcon.Length > 0 ? (int)Math.Round(28 * scale) : (int)Math.Round(10 * scale);
        int rightPad = (int)Math.Round(8 * scale);
        int innerHeight = _inner.PreferredHeight;
        int minHostH = innerHeight + (int)Math.Round(8 * scale);
        if (Height < minHostH)
        {
            Height = minHostH;
        }

        int top = Math.Max(2, (Height - innerHeight) / 2);
        if (_inner.BackColor != ThemePalette.Sidebar) _inner.BackColor = ThemePalette.Sidebar;
        if (_inner.ForeColor != ThemePalette.Text) _inner.ForeColor = ThemePalette.Text;
        var targetBounds = new Rectangle(left, top, Math.Max(24, Width - left - rightPad), innerHeight);
        if (_inner.Bounds != targetBounds)
        {
            _inner.Bounds = targetBounds;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, 7.5f * scale);
        using var fill = new SolidBrush(ThemePalette.Sidebar);
        g.FillPath(fill, path);

        using var pen = new Pen(_focused ? ThemePalette.Accent : ThemePalette.Border, _focused ? 1.5f : 1.1f);
        g.DrawPath(pen, path);

        if (PrefixIcon.Length > 0)
        {
            int iconW = (int)Math.Round(28 * scale);
            TextRenderer.DrawText(
                g,
                PrefixIcon,
                Typography.Body,
                new Rectangle(4, 0, iconW, Height),
                _focused ? ThemePalette.Accent : ThemePalette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}

/// <summary>
/// Sleek dark numeric stepper replacing WinForms NumericUpDown's bright-white native spin buttons.
/// </summary>
internal sealed class DarkNumericInput : Panel
{
    private readonly TextBox _edit = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Sidebar,
        ForeColor = ThemePalette.Text,
        Font = Typography.Small,
        TextAlign = HorizontalAlignment.Center,
        ImeMode = ImeMode.Disable
    };
    private readonly ModernButton _minus;
    private readonly ModernButton _plus;

    private decimal _value;
    private bool _focused;
    private bool _updatingText;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Minimum { get; set; } = 0m;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Maximum { get; set; } = 100m;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Increment { get; set; } = 1m;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int DecimalPlaces { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal Value
    {
        get => _value;
        set
        {
            decimal clamped = Math.Clamp(Math.Round(value, DecimalPlaces), Minimum, Maximum);
            bool changed = clamped != _value;
            _value = clamped;
            SyncText();
            if (changed)
            {
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public event EventHandler? ValueChanged;

    public DarkNumericInput()
    {
        BackColor = ThemePalette.Background;
        Height = 30;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        _minus = new ModernButton
        {
            Text = "−",
            AutoSize = false,
            StyleKind = ButtonStyleKind.Subtle,
            Compact = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            TabStop = false
        };
        _plus = new ModernButton
        {
            Text = "+",
            AutoSize = false,
            StyleKind = ButtonStyleKind.Subtle,
            Compact = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            TabStop = false
        };

        _minus.Click += (_, _) => Value -= Increment;
        _plus.Click += (_, _) => Value += Increment;

        _edit.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        _edit.LostFocus += (_, _) => { _focused = false; CommitText(); Invalidate(); };
        _edit.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                CommitText();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                Value += Increment;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Down)
            {
                Value -= Increment;
                e.SuppressKeyPress = true;
            }
        };

        Controls.AddRange([_minus, _edit, _plus]);
        SyncText();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_minus == null || _plus == null)
        {
            return;
        }

        float scale = DeviceDpi / 96f;
        int editH = _edit.PreferredHeight;
        int minHostH = editH + (int)Math.Round(8 * scale);
        if (Height < minHostH)
        {
            Height = minHostH;
        }

        int pad = 3;
        int btnW = Math.Min((int)Math.Round(18 * scale), Math.Max(14, (Width - 36) / 3));
        int btnH = Math.Max(14, Height - pad * 2);

        _minus.SetBounds(pad, pad, btnW, btnH);
        _plus.SetBounds(Math.Max(pad + btnW + 16, Width - btnW - pad), pad, btnW, btnH);

        int editTop = Math.Max(2, (Height - editH) / 2);
        int editLeft = btnW + pad + 2;
        int editWidth = Math.Max(18, Width - (btnW + pad) * 2 - 4);
        if (_edit.BackColor != ThemePalette.Sidebar) _edit.BackColor = ThemePalette.Sidebar;
        if (_edit.ForeColor != ThemePalette.Text) _edit.ForeColor = ThemePalette.Text;
        var targetBounds = new Rectangle(editLeft, editTop, editWidth, editH);
        if (_edit.Bounds != targetBounds)
        {
            _edit.Bounds = targetBounds;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Sidebar : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Math.Max(2f, Width - 1.75f), Math.Max(2f, Height - 1.75f));
        using var path = ThemeApplier.CreateRoundedRect(rect, 6.5f * scale);
        using var fill = new SolidBrush(ThemePalette.Sidebar);
        g.FillPath(fill, path);

        using var pen = new Pen(_focused ? ThemePalette.Accent : ThemePalette.Border, _focused ? 1.4f : 1.1f);
        g.DrawPath(pen, path);
    }

    private void CommitText()
    {
        if (_updatingText)
        {
            return;
        }

        if (decimal.TryParse(_edit.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed))
        {
            decimal clamped = Math.Clamp(Math.Round(parsed, DecimalPlaces), Minimum, Maximum);
            bool changed = clamped != _value;
            _value = clamped;
            SyncText(forceWhenFocused: true);
            if (changed)
            {
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        else
        {
            SyncText(forceWhenFocused: true);
        }
    }

    private void SyncText(bool forceWhenFocused = false)
    {
        if (_edit.Focused && !forceWhenFocused)
        {
            return;
        }

        _updatingText = true;
        try
        {
            string format = DecimalPlaces > 0 ? "F" + DecimalPlaces : "F0";
            string formatted = _value.ToString(format, CultureInfo.InvariantCulture);
            if (_edit.Text != formatted)
            {
                _edit.Text = formatted;
            }
        }
        finally
        {
            _updatingText = false;
        }
    }
}

internal sealed class ProfileNameDialog : Form
{
    private readonly ModernSearchBox _input;
    private readonly ModernCheckBox? _copyCheck;

    public string EnteredName => _input.QueryText.Trim();
    public bool CopyCurrentLayout => _copyCheck?.Checked == true;

    private ProfileNameDialog(string title, string prompt, string initialValue, bool showCopyOption)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = title;
        Icon = BrandVisuals.AppIcon;
        Font = Typography.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
        ClientSize = new Size(S(396), S(showCopyOption ? 198 : 164));

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = showCopyOption ? 4 : 3,
            Padding = new Padding(S(18))
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var label = new Label { Text = prompt, AutoSize = true, ForeColor = ThemePalette.TextSecondary, Margin = new Padding(0, 0, 0, S(8)) };
        _input = new ModernSearchBox
        {
            PrefixIcon = "✎",
            QueryText = initialValue,
            PlaceholderText = "输入自定义方案名称",
            Dock = DockStyle.Fill,
            Height = S(34),
            Margin = new Padding(0, 0, 0, S(10))
        };

        root.Controls.Add(label, 0, 0);
        root.Controls.Add(_input, 0, 1);

        int buttonRow = 2;
        if (showCopyOption)
        {
            _copyCheck = new ModernCheckBox
            {
                Text = "复制当前方案的按键布局",
                Checked = true,
                Margin = new Padding(0, 0, 0, S(10))
            };
            root.Controls.Add(_copyCheck, 0, 2);
            buttonRow = 3;
        }

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false
        };
        var ok = ModernButton.Create("确定", primary: true);
        var cancel = ModernButton.Create("取消");
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, buttonRow);

        _input.InputKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && EnteredName.Length > 0)
            {
                e.SuppressKeyPress = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
        };

        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;
        ThemeApplier.Apply(this);
        Shown += (_, _) => _input.FocusInput();
    }

    public static (bool Confirmed, string Name, bool CopyCurrent) Show(
        IWin32Window owner,
        string title,
        string prompt,
        string initialValue = "",
        bool showCopyOption = false)
    {
        using var dialog = new ProfileNameDialog(title, prompt, initialValue, showCopyOption);
        bool ok = dialog.ShowDialog(owner) == DialogResult.OK && dialog.EnteredName.Length > 0;
        return (ok, dialog.EnteredName, dialog.CopyCurrentLayout);
    }
}
