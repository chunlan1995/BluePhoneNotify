using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace PhoneNotify.UI.Theme;

internal enum ButtonStyleKind
{
    Standard,
    Primary,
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

        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        float scale = DeviceDpi / 96f;
        int minH = (int)Math.Round((Compact ? 28 : 32) * scale);
        return new Size(
            Math.Max(MinimumSize.Width, text.Width + Padding.Horizontal + 6),
            Math.Max(minH, text.Height + Padding.Vertical + 4));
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
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = (Compact ? 6f : 7.5f) * scale;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);

        if (StyleKind == ButtonStyleKind.Navigation)
        {
            PaintNavigation(g, rect, radius, scale);
            return;
        }

        bool accentStyle = StyleKind == ButtonStyleKind.Primary;
        Color fill;
        Color border;
        Color textColor;

        if (!Enabled)
        {
            fill = ThemePalette.Surface;
            border = ThemePalette.Divider;
            textColor = ThemePalette.Muted;
        }
        else if (accentStyle)
        {
            fill = _pressed ? ThemePalette.AccentPressed : _hover ? ThemePalette.AccentHover : ThemePalette.Accent;
            border = fill;
            textColor = Color.White;
        }
        else if (Selected)
        {
            fill = _pressed ? ThemePalette.Pressed : ThemePalette.AccentSoft;
            border = ThemePalette.Accent;
            textColor = ThemePalette.Text;
        }
        else if (StyleKind == ButtonStyleKind.Subtle)
        {
            fill = _pressed ? ThemePalette.Pressed : _hover ? ThemePalette.SurfaceElevated : Color.Transparent;
            border = _hover ? ThemePalette.Border : Color.Transparent;
            textColor = _hover ? ThemePalette.Text : ThemePalette.TextSecondary;
        }
        else
        {
            fill = _pressed ? ThemePalette.Pressed : _hover ? ThemePalette.Hover : ThemePalette.Surface;
            border = _hover ? ThemePalette.Accent : ThemePalette.Border;
            textColor = ThemePalette.Text;
        }

        using var path = ThemeApplier.CreateRoundedRect(rect, radius);
        if (fill != Color.Transparent)
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
        }

        if (border != Color.Transparent)
        {
            using var pen = new Pen(Focused && ShowFocusCues ? ThemePalette.Accent : border, 1f);
            g.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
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
                    ? Color.FromArgb(31, 33, 40)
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

internal sealed class ModernComboBox : ComboBox
{
    private bool _hover;

    public ModernComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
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
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);
        using var path = ThemeApplier.CreateRoundedRect(rect, 7f * scale);
        using var fill = new SolidBrush(_hover ? ThemePalette.Hover : ThemePalette.Surface);
        g.FillPath(fill, path);

        Color borderColor = Focused ? ThemePalette.Accent : _hover ? ThemePalette.Accent : ThemePalette.Border;
        using var border = new Pen(borderColor, 1f);
        g.DrawPath(border, path);

        int padLeft = (int)Math.Round(10 * scale);
        int chevronReserve = (int)Math.Round(28 * scale);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(padLeft, 0, Math.Max(1, Width - padLeft - chevronReserve), Height),
            Enabled ? ThemePalette.Text : ThemePalette.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        using var pen = new Pen(ThemePalette.Muted, 1.5f);
        float cx = Width - 14f * scale;
        float cy = Height / 2f;
        float arm = 3.5f * scale;
        g.DrawLines(pen, [new PointF(cx - arm, cy - arm * 0.55f), new PointF(cx, cy + arm * 0.55f), new PointF(cx + arm, cy - arm * 0.55f)]);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var brush = new SolidBrush(selected ? ThemePalette.Hover : ThemePalette.SurfaceElevated);
        e.Graphics.FillRectangle(brush, e.Bounds);

        if (e.Index >= 0 && e.Index < Items.Count)
        {
            var bounds = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 10), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                GetItemText(Items[e.Index]),
                Font,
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
    public float CornerRadius { get; set; } = 9f;

    public RoundedPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);
        using var path = ThemeApplier.CreateRoundedRect(rect, CornerRadius * scale);
        using var fill = new SolidBrush(FillColor);
        g.FillPath(fill, path);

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
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);
        using var path = ThemeApplier.CreateRoundedRect(rect, CornerRadius * scale);
        using var fill = new SolidBrush(FillColor);
        g.FillPath(fill, path);

        if (BorderColor != Color.Transparent)
        {
            using var pen = new Pen(BorderColor, 1f);
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class ModernSearchBox : UserControl
{
    private readonly TextBox _inner = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Surface,
        ForeColor = ThemePalette.Text
    };

    private bool _focused;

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
        set => _inner.Text = value;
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
        Click += (_, _) => _inner.Focus();
    }

    public void FocusInput()
    {
        _inner.Focus();
        _inner.SelectAll();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_inner == null)
        {
            return;
        }

        float scale = DeviceDpi / 96f;
        int left = PrefixIcon.Length > 0 ? (int)Math.Round(30 * scale) : (int)Math.Round(10 * scale);
        int rightPad = (int)Math.Round(10 * scale);
        int innerHeight = _inner.PreferredHeight;
        int top = Math.Max(2, (Height - innerHeight) / 2);
        _inner.SetBounds(left, top, Math.Max(20, Width - left - rightPad), innerHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);
        using var path = ThemeApplier.CreateRoundedRect(rect, 7.5f * scale);
        using var fill = new SolidBrush(ThemePalette.Surface);
        g.FillPath(fill, path);

        using var pen = new Pen(_focused ? ThemePalette.Accent : ThemePalette.Border, _focused ? 1.4f : 1f);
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
internal sealed class DarkNumericInput : UserControl
{
    private readonly TextBox _edit = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Surface,
        ForeColor = ThemePalette.Text,
        Font = Typography.Small,
        TextAlign = HorizontalAlignment.Center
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
        int btnW = (int)Math.Round(18 * scale);
        int pad = 3;
        int btnH = Math.Max(14, Height - pad * 2);

        _minus.SetBounds(pad, pad, btnW, btnH);
        _plus.SetBounds(Width - btnW - pad, pad, btnW, btnH);

        int editH = _edit.PreferredHeight;
        int editTop = Math.Max(pad, (Height - editH) / 2);
        _edit.SetBounds(btnW + pad + 1, editTop, Math.Max(26, Width - (btnW + pad) * 2 - 2), editH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color backdrop = Parent is DarkNumericInput ? ThemePalette.Surface : (Parent?.BackColor ?? ThemePalette.Background);
        g.Clear(backdrop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        var rect = new RectangleF(0.75f, 0.75f, Width - 1.75f, Height - 1.75f);
        using var path = ThemeApplier.CreateRoundedRect(rect, 6.5f * scale);
        using var fill = new SolidBrush(ThemePalette.Surface);
        g.FillPath(fill, path);

        using var pen = new Pen(_focused ? ThemePalette.Accent : ThemePalette.Border, _focused ? 1.3f : 1f);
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
            Value = parsed;
        }
        else
        {
            SyncText();
        }
    }

    private void SyncText()
    {
        _updatingText = true;
        try
        {
            string format = DecimalPlaces > 0 ? "F" + DecimalPlaces : "F0";
            _edit.Text = _value.ToString(format, CultureInfo.InvariantCulture);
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
    private readonly CheckBox? _copyCheck;

    public string EnteredName => _input.QueryText.Trim();
    public bool CopyCurrentLayout => _copyCheck?.Checked == true;

    private ProfileNameDialog(string title, string prompt, string initialValue, bool showCopyOption)
    {
        Text = title;
        Font = Typography.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(370, showCopyOption ? 182 : 150);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = showCopyOption ? 4 : 3,
            Padding = new Padding(18)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var label = new Label { Text = prompt, AutoSize = true, ForeColor = ThemePalette.Muted, Margin = new Padding(0, 0, 0, 8) };
        _input = new ModernSearchBox
        {
            PrefixIcon = "",
            QueryText = initialValue,
            PlaceholderText = "输入方案名称",
            Dock = DockStyle.Fill,
            Height = 34,
            Margin = new Padding(0, 0, 0, 10)
        };

        root.Controls.Add(label, 0, 0);
        root.Controls.Add(_input, 0, 1);

        int buttonRow = 2;
        if (showCopyOption)
        {
            _copyCheck = new CheckBox
            {
                Text = "复制当前方案的按键布局",
                Checked = true,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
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
