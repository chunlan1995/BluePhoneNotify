using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Messages;

internal sealed class MessageBrowserView : UserControl
{
    private const int PageSize = 30;

    private readonly Dictionary<string, PhoneMessage> _items = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedIds = new(StringComparer.Ordinal);
    private readonly List<MessageBubbleCard> _cardPool = [];
    private readonly ContextMenuStrip _sharedCopyMenu = new();
    private readonly System.Windows.Forms.Timer _searchDebounce = new() { Interval = 150 };

    private readonly ModernSearchBox _search = new()
    {
        PlaceholderText = "搜索联系人、短信内容或设备 (Ctrl+F)",
        Dock = DockStyle.Fill,
        AccessibleName = "搜索短信"
    };
    private readonly ModernComboBox _category = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill,
        AccessibleName = "消息类型"
    };
    private readonly FlowLayoutPanel _cards = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Padding = new Padding(0, 6, 0, 6)
    };
    private readonly Label _emptyLabel = new()
    {
        AutoSize = true,
        Padding = new Padding(16, 28, 16, 28),
        ForeColor = ThemePalette.Muted,
        Visible = false
    };
    private readonly Label _count = new()
    {
        AutoSize = true,
        ForeColor = ThemePalette.Muted,
        Font = Typography.Small,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly ModernButton _previous = ModernButton.Create("上一页", compact: true);
    private readonly ModernButton _next = ModernButton.Create("下一页", compact: true);

    private int _page;

    public MessageBrowserView()
    {
        Dock = DockStyle.Fill;
        BackColor = ThemePalette.Background;

        _sharedCopyMenu.Items.Add("复制正文", null, (_, _) => CopyFromContextMenu());
        ThemeApplier.Apply(_sharedCopyMenu);

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ScaleDpi(42)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleDpi(118)));

        _category.Items.AddRange(["全部消息", "短信", "通知"]);
        _category.SelectedIndex = 0;
        _search.Margin = new Padding(0, 2, 8, 6);
        _category.Margin = new Padding(0, 3, 0, 6);
        searchRow.Controls.Add(_search, 0, 0);
        searchRow.Controls.Add(_category, 1, 0);

        // Single clean footer row: count on left, prev/next aligned right
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 6, 0, 0),
            Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var navButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _next.Margin = Padding.Empty;
        navButtons.Controls.AddRange([_previous, _next]);
        footer.Controls.Add(_count, 0, 0);
        footer.Controls.Add(navButtons, 1, 0);

        _cards.Controls.Add(_emptyLabel);
        layout.Controls.Add(searchRow, 0, 0);
        layout.Controls.Add(_cards, 0, 1);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _page = 0;
            Render(resetScroll: true);
        };

        _search.QueryChanged += (_, _) =>
        {
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        _category.SelectedIndexChanged += (_, _) =>
        {
            _searchDebounce.Stop();
            _page = 0;
            Render(resetScroll: true);
        };
        _previous.Click += (_, _) =>
        {
            _page--;
            Render(resetScroll: true);
        };
        _next.Click += (_, _) =>
        {
            _page++;
            Render(resetScroll: true);
        };
        _cards.ClientSizeChanged += (_, _) => SizeVisibleCards();

        WireDragToScroll(_cards);
        ThemeApplier.Apply(this);
        Render(resetScroll: true);
    }

    public void FocusSearch()
    {
        _search.FocusInput();
    }

    public void UpdateMessages(IEnumerable<PhoneMessage> messages)
    {
        int savedScroll = -_cards.AutoScrollPosition.Y;
        bool any = false;
        foreach (var message in messages)
        {
            _items[message.Id] = message;
            any = true;
        }

        if (!any && _items.Count > 0)
        {
            return;
        }

        Render(resetScroll: false);
        _cards.AutoScrollPosition = new Point(0, savedScroll);
    }

    internal void FlushSearchNow()
    {
        _searchDebounce.Stop();
        _page = 0;
        Render(resetScroll: true);
    }

    private void Render(bool resetScroll)
    {
        var category = (MessageCategory)Math.Clamp(_category.SelectedIndex, 0, 2);
        var matches = MessageQuery.Filter(_items.Values, _search.QueryText, category);
        int totalPages = Math.Max(1, (matches.Count + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 0, totalPages - 1);

        var pageItems = matches.Skip(_page * PageSize).Take(PageSize).ToList();

        _cards.SuspendLayout();
        try
        {
            if (pageItems.Count == 0)
            {
                _emptyLabel.Text = _items.Count == 0
                    ? "暂无消息\n连接 USB 手机后，现有短信会自动显示在这里。"
                    : "没有找到匹配的消息";
                _emptyLabel.Visible = true;
            }
            else
            {
                _emptyLabel.Visible = false;
            }

            while (_cardPool.Count < pageItems.Count)
            {
                var card = new MessageBubbleCard(pageItems[_cardPool.Count], false, _sharedCopyMenu);
                card.ExpansionChanged += OnCardExpansionChanged;
                WireDragToScroll(card, card.Toggle);
                foreach (Control child in card.Controls)
                {
                    WireDragToScroll(child, card.Toggle);
                }

                _cardPool.Add(card);
                _cards.Controls.Add(card);
            }

            for (int i = 0; i < _cardPool.Count; i++)
            {
                var card = _cardPool[i];
                if (i < pageItems.Count)
                {
                    var message = pageItems[i];
                    card.Bind(message, _expandedIds.Contains(message.Id));
                    card.Visible = true;
                }
                else
                {
                    card.Visible = false;
                }
            }

            SizeVisibleCards();
        }
        finally
        {
            _cards.ResumeLayout(performLayout: true);
        }

        if (resetScroll)
        {
            _cards.AutoScrollPosition = Point.Empty;
        }

        _count.Text = $"共 {_items.Count} 条 · 匹配 {matches.Count} 条 · 第 {_page + 1}/{totalPages} 页";
        _previous.Enabled = _page > 0;
        _next.Enabled = _page + 1 < totalPages;
    }

    private void SizeVisibleCards()
    {
        int inset = (int)Math.Round(24f * DeviceDpi / 96f);
        int cardWidth = Math.Max(180, _cards.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - inset - 8);

        foreach (var card in _cardPool)
        {
            if (!card.Visible)
            {
                continue;
            }

            card.Margin = card.Sent ? new Padding(inset, 0, 0, 8) : new Padding(0, 0, inset, 8);
            if (card.Width != cardWidth)
            {
                card.Width = cardWidth;
            }
            else
            {
                card.ApplyCardLayout();
            }
        }
    }

    private void OnCardExpansionChanged(string id, bool expanded)
    {
        if (expanded)
        {
            _expandedIds.Add(id);
        }
        else
        {
            _expandedIds.Remove(id);
        }
    }

    private void CopyFromContextMenu()
    {
        Control? source = _sharedCopyMenu.SourceControl;
        while (source != null && source is not MessageBubbleCard)
        {
            source = source.Parent;
        }

        if (source is MessageBubbleCard card)
        {
            card.CopyBody();
        }
    }

    private void WireDragToScroll(Control control, Action? onTap = null)
    {
        Point origin = Point.Empty;
        int startScroll = 0;
        bool pressed = false;
        bool dragging = false;
        Cursor idleCursor = onTap == null ? Cursors.Default : Cursors.Hand;

        void UpdateDrag(Point screenPointer)
        {
            int deltaY = screenPointer.Y - origin.Y;
            if (Math.Abs(deltaY) >= SystemInformation.DragSize.Height ||
                Math.Abs(screenPointer.X - origin.X) >= SystemInformation.DragSize.Width)
            {
                dragging = true;
            }

            if (dragging)
            {
                control.Cursor = Cursors.SizeNS;
                _cards.AutoScrollPosition = new Point(0, Math.Max(0, startScroll - deltaY));
            }
        }

        control.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            origin = control.PointToScreen(e.Location);
            startScroll = -_cards.AutoScrollPosition.Y;
            pressed = true;
            dragging = false;
            control.Capture = true;
        };

        control.MouseMove += (_, e) =>
        {
            if (pressed)
            {
                UpdateDrag(control.PointToScreen(e.Location));
            }
        };

        control.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !pressed)
            {
                return;
            }

            UpdateDrag(control.PointToScreen(e.Location));
            bool clicked = !dragging;
            pressed = false;
            control.Capture = false;
            control.Cursor = idleCursor;
            if (clicked)
            {
                onTap?.Invoke();
            }
        };

        control.MouseCaptureChanged += (_, _) =>
        {
            if (!control.Capture)
            {
                pressed = false;
                control.Cursor = idleCursor;
            }
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _searchDebounce.Stop();
            _searchDebounce.Dispose();
            _sharedCopyMenu.Dispose();
        }

        base.Dispose(disposing);
    }
}
