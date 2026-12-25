using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using PhoneNotify.Domain;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Messages;

internal sealed class MessageBubbleCard : Panel
{
    private readonly Label _heading;
    private readonly Label _meta;
    private readonly Label _body;
    private readonly Label _expand;
    private readonly ContextMenuStrip? _ownedMenu;

    private Color _bubbleColor;
    private Color _borderColor;
    private Color _badgeColor;
    private string _badgeText = "";
    private bool _expanded;
    private bool _canExpand;
    private bool _layingOut;
    private bool _hovered;

    public string MessageId { get; private set; } = "";
    public bool Sent { get; private set; }
    public bool Expanded => _expanded;
    public bool CanExpand => _canExpand;
    public string BodyText => _body.Text;

    public event Action<string, bool>? ExpansionChanged;

    public MessageBubbleCard(PhoneMessage message, bool expanded = false, ContextMenuStrip? sharedCopyMenu = null)
    {
        BackColor = ThemePalette.Background;
        Margin = new Padding(0, 0, 0, 8);
        TabStop = true;
        Cursor = Cursors.Hand;
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        _heading = new Label
        {
            Font = Typography.CardHeading,
            ForeColor = ThemePalette.Text,
            AutoEllipsis = true,
            UseMnemonic = false,
            Cursor = Cursors.Hand
        };
        _meta = new Label
        {
            Font = Typography.Caption,
            ForeColor = ThemePalette.Muted,
            AutoEllipsis = true,
            UseMnemonic = false,
            Cursor = Cursors.Hand
        };
        _body = new Label
        {
            Font = Typography.CardBody,
            ForeColor = ThemePalette.Text,
            UseMnemonic = false,
            Cursor = Cursors.Hand
        };
        _expand = new Label
        {
            Font = Typography.SmallBold,
            ForeColor = ThemePalette.Accent,
            UseMnemonic = false,
            Cursor = Cursors.Hand
        };

        Controls.AddRange([_heading, _meta, _body, _expand]);

        if (sharedCopyMenu == null)
        {
            _ownedMenu = new ContextMenuStrip();
            _ownedMenu.Items.Add("复制正文", null, (_, _) => CopyBody());
            ThemeApplier.Apply(_ownedMenu);
            sharedCopyMenu = _ownedMenu;
        }

        ContextMenuStrip = sharedCopyMenu;
        foreach (Control child in Controls)
        {
            child.ContextMenuStrip = sharedCopyMenu;
            child.MouseEnter += (_, _) => SetHovered(true);
            child.MouseLeave += (_, _) => UpdateHoverFromCursor();
        }

        MouseEnter += (_, _) => SetHovered(true);
        MouseLeave += (_, _) => UpdateHoverFromCursor();

        Width = 600;
        Bind(message, expanded);
    }

    public void Bind(PhoneMessage message, bool expanded)
    {
        MessageId = message.Id;
        Sent = message.IsSentSms;
        _expanded = expanded;

        _bubbleColor = Sent ? ThemePalette.SentBubble : ThemePalette.ReceivedBubble;
        _borderColor = Sent ? ThemePalette.SentBubbleBorder : ThemePalette.Border;

        if (message.IsNotification)
        {
            _badgeText = message.Kind.Replace("通知 / ", "");
            _badgeColor = ThemePalette.Warning;
        }
        else if (Sent)
        {
            _badgeText = "已发送";
            _badgeColor = ThemePalette.Accent;
        }
        else
        {
            _badgeText = message.Kind == "短信" ? "短信" : message.Kind.Replace("短信 / ", "");
            _badgeColor = ThemePalette.Success;
        }

        _heading.Text = string.IsNullOrWhiteSpace(message.Title) || message.Title == "NULL"
            ? "未知联系人"
            : message.Title;
        _meta.Text = $"{message.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}  ·  {message.Device}";
        _body.Text = message.Body;

        UpdateChildBackColors();
        ApplyCardLayout();
        Invalidate();
    }

    public void Toggle()
    {
        if (!_canExpand)
        {
            return;
        }

        _expanded = !_expanded;
        ExpansionChanged?.Invoke(MessageId, _expanded);
        ApplyCardLayout();
        Invalidate();
    }

    public void CopyBody()
    {
        try
        {
            if (_body.Text.Length > 0)
            {
                Clipboard.SetText(_body.Text);
            }
        }
        catch (ExternalException)
        {
            MessageBox.Show(this, "剪贴板暂时被占用，请稍后再试。", "复制正文");
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Toggle();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.C)
        {
            CopyBody();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_body == null || _layingOut)
        {
            return;
        }

        ApplyCardLayout();
    }

    internal void ApplyCardLayout()
    {
        if (_layingOut)
        {
            return;
        }

        _layingOut = true;
        try
        {
            int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);
            int padX = Scale(15);
            int width = Math.Max(Scale(100), ClientSize.Width - padX * 2);

            // Reserve space on top-right for painted category badge pill
            int badgeReserve = Scale(88);
            _heading.SetBounds(padX, Scale(10), Math.Max(Scale(60), width - badgeReserve), Scale(24));
            _meta.SetBounds(padX, Scale(34), width, Scale(18));

            int measured = TextRenderer.MeasureText(
                _body.Text.Length == 0 ? " " : _body.Text,
                _body.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Scale(6);

            int collapsed = _body.Font.Height * 4 + Scale(6);
            _canExpand = measured > collapsed;
            int bodyHeight = _canExpand && !_expanded ? collapsed : measured;

            _body.SetBounds(padX, Scale(56), width, bodyHeight);
            _expand.Visible = _canExpand;
            _expand.Text = _expanded ? "收起全文 ∧" : "展开全文 ∨";
            _expand.SetBounds(padX, _body.Bottom + Scale(5), width, Scale(22));

            AccessibleName = $"{_heading.Text}，{(_canExpand ? _expanded ? "已展开，按空格收起" : "已折叠，按空格展开" : "短信")}";

            int desiredHeight = _body.Bottom + Scale(_canExpand ? 34 : 12);
            if (Height != desiredHeight)
            {
                Height = desiredHeight;
            }
        }
        finally
        {
            _layingOut = false;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = 11f * scale;
        Color currentFill = GetCurrentFillColor();
        Color currentBorder = _hovered ? ThemePalette.Accent : _borderColor;

        var cardRect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
        using var path = ThemeApplier.CreateRoundedRect(cardRect, radius);
        using var fill = new SolidBrush(currentFill);
        g.FillPath(fill, path);

        // Subtle left-edge category accent bar for instant visual scanning
        float barH = Math.Max(16f * scale, Height - 22f * scale);
        var barRect = new RectangleF(4.5f * scale, (Height - barH) / 2f, 3f * scale, barH);
        using (var barPath = ThemeApplier.CreateRoundedRect(barRect, 1.5f * scale))
        using (var barBrush = new SolidBrush(Color.FromArgb(_hovered ? 235 : 175, _badgeColor)))
        {
            g.FillPath(barBrush, barPath);
        }

        using var pen = new Pen(currentBorder, _hovered ? 1.25f : 1f);
        g.DrawPath(pen, path);

        // Draw crisp top-right semantic pill badge
        if (_badgeText.Length > 0)
        {
            var textSize = TextRenderer.MeasureText(_badgeText, Typography.Caption, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int pillW = Math.Min((int)Math.Round(84 * scale), textSize.Width + (int)Math.Round(14 * scale));
            int pillH = (int)Math.Round(20 * scale);
            int pillX = Width - (int)Math.Round(14 * scale) - pillW;
            int pillY = (int)Math.Round(11 * scale);

            var pillRect = new RectangleF(pillX, pillY, pillW, pillH);
            using var pillPath = ThemeApplier.CreateRoundedRect(pillRect, pillH / 2f);
            using var pillFill = new SolidBrush(Color.FromArgb(34, _badgeColor));
            using var pillPen = new Pen(Color.FromArgb(95, _badgeColor), 1f);
            g.FillPath(pillFill, pillPath);
            g.DrawPath(pillPen, pillPath);

            TextRenderer.DrawText(
                g,
                _badgeText,
                Typography.Caption,
                Rectangle.Round(pillRect),
                _badgeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        if (Focused)
        {
            ControlPaint.DrawFocusRectangle(g, new Rectangle(8, 8, Math.Max(1, Width - 16), Math.Max(1, Height - 16)));
        }
    }

    private Color GetCurrentFillColor() =>
        _hovered
            ? ControlPaint.Light(_bubbleColor, 0.06f)
            : _bubbleColor;

    private void SetHovered(bool value)
    {
        if (_hovered == value)
        {
            return;
        }

        _hovered = value;
        UpdateChildBackColors();
        Invalidate();
    }

    private void UpdateHoverFromCursor()
    {
        if (!IsDisposed && IsHandleCreated)
        {
            SetHovered(ClientRectangle.Contains(PointToClient(Cursor.Position)));
        }
    }

    private void UpdateChildBackColors()
    {
        Color bg = GetCurrentFillColor();
        foreach (Control child in Controls)
        {
            child.BackColor = bg;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ownedMenu?.Dispose();
        }

        base.Dispose(disposing);
    }
}
