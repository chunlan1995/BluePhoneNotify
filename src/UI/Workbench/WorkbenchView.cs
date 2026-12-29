using System.ComponentModel;
using System.Drawing.Drawing2D;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

internal sealed class ViewportCanvas : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Bitmap? StaticImage { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<bool>? IsLiveStreamingProvider { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<Rectangle>? ImageBoundsProvider { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<PaintEventArgs>? EditOverlayPainter { get; set; }

    public ViewportCanvas()
    {
        DoubleBuffered = true;
        AllowDrop = true;
        TabStop = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (StaticImage != null)
        {
            var bounds = ImageBoundsProvider?.Invoke() ?? ClientRectangle;
            g.DrawImage(StaticImage, bounds);
            if (bounds.Width > 4 && bounds.Height > 4)
            {
                using var bezelPen = new Pen(Color.FromArgb(65, 110, 145, 215), 1f);
                g.DrawRectangle(bezelPen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            }
        }
        else if (IsLiveStreamingProvider?.Invoke() != true)
        {
            PaintReadyCenterpiece(g);
        }

        EditOverlayPainter?.Invoke(e);
        base.OnPaint(e);
    }

    private void PaintReadyCenterpiece(Graphics g)
    {
        if (ClientSize.Width < 220 || ClientSize.Height < 140)
        {
            return;
        }

        float scale = DeviceDpi / 96f;
        float cardW = Math.Min(ClientSize.Width - 32f * scale, 480f * scale);
        float cardH = Math.Min(ClientSize.Height - 24f * scale, 210f * scale);
        var cardRect = new RectangleF((ClientSize.Width - cardW) / 2f, (ClientSize.Height - cardH) / 2f, cardW, cardH);

        using (var cardPath = ThemeApplier.CreateRoundedRect(cardRect, 14f * scale))
        using (var cardGrad = new LinearGradientBrush(
                   cardRect,
                   Color.FromArgb(215, 24, 30, 42),
                   Color.FromArgb(225, 16, 20, 28),
                   LinearGradientMode.Vertical))
        using (var borderPen = new Pen(Color.FromArgb(110, 68, 96, 152), 1f))
        {
            g.FillPath(cardGrad, cardPath);
            g.DrawPath(borderPen, cardPath);
        }

        float iconSize = 42f * scale;
        var iconRect = new RectangleF(cardRect.X + (cardW - iconSize) / 2f, cardRect.Y + 20f * scale, iconSize, iconSize);
        BrandVisuals.DrawEmblem(g, iconRect);

        int titleY = (int)Math.Round(iconRect.Bottom + 12f * scale);
        TextRenderer.DrawText(
            g,
            "USB 手机实时模拟器工作台",
            Typography.SectionTitle,
            new Rectangle((int)cardRect.X + 12, titleY, (int)cardW - 24, (int)Math.Round(26 * scale)),
            ThemePalette.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        int subY = titleY + (int)Math.Round(26 * scale);
        TextRenderer.DrawText(
            g,
            "开启手机 USB 调试接入电脑即自动连接 · 支持 120FPS / RAW 低延迟音频",
            Typography.Small,
            new Rectangle((int)cardRect.X + 16, subY, (int)cardW - 32, (int)Math.Round(22 * scale)),
            ThemePalette.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        // Keycap shortcut pills row
        int pillY = subY + (int)Math.Round(30 * scale);
        if (pillY + 24 * scale < cardRect.Bottom - 10)
        {
            var pills = new[] { "F8 键鼠游玩", "Alt 呼出鼠标", "F12 键位透视", "F11 全屏" };
            int gap = (int)Math.Round(6 * scale);
            int pillH = (int)Math.Round(22 * scale);
            var widths = pills.Select(p =>
                TextRenderer.MeasureText(p, Typography.Caption, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width +
                (int)Math.Round(14 * scale)).ToArray();
            int totalW = widths.Sum() + gap * (pills.Length - 1);
            int curX = (int)Math.Round(cardRect.X + (cardW - totalW) / 2f);

            for (int i = 0; i < pills.Length; i++)
            {
                var pRect = new RectangleF(curX, pillY, widths[i], pillH);
                using var pPath = ThemeApplier.CreateRoundedRect(pRect, pillH / 2f);
                using var pFill = new SolidBrush(ThemePalette.Surface);
                using var pPen = new Pen(ThemePalette.Border, 1f);
                g.FillPath(pFill, pPath);
                g.DrawPath(pPen, pPath);
                TextRenderer.DrawText(
                    g,
                    pills[i],
                    Typography.Caption,
                    Rectangle.Round(pRect),
                    ThemePalette.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                curX += widths[i] + gap;
            }
        }
    }
}

internal sealed class WorkbenchView : UserControl
{
    private readonly WorkbenchController _controller;
    private readonly RawInputReceiver _rawInput = new();

    private readonly TableLayoutPanel _outerSplitGrid;
    private readonly Panel _leftEmulatorColumn;
    private readonly RoundedFlowPanel _primaryToolbar;
    private readonly RoundedFlowPanel _utilityBar;
    private readonly Panel _imeBar;
    private readonly ModernSearchBox _imeInput;
    private readonly Panel _headerGap;
    private readonly TableLayoutPanel _bottomBar;

    private readonly ModernComboBox _profileBox = new() { Width = 136, Margin = new Padding(0, 2, 5, 0) };
    private readonly ModernButton _newProfileButton = ModernButton.Create("新建方案", compact: true);
    private readonly ModernButton _renameProfileButton = ModernButton.Create("改名", compact: true);
    private readonly ModernButton _manageProfilesButton = ModernButton.Create("方案 ⋯", compact: true);
    private readonly ContextMenuStrip _profileMenu = new();
    private readonly ToolStripMenuItem _deleteProfileMenuItem;

    private readonly ModernButton _editToggle = ModernButton.Create("编辑键位", compact: true);
    private readonly ModernButton _saveToggle = ModernButton.Create("保存方案", compact: true);
    private readonly ModernButton _hudToggle = ModernButton.Create("键位提示 · F12", compact: true);
    private readonly ModernButton _captureToggle = ModernButton.Create("▶ 开始游玩 · F8", primary: true, compact: true);

    private readonly ModernButton _deviceBoxAdbBtn = ModernButton.Create("ADB诊断", compact: true);
    private readonly ModernComboBox _deviceBox = new() { Width = 162 };
    private readonly ModernButton _scanDevicesButton = ModernButton.Create("扫描", compact: true);
    private readonly ModernButton _audioToggle = ModernButton.Create("声音: 开", compact: true);
    private readonly ModernButton _qualityButton = ModernButton.Create("60FPS · 1600P ▾", compact: true);
    private readonly ContextMenuStrip _qualityMenu = new();
    private readonly ModernButton _imeToggleButton = ModernButton.Create("中文输入", compact: true);
    private readonly ModernButton _snapRatioButton = ModernButton.Create("贴合比例", compact: true);
    private readonly ModernButton _pinTopButton = ModernButton.Create("置顶", compact: true);
    private readonly ModernButton _fullScreenButton = ModernButton.Create("全屏 · F11", compact: true);
    private readonly ModernButton _viewFitButton = ModernButton.Create("适配", compact: true);

    // Right-side vertical Emulator Dock buttons
    private readonly Panel _sideDockContainer;
    private readonly FlowLayoutPanel _sideDock;
    private readonly ModernButton _dockRecordButton;
    private readonly ModernButton _dockPanelToggleButton;

    private readonly Label _physicalScreenLabel = new()
    {
        AutoSize = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.TextSecondary,
        Text = "物理屏幕：等待设备",
        TextAlign = ContentAlignment.MiddleRight,
        Dock = DockStyle.Fill
    };
    private readonly Label _statusLabel = new()
    {
        Dock = DockStyle.Fill,
        Font = Typography.Small,
        ForeColor = ThemePalette.Muted,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "模拟器就绪 · 右键返回 · 滚轮滑动 · Ctrl+V 粘贴中文 · F8 开始游玩"
    };

    private readonly TableLayoutPanel _workspaceGrid;
    private readonly KeymapEditorPanel _editorPanel = new();
    private readonly ViewportCanvas _canvas = new() { Dock = DockStyle.Fill, BackColor = ThemePalette.ViewportBackdrop, ImeMode = ImeMode.Disable };
    private readonly NativePhoneImeBox _phoneImeBox = new();
    private readonly ToolTip _viewHint = new();

    private readonly System.Windows.Forms.Timer _inputTimer = new() { Interval = 4 };
    private readonly System.Windows.Forms.Timer _healthTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _autoSaveTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _hotPlugWatchTimer = new() { Interval = 1600 };
    private bool _syncingDevices;
    private int _hotPlugPulseGeneration;
    private long _lastDragInspectorSyncMs;
    private long _lastF8HotkeyMs;
    private long _lastF12HotkeyMs;
    private bool _connectingForPlay;
    private bool _pendingEnterPlayOnAttach;
    private int _editorDrawerWidth;

    private LiveVideoSurface? _liveVideo;
    private MappingOverlayForm? _overlay;
    private PhoneRecordingSession? _dockRecording;

    private MappingTargetKind _selectedTarget = MappingTargetKind.Touch;
    private int _selectedBindingIndex;
    private bool _recordingKey;
    private bool _syncingProfiles;
    private bool _fitQueued;
    private bool _hostInteractiveResizing;
    private bool _immersiveHidden;
    private bool _physicalPanelKnownOff;
    private long _lastFastInputTickMs;
    private bool _lastObservedFreeCursor;

    private bool _draggingMarker;
    private bool _resizingWheel;
    private bool _draggingSwipeEnd;
    private float _swipeDragOffsetX;
    private float _swipeDragOffsetY;

    private bool _panning;
    private bool _panMoved;
    private Point _panStart;
    private PointF _panOrigin;
    private bool _normalPointerDown;
    private bool _cursorLocked;
    private Rectangle _lastClipBox;

    public WorkbenchController Controller => _controller;
    public RawInputReceiver RawInput => _rawInput;
    public Control CanvasControl => _canvas;
    internal KeymapEditorPanel EditorPanel => _editorPanel;
    internal NativePhoneImeBox PhoneImeBox => _phoneImeBox;
    internal MappingOverlayForm? OverlayWindow => _overlay;
    internal IntPtr OverlayHandle => _overlay is { IsDisposed: false, IsHandleCreated: true } ? _overlay.Handle : IntPtr.Zero;
    internal ModernButton CaptureToggleButton => _captureToggle;
    internal ModernComboBox DeviceSelectorBox => _deviceBox;
    internal ModernButton ScanDevicesButton => _scanDevicesButton;
    public string PhysicalScreenText => _physicalScreenLabel.Text;
    public string StatusText => _statusLabel.Text;
    public bool IsDockRecording => _dockRecording != null;

    public event Action? SnapAspectRatioRequested;
    public event Action? ToggleFullScreenRequested;
    public event Action<bool>? AlwaysOnTopChanged;
    public event Action? PhoneOrientationApplied;
    public event Action<bool, int>? EditDrawerToggled;
    public event Action? OpenAdbDoctorRequested;

    public WorkbenchView(WorkbenchController controller)
    {
        _controller = controller;
        Dock = DockStyle.Fill;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        Font = Typography.Body;

        _canvas.IsLiveStreamingProvider = () => _controller.IsStreaming;
        _canvas.ImageBoundsProvider = () => _controller.GetImageRect(_canvas.ClientSize);
        _canvas.EditOverlayPainter = PaintStaticOverlay;

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);
        _editorDrawerWidth = ScaleDpi(348);

        if (_controller.ActiveProfile.Bindings.Count == 0)
        {
            _selectedTarget = MappingTargetKind.Wheel;
            _selectedBindingIndex = -1;
        }

        // Outer 2-column split: Col 0 = Full Emulator View (100%), Col 1 = Internal Keymap Editor Drawer (0 or 348px)
        // When MainForm expands its outer width by +_editorDrawerWidth, Col 0 keeps 100% identical Width AND Height!
        _outerSplitGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = ThemePalette.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _outerSplitGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _outerSplitGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0f));
        _outerSplitGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        Controls.Add(_outerSplitGrid);

        _leftEmulatorColumn = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Background,
            Margin = Padding.Empty,
            Padding = new Padding(ScaleDpi(10), ScaleDpi(8), ScaleDpi(8), ScaleDpi(6))
        };
        _editorPanel.Margin = Padding.Empty;

        _outerSplitGrid.Controls.Add(_leftEmulatorColumn, 0, 0);
        _outerSplitGrid.Controls.Add(_editorPanel, 1, 0);

        // Profile menu (Save as Default / New / Rename / Delete)
        var saveAsDefaultItem = new ToolStripMenuItem("保存当前键位为 Default 默认方案", null, (_, _) => OnSaveAsDefaultClicked());
        var newProfileItem = new ToolStripMenuItem("新建方案…", null, (_, _) => OnCreateProfileClicked());
        var renameProfileItem = new ToolStripMenuItem("重命名当前方案…", null, (_, _) => OnRenameProfileClicked());
        _deleteProfileMenuItem = new ToolStripMenuItem("删除当前方案", null, (_, _) => OnDeleteProfileClicked());
        _profileMenu.Items.AddRange([
            saveAsDefaultItem,
            new ToolStripSeparator(),
            newProfileItem,
            renameProfileItem,
            new ToolStripSeparator(),
            _deleteProfileMenuItem
        ]);
        ThemeApplier.Apply(_profileMenu);

        BuildQualityMenu();

        // Row 1: Primary Emulator Game & Keymap Studio Deck
        _primaryToolbar = new RoundedFlowPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.BorderSubtle,
            CornerRadius = 8f,
            WrapContents = true,
            Padding = new Padding(ScaleDpi(7), ScaleDpi(5), ScaleDpi(7), ScaleDpi(5)),
            Margin = Padding.Empty
        };

        _profileBox.Width = ScaleDpi(142);
        _profileBox.Margin = new Padding(0, 1, ScaleDpi(5), 0);
        _manageProfilesButton.Margin = new Padding(0, 0, ScaleDpi(4), 0);
        _saveToggle.Visible = false;
        _hudToggle.Selected = _controller.Settings.ShowKeyHintsInPlay;
        _captureToggle.Margin = Padding.Empty;

        _viewHint.SetToolTip(_newProfileButton, "以自定义名称新建一套键位方案（可复制当前按键布局）");
        _viewHint.SetToolTip(_renameProfileButton, "修改当前方案的显示名称");

        _primaryToolbar.Controls.AddRange([
            _profileBox,
            _newProfileButton,
            _renameProfileButton,
            _manageProfilesButton,
            CreatePillSeparator(),
            _editToggle,
            _saveToggle,
            _hudToggle,
            CreatePillSeparator(),
            _captureToggle
        ]);

        var toolbarGap = new Panel { Dock = DockStyle.Top, Height = ScaleDpi(5), BackColor = ThemePalette.Background };

        // Row 2: Compact Stream, Audio/FPS, Chinese IME & Window Utilities Strip
        _utilityBar = new RoundedFlowPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            WrapContents = true,
            Padding = new Padding(ScaleDpi(6), ScaleDpi(3), ScaleDpi(6), ScaleDpi(3)),
            Margin = Padding.Empty
        };

        var connectBtn = CreateAsyncButton("连接", async () =>
        {
            _controller.ResetAutoConnectBackoff();
            await _controller.ScanDevicesAndAutoConnectAsync(manualRescan: true, autoConnectIfIdle: false);
            await _controller.StartStreamAsync();
        });
        var disconnectBtn = CreateAsyncButton("断开", async () =>
        {
            if (!_controller.IsSwiping)
            {
                await _controller.StopStreamAsync(userInitiated: true);
            }
        });
        var refreshBtn = CreateAsyncButton("刷新", () => _controller.RefreshPictureAsync());

        _deviceBox.Width = ScaleDpi(162);
        _deviceBox.Margin = new Padding(0, 1, ScaleDpi(4), 0);
        _scanDevicesButton.StyleKind = ButtonStyleKind.Subtle;
        _deviceBoxAdbBtn.StyleKind = ButtonStyleKind.Subtle;
        _audioToggle.StyleKind = ButtonStyleKind.Subtle;
        _qualityButton.StyleKind = ButtonStyleKind.Subtle;
        _imeToggleButton.StyleKind = ButtonStyleKind.Subtle;
        _snapRatioButton.StyleKind = ButtonStyleKind.Subtle;
        _pinTopButton.StyleKind = ButtonStyleKind.Subtle;
        _fullScreenButton.StyleKind = ButtonStyleKind.Subtle;

        var zoomOut = ModernButton.Create("−", compact: true);
        var zoomIn = ModernButton.Create("+", compact: true);
        zoomOut.StyleKind = zoomIn.StyleKind = _viewFitButton.StyleKind = ButtonStyleKind.Subtle;
        zoomOut.AccessibleName = "缩小视口";
        zoomIn.AccessibleName = "放大视口";
        zoomOut.Click += (_, _) => _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom / 1.15f, CanvasCenter());
        zoomIn.Click += (_, _) => _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom * 1.15f, CanvasCenter());
        _viewFitButton.Click += (_, _) => _controller.FitViewport();

        _viewHint.SetToolTip(_deviceBox, "选择要连接或切换的手机设备（自动过滤重复 mDNS 干扰项，支持多设备秒切）");
        _viewHint.SetToolTip(_scanDevicesButton, "立即重新扫描 USB / 无线调试手机，并自动修复离线 (Offline) 连接");
        _viewHint.SetToolTip(_deviceBoxAdbBtn, "打开 ADB 配置阻塞检测、端口防冲突切换与一键重置修复向导");
        _viewHint.SetToolTip(_viewFitButton, "恢复适配窗口；Ctrl+Shift+滚轮缩放本地视口，Ctrl+滚轮在手机内双指缩放。");
        _viewHint.SetToolTip(_hudToggle, "游玩模式下显示半透明按键提示浮层（快捷键 F12）");
        _viewHint.SetToolTip(_imeToggleButton, "点击手机输入框即可直接用电脑输入法原生打字；也可展开此快捷条粘贴长文本 (Ctrl+Shift+I)");
        _viewHint.SetToolTip(_snapRatioButton, "自动消除画面四周黑边，贴合当前手机横竖屏比例");

        _utilityBar.Controls.AddRange([
            _deviceBox, _scanDevicesButton, _deviceBoxAdbBtn, connectBtn, disconnectBtn, refreshBtn,
            CreatePillSeparator(),
            _audioToggle, _qualityButton, _imeToggleButton,
            CreatePillSeparator(),
            _snapRatioButton, _pinTopButton, _fullScreenButton,
            CreatePillSeparator(),
            zoomOut, _viewFitButton, zoomIn
        ]);
        foreach (Control c in _utilityBar.Controls)
        {
            if (c is ModernButton mb)
            {
                mb.BackColor = ThemePalette.Sidebar;
                mb.Margin = new Padding(0, 0, ScaleDpi(3), 0);
            }
            else if (c is Label sep)
            {
                sep.BackColor = ThemePalette.Sidebar;
            }
        }
        zoomIn.Margin = Padding.Empty;

        // Row 3: Collapsible Chinese IME Quick Input Bar
        _imeBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = ScaleDpi(38),
            Padding = new Padding(0, ScaleDpi(5), 0, 0),
            Visible = false
        };
        var imeGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        imeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        imeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        imeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _imeInput = new ModernSearchBox
        {
            PrefixIcon = "⌨",
            PlaceholderText = "在此输入中文或长文本，按 Enter 直接发送至手机输入框（Esc 收起）",
            Dock = DockStyle.Fill,
            Height = ScaleDpi(32),
            Margin = new Padding(0, 0, ScaleDpi(6), 0)
        };
        var imeSendBtn = ModernButton.Create("发送上屏", primary: true, compact: true);
        var imeCloseBtn = ModernButton.Create("收起", compact: true);
        imeCloseBtn.Margin = Padding.Empty;

        void CommitImeInput()
        {
            string text = _imeInput.QueryText;
            if (!string.IsNullOrEmpty(text))
            {
                _controller.PasteTextToPhone(text);
                _imeInput.QueryText = "";
                _statusLabel.Text = "已粘贴文本到手机输入框。";
            }
        }

        imeSendBtn.Click += (_, _) => CommitImeInput();
        imeCloseBtn.Click += (_, _) => ToggleImeBar(false);
        _imeInput.InputKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitImeInput();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                ToggleImeBar(false);
            }
        };

        imeGrid.Controls.Add(_imeInput, 0, 0);
        imeGrid.Controls.Add(imeSendBtn, 1, 0);
        imeGrid.Controls.Add(imeCloseBtn, 2, 0);
        _imeBar.Controls.Add(imeGrid);

        _headerGap = new Panel { Dock = DockStyle.Top, Height = ScaleDpi(6), BackColor = ThemePalette.Background };

        // Right-side vertical Emulator Dock (MuMu / LDPlayer style)
        (_sideDockContainer, _sideDock, _dockRecordButton, _dockPanelToggleButton) = BuildEmulatorSideDock(ScaleDpi);

        // Constant 2-column center workspace (Rounded Phone Canvas Frame | Side Dock)
        _workspaceGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        _workspaceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _workspaceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleDpi(58)));
        _workspaceGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var canvasFrame = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.ViewportBackdrop,
            BorderColor = ThemePalette.BorderSubtle,
            CornerRadius = 10f,
            Padding = new Padding(ScaleDpi(4)),
            Margin = Padding.Empty
        };
        _canvas.Controls.Add(_phoneImeBox);
        _phoneImeBox.TextCommitted += text => RunPointerAction(() => _controller.SendBrowseText(text));
        canvasFrame.Controls.Add(_canvas);

        _workspaceGrid.Controls.Add(canvasFrame, 0, 0);
        _workspaceGrid.Controls.Add(_sideDockContainer, 1, 0);

        // Bottom status bar
        _bottomBar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = ScaleDpi(26),
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, ScaleDpi(4), 0, 0),
            Margin = Padding.Empty
        };
        _bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _bottomBar.Controls.Add(_statusLabel, 0, 0);
        _bottomBar.Controls.Add(_physicalScreenLabel, 1, 0);

        // Reverse DockStyle z-order inside _leftEmulatorColumn
        _leftEmulatorColumn.Controls.Add(_workspaceGrid);
        _leftEmulatorColumn.Controls.Add(_bottomBar);
        _leftEmulatorColumn.Controls.Add(_headerGap);
        _leftEmulatorColumn.Controls.Add(_imeBar);
        _leftEmulatorColumn.Controls.Add(_utilityBar);
        _leftEmulatorColumn.Controls.Add(toolbarGap);
        _leftEmulatorColumn.Controls.Add(_primaryToolbar);

        WireControllerEvents();
        WireToolbarEvents();
        WireEditorPanelEvents();
        WireCanvasEvents();

        _rawInput.InputArrived += OnRawInputArrived;
        _inputTimer.Tick += (_, _) => TickInput();
        _healthTimer.Tick += (_, _) => TickHealth();
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            FlushAutoSaveWithFeedback();
        };
        _hotPlugWatchTimer.Tick += (_, _) =>
        {
            if (!_controller.IsPreviewMode && Visible && !_controller.IsStreaming && !_controller.IsBusy)
            {
                UiAsyncHelper.RunSafe(this, () => _controller.ScanDevicesAndAutoConnectAsync(manualRescan: false, autoConnectIfIdle: true));
            }
        };

        RefreshProfileCombo();
        RefreshDeviceCombo();
        SyncSettingsToToolbar();
        SyncEditorPanels();
        ThemeApplier.Apply(this);
        if (!_controller.IsPreviewMode)
        {
            _hotPlugWatchTimer.Start();
        }
    }

    public void StartDeviceHotPlugMonitoring()
    {
        if (_controller.IsPreviewMode || IsDisposed)
        {
            return;
        }

        _hotPlugWatchTimer.Start();
        NotifyUsbHotPlugEvent();
    }

    public void NotifyUsbHotPlugEvent()
    {
        if (_controller.IsPreviewMode || IsDisposed)
        {
            return;
        }

        _controller.ResetAutoConnectBackoff();
        int gen = Interlocked.Increment(ref _hotPlugPulseGeneration);

        // Pulse scans across 0.2s, 1.1s, and 2.5s to catch composite USB MTP/ADB interface enumeration & HyperOS mode switches!
        UiAsyncHelper.RunSafe(this, async () =>
        {
            foreach (int delayMs in new[] { 200, 900, 1400 })
            {
                await Task.Delay(delayMs);
                if (IsDisposed || gen != Volatile.Read(ref _hotPlugPulseGeneration))
                {
                    return;
                }

                await _controller.ScanDevicesAndAutoConnectAsync(manualRescan: false, autoConnectIfIdle: true);
            }
        });
    }

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        _editorDrawerWidth = (int)Math.Round(_editorDrawerWidth * factor.Width);
        base.ScaleControl(factor, specified);
        if (_editorPanel.Visible)
        {
            _outerSplitGrid.ColumnStyles[1].Width = _editorDrawerWidth;
        }
    }

    private (Panel Container, FlowLayoutPanel Flow, ModernButton RecordBtn, ModernButton PanelToggleBtn) BuildEmulatorSideDock(Func<int, int> scale)
    {
        var container = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 9f,
            Margin = new Padding(scale(6), 0, 0, 0),
            Padding = new Padding(scale(4), scale(5), scale(4), scale(5))
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = false,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        ModernButton CreateDockBtn(string label, string tooltip, Action onClick)
        {
            var btn = ModernButton.Create(label, compact: true);
            btn.AutoSize = false;
            btn.MinimumSize = Size.Empty;
            btn.Size = new Size(scale(44), scale(26));
            btn.Padding = Padding.Empty;
            btn.Margin = new Padding(0, 0, 0, scale(3));
            btn.Font = Typography.Caption;
            btn.StyleKind = ButtonStyleKind.Subtle;
            btn.Click += (_, _) => onClick();
            _viewHint.SetToolTip(btn, tooltip);
            return btn;
        }

        var rotateBtn = CreateDockBtn("旋转", "切换手机横竖屏方向", () => _controller.SendRotateDevice());
        var notifyBtn = CreateDockBtn("通知", "左键展开/收起通知栏；右键展开快捷控制中心", () => _controller.ToggleNotificationPanel(false));
        notifyBtn.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                _controller.ToggleNotificationPanel(quickSettings: true);
            }
        };

        var shotBtn = CreateDockBtn("截图", "快速截图保存到 Data\\Captures", () =>
            UiAsyncHelper.RunSafe(this, () => _controller.CaptureQuickScreenshotAsync(), e => _statusLabel.Text = e.Message));

        var recordBtn = CreateDockBtn("录屏", "开始/停止手机画面录制（自动保存 MP4）", () =>
            UiAsyncHelper.RunSafe(this, ToggleDockRecordingAsync, e => _statusLabel.Text = e.Message));

        var panelBtn = CreateDockBtn("息屏", "左键切换手机物理屏幕开关（息屏省电降温，模拟器照常游玩）；右键发送双指上滑解锁", () =>
            UiAsyncHelper.RunSafe(this, () => SetPhysicalScreenUiAsync(_physicalPanelKnownOff)));
        panelBtn.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                UiAsyncHelper.RunSafe(this, () => _controller.TwoFingerSwipeAsync(), err => _statusLabel.Text = err.Message);
            }
        };

        var volUpBtn = CreateDockBtn("音＋", "调高手机音量", () => _controller.SendVolumeStep(up: true));
        var volDownBtn = CreateDockBtn("音－", "调低手机音量", () => _controller.SendVolumeStep(up: false));

        var divider = new Panel
        {
            Size = new Size(scale(34), 1),
            BackColor = ThemePalette.Border,
            Margin = new Padding(scale(4), scale(3), 0, scale(4))
        };

        var backBtn = CreateDockBtn("◁", "返回 (Android Back · 浏览模式可点鼠标右键)", () => _controller.SendAndroidBack());
        var homeBtn = CreateDockBtn("○", "回桌面 (Android Home · 浏览模式可点鼠标中键)", () => _controller.SendAndroidHome());
        var recentBtn = CreateDockBtn("▢", "多任务切换 (Android App Switch · 浏览模式可点鼠标前侧键)", () => _controller.SendAndroidAppSwitch());
        recentBtn.Margin = Padding.Empty;

        var dockButtons = new[] { rotateBtn, notifyBtn, shotBtn, recordBtn, panelBtn, volUpBtn, volDownBtn, backBtn, homeBtn, recentBtn };

        flow.Controls.AddRange([
            rotateBtn, notifyBtn, shotBtn, recordBtn, panelBtn, volUpBtn, volDownBtn,
            divider,
            backBtn, homeBtn, recentBtn
        ]);

        void LayoutDockButtons()
        {
            int availH = Math.Max(80, flow.ClientSize.Height);
            int gap = availH < 280 ? 1 : Math.Max(2, Math.Min(scale(4), (availH - 12) / 90));
            int dividerTop = availH < 280 ? 1 : Math.Max(1, gap / 2);
            int dividerBottom = availH < 280 ? 1 : gap;
            int dividerTotalH = 1 + dividerTop + dividerBottom;

            int btnH = Math.Clamp((availH - dividerTotalH - gap * 9) / 10, 14, scale(28));
            int totalNeededH = btnH * 10 + gap * 9 + dividerTotalH;
            bool needScroll = totalNeededH > flow.ClientSize.Height;
            if (flow.AutoScroll != needScroll)
            {
                flow.AutoScroll = needScroll;
            }

            int targetW = Math.Max(24, flow.ClientSize.Width - (needScroll ? SystemInformation.VerticalScrollBarWidth + 2 : 0));
            for (int i = 0; i < dockButtons.Length; i++)
            {
                var b = dockButtons[i];
                b.Size = new Size(targetW, btnH);
                b.Margin = new Padding(0, 0, 0, i == dockButtons.Length - 1 ? 0 : gap);
            }

            divider.Width = Math.Max(12, targetW - scale(8));
            divider.Margin = new Padding(scale(4), dividerTop, 0, dividerBottom);
        }

        flow.ClientSizeChanged += (_, _) => LayoutDockButtons();
        container.Controls.Add(flow);
        return (container, flow, recordBtn, panelBtn);
    }

    private void BuildQualityMenu()
    {
        void RebuildItems()
        {
            _qualityMenu.Items.Clear();
            var s = _controller.Settings;

            _qualityMenu.Items.Add(new ToolStripLabel("一键清晰度预设") { ForeColor = ThemePalette.AccentHover });
            var presetUltra = new ToolStripMenuItem("✦ 超清原画 · 原生1:1 + H.265 + 48Mbps (极致清晰·推荐)")
            {
                Checked = s.MaxVideoSize == 0 &&
                          string.Equals(s.VideoCodec, "h265", StringComparison.OrdinalIgnoreCase) &&
                          s.VideoBitrateMbps >= 40 &&
                          !s.LowLatencyEncoder &&
                          s.MipmapSharpRender
            };
            presetUltra.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg =>
                {
                    cfg.MaxVideoSize = 0;
                    cfg.VideoCodec = "h265";
                    cfg.VideoBitrateMbps = 48;
                    cfg.LowLatencyEncoder = false;
                    cfg.MipmapSharpRender = true;
                }),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(presetUltra);

            var presetEsports = new ToolStripMenuItem("⚡ 电竞高刷 · 原生1:1 + H.264 + 36Mbps + 零缓冲")
            {
                Checked = s.MaxVideoSize == 0 &&
                          string.Equals(s.VideoCodec, "h264", StringComparison.OrdinalIgnoreCase) &&
                          s.VideoBitrateMbps >= 32 &&
                          s.LowLatencyEncoder
            };
            presetEsports.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg =>
                {
                    cfg.MaxVideoSize = 0;
                    cfg.VideoCodec = "h264";
                    cfg.VideoBitrateMbps = 36;
                    cfg.LowLatencyEncoder = true;
                    cfg.MipmapSharpRender = true;
                }),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(presetEsports);

            var presetLite = new ToolStripMenuItem("🚀 均衡兼容 · 1600p + H.264 + 20Mbps (弱线材/无线ADB)")
            {
                Checked = s.MaxVideoSize == 1600 && s.VideoBitrateMbps <= 24
            };
            presetLite.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg =>
                {
                    cfg.MaxVideoSize = 1600;
                    cfg.VideoCodec = "h264";
                    cfg.VideoBitrateMbps = 20;
                    cfg.LowLatencyEncoder = false;
                    cfg.MipmapSharpRender = true;
                }),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(presetLite);

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("推流分辨率 (原生 = 手机1:1全像素直出)") { ForeColor = ThemePalette.Muted });
            foreach (var (maxSz, title) in new[]
            {
                (0, "原生全分辨率 · 1:1 最清晰 (推荐)"),
                (1920, "全高清 · 1920p"),
                (1600, "高清 · 1600p"),
                (1280, "省流 · 1280p")
            })
            {
                int captured = maxSz;
                var item = new ToolStripMenuItem(title) { Checked = s.MaxVideoSize == captured };
                item.Click += (_, _) => UiAsyncHelper.RunSafe(
                    this,
                    () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.MaxVideoSize = captured),
                    err => _statusLabel.Text = err.Message);
                _qualityMenu.Items.Add(item);
            }

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("帧率上限") { ForeColor = ThemePalette.Muted });
            foreach (int fps in EmulatorSettings.SupportedFps)
            {
                int captured = fps;
                var item = new ToolStripMenuItem($"{captured} FPS") { Checked = s.MaxFps == captured };
                item.Click += (_, _) => UiAsyncHelper.RunSafe(
                    this,
                    () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.MaxFps = captured),
                    err => _statusLabel.Text = err.Message);
                _qualityMenu.Items.Add(item);
            }

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("视频码率与超清抗锯齿 (码率越高动态画面越清晰)") { ForeColor = ThemePalette.Muted });
            foreach (var (mbps, title) in new[]
            {
                (16, "省流 · 16 Mbps"),
                (24, "高清 · 24 Mbps"),
                (36, "超清 · 36 Mbps"),
                (40, "超清原画 · 40 Mbps (默认)"),
                (48, "蓝光原画 · 48 Mbps"),
                (64, "无损极限 · 64 Mbps (USB 3.0推荐)")
            })
            {
                int captured = mbps;
                var item = new ToolStripMenuItem(title) { Checked = s.VideoBitrateMbps == captured };
                item.Click += (_, _) => UiAsyncHelper.RunSafe(
                    this,
                    () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.VideoBitrateMbps = captured),
                    err => _statusLabel.Text = err.Message);
                _qualityMenu.Items.Add(item);
            }

            var mipmapItem = new ToolStripMenuItem("OpenGL 三线性 Mipmap 锐利抗锯齿 (消除文字发虚)") { Checked = s.MipmapSharpRender };
            mipmapItem.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.MipmapSharpRender = !cfg.MipmapSharpRender),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(mipmapItem);

            var lowLatItem = new ToolStripMenuItem("强制编码器零前瞻 (low-latency=1 · 关闭可提升高速运动清晰度)") { Checked = s.LowLatencyEncoder };
            lowLatItem.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.LowLatencyEncoder = !cfg.LowLatencyEncoder),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(lowLatItem);

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("编码格式") { ForeColor = ThemePalette.Muted });
            foreach (var (codec, title) in new[]
            {
                ("h265", "H.265 / HEVC (同码率清晰度提升 50% · 推荐)"),
                ("h264", "H.264 / AVC (旧机型兼容)")
            })
            {
                string captured = codec;
                var item = new ToolStripMenuItem(title) { Checked = string.Equals(s.VideoCodec, captured, StringComparison.OrdinalIgnoreCase) };
                item.Click += (_, _) => UiAsyncHelper.RunSafe(
                    this,
                    () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg => cfg.VideoCodec = captured),
                    err => _statusLabel.Text = err.Message);
                _qualityMenu.Items.Add(item);
            }

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("音频延迟档位") { ForeColor = ThemePalette.Muted });
            var rawAudioItem = new ToolStripMenuItem("RAW 无损超低延迟 (15ms · USB推荐)")
            {
                Checked = string.Equals(s.AudioCodec, "raw", StringComparison.OrdinalIgnoreCase) && s.AudioBufferMs <= 20
            };
            rawAudioItem.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg =>
                {
                    cfg.AudioCodec = "raw";
                    cfg.AudioBufferMs = 15;
                }),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(rawAudioItem);

            var opusAudioItem = new ToolStripMenuItem("Opus 抗抖动模式 (35ms)")
            {
                Checked = string.Equals(s.AudioCodec, "opus", StringComparison.OrdinalIgnoreCase)
            };
            opusAudioItem.Click += (_, _) => UiAsyncHelper.RunSafe(
                this,
                () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(cfg =>
                {
                    cfg.AudioCodec = "opus";
                    cfg.AudioBufferMs = 35;
                }),
                err => _statusLabel.Text = err.Message);
            _qualityMenu.Items.Add(opusAudioItem);

            _qualityMenu.Items.Add(new ToolStripSeparator());
            _qualityMenu.Items.Add(new ToolStripLabel("游玩 HUD 键位透明度") { ForeColor = ThemePalette.Muted });
            foreach (int op in new[] { 25, 38, 58, 75 })
            {
                int captured = op;
                var item = new ToolStripMenuItem($"键位透明度 {captured}%") { Checked = Math.Abs(s.KeyHintOpacityPercent - captured) <= 5 };
                item.Click += (_, _) =>
                {
                    _controller.UpdateSettings(cfg =>
                    {
                        cfg.KeyHintOpacityPercent = captured;
                        cfg.ShowKeyHintsInPlay = true;
                    });
                    InvalidateOverlays();
                };
                _qualityMenu.Items.Add(item);
            }

            _qualityMenu.Items.Add(new ToolStripSeparator());
            var touchScrollItem = new ToolStripMenuItem("滚轮采用模拟划屏兼容模式") { Checked = s.TouchScrollFallback };
            touchScrollItem.Click += (_, _) => _controller.UpdateSettings(cfg => cfg.TouchScrollFallback = !cfg.TouchScrollFallback);
            _qualityMenu.Items.Add(touchScrollItem);

            var rightBackItem = new ToolStripMenuItem("浏览模式下鼠标右键返回") { Checked = s.RightClickBackInBrowse };
            rightBackItem.Click += (_, _) => _controller.UpdateSettings(cfg => cfg.RightClickBackInBrowse = !cfg.RightClickBackInBrowse);
            _qualityMenu.Items.Add(rightBackItem);

            ThemeApplier.Apply(_qualityMenu);
        }

        _qualityButton.Click += (_, _) =>
        {
            RebuildItems();
            _qualityMenu.Show(_qualityButton, new Point(0, _qualityButton.Height + 2));
        };
    }

    public void SetImmersiveChromeHidden(bool hidden)
    {
        if (_immersiveHidden == hidden)
        {
            return;
        }

        if (hidden && _controller.Mode == WorkbenchMode.Edit)
        {
            _controller.TrySetMode(WorkbenchMode.Browse, _ => false);
        }

        _immersiveHidden = hidden;
        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        _primaryToolbar.Visible = !hidden;
        _utilityBar.Visible = !hidden;
        if (hidden)
        {
            _imeBar.Visible = false;
        }

        _headerGap.Visible = !hidden;
        _bottomBar.Visible = !hidden;
        _sideDockContainer.Visible = !hidden;
        _workspaceGrid.ColumnStyles[1].Width = hidden ? 0 : ScaleDpi(58);
        _leftEmulatorColumn.Padding = hidden
            ? Padding.Empty
            : new Padding(ScaleDpi(10), ScaleDpi(8), ScaleDpi(8), ScaleDpi(6));

        _fullScreenButton.Selected = hidden;
        _fullScreenButton.Text = hidden ? "退出全屏 · F11" : "全屏 · F11";
        QueueFitLive();
    }

    public void UpdatePhysicalScreenText(string text)
    {
        _physicalScreenLabel.Text = text;
        _physicalPanelKnownOff = text.Contains("已关闭", StringComparison.Ordinal);
        _dockPanelToggleButton.Text = _physicalPanelKnownOff ? "亮屏" : "息屏";
        _dockPanelToggleButton.Selected = _physicalPanelKnownOff;
        _dockPanelToggleButton.Invalidate();
    }

    public void BeginWindowChange()
    {
        _hostInteractiveResizing = true;
        if (_controller.IsSwiping)
        {
            return;
        }

        _controller.ExitPlayModeIfActive();
        ResetLocalPointerState();
    }

    public void EndWindowChange()
    {
        _hostInteractiveResizing = false;
        FitLiveVideo();
    }

    public void PrepareImmediateHideForExit()
    {
        _inputTimer.Stop();
        _healthTimer.Stop();
        _autoSaveTimer.Stop();
        _hotPlugWatchTimer.Stop();
        _controller.AutoSaveIfDirty();
        ResetLocalPointerState();
        _overlay?.ClearAndHideImmediately();
        _liveVideo?.Update(Rectangle.Empty, Rectangle.Empty, false);
    }

    public void SuspendPage()
    {
        _autoSaveTimer.Stop();
        _controller.SuspendPage();
        ResetLocalPointerState();
        _overlay?.ClearAndHideImmediately();
        FitLiveVideo();
    }

    public async Task FinishDockRecordingIfActiveAsync()
    {
        var session = _dockRecording;
        if (session == null)
        {
            return;
        }

        _dockRecordButton.Enabled = false;
        _statusLabel.Text = "正在结束录屏并导出到电脑…";
        try
        {
            await session.StopAsync();
            if (!IsDisposed)
            {
                _statusLabel.Text = "录屏已保存：" + session.LocalPath;
            }
        }
        catch (Exception e)
        {
            if (!IsDisposed)
            {
                _statusLabel.Text = "录屏保存提示：" + e.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_dockRecording, session))
            {
                _dockRecording = null;
            }

            if (!IsDisposed)
            {
                _dockRecordButton.Text = "录屏";
                _dockRecordButton.Selected = false;
                _dockRecordButton.Enabled = true;
            }
        }
    }

    private async Task ToggleDockRecordingAsync()
    {
        if (_dockRecording != null)
        {
            await FinishDockRecordingIfActiveAsync();
            return;
        }

        _dockRecordButton.Enabled = false;
        try
        {
            string serial = _controller.ConnectedSerial.Length > 0
                ? _controller.ConnectedSerial
                : await _controller.DeviceTools.GetSingleDeviceAsync();
            var session = await _controller.DeviceTools.StartRecordingAsync(serial);
            _dockRecording = session;
            _dockRecordButton.Text = "停止";
            _dockRecordButton.Selected = true;
            _statusLabel.Text = "正在录制手机画面（最长 180 秒），再次点击“停止”立即保存到电脑。";

            UiAsyncHelper.RunSafe(this, async () =>
            {
                try
                {
                    await session.Completion;
                    if (!IsDisposed && ReferenceEquals(_dockRecording, session))
                    {
                        _statusLabel.Text = "录屏已保存：" + session.LocalPath;
                    }
                }
                finally
                {
                    if (ReferenceEquals(_dockRecording, session))
                    {
                        _dockRecording = null;
                        if (!IsDisposed)
                        {
                            _dockRecordButton.Text = "录屏";
                            _dockRecordButton.Selected = false;
                            _dockRecordButton.Enabled = true;
                        }
                    }
                }
            });
        }
        finally
        {
            if (!IsDisposed)
            {
                _dockRecordButton.Enabled = true;
            }
        }
    }

    public void QueueFitLive()
    {
        if (_fitQueued || _liveVideo == null || IsDisposed || !IsHandleCreated)
        {
            return;
        }

        _fitQueued = true;
        BeginInvoke((Action)(() =>
        {
            _fitQueued = false;
            if (!IsDisposed)
            {
                FitLiveVideo();
            }
        }));
    }

    public void FitLiveVideo()
    {
        if (_liveVideo == null || IsDisposed)
        {
            if (!Visible)
            {
                _overlay?.ClearAndHideImmediately();
            }

            return;
        }

        var host = FindForm();
        if (host == null || host.IsDisposed)
        {
            _overlay?.ClearAndHideImmediately();
            return;
        }

        try
        {
            var screenBounds = _canvas.RectangleToScreen(_canvas.ClientRectangle);
            bool shouldShow = Visible &&
                              host.Visible &&
                              host.WindowState != FormWindowState.Minimized &&
                              screenBounds.Width > 0 &&
                              screenBounds.Height > 0;

            var origin = host.PointToClient(screenBounds.Location);
            var image = _controller.GetImageRect(_canvas.ClientSize);
            image.Offset(origin);

            bool resizedAsync = _liveVideo.Update(image, new Rectangle(origin, screenBounds.Size), shouldShow, allowSourceResize: !_hostInteractiveResizing);
            if (resizedAsync)
            {
                // Re-query DwmQueryThumbnailSourceSize once SDL3 finishes processing its async WM_SIZE swapchain resize
                _ = RefreshAfterSourceResizeAsync();
            }

            if (_overlay != null && !_overlay.IsDisposed)
            {
                if (!shouldShow)
                {
                    _overlay.ClearAndHideImmediately();
                }
                else
                {
                    _overlay.SyncBounds(screenBounds);
                    if (!_overlay.Visible)
                    {
                        _overlay.Show(host);
                        _overlay.RefreshOverlayVisual(immediate: true);
                    }
                }
            }
        }
        catch (Exception e)
        {
            UiAsyncHelper.RunSafe(this, () => _controller.HandleDisconnectAsync("无法更新实时画面：" + e.Message));
        }
    }

    private async Task RefreshAfterSourceResizeAsync()
    {
        try
        {
            await Task.Delay(110);
            if (!IsDisposed && _liveVideo != null && !_hostInteractiveResizing)
            {
                FitLiveVideo();
            }
        }
        catch
        {
        }
    }

    public bool ProcessHostCmdKey(IntPtr hwnd, Keys keyData)
    {
        // Let Windows native TSF / IMM32 IME handle candidate selection, Enter, Escape, Arrows, and Backspace uninterrupted!
        if (_phoneImeBox.Focused && _phoneImeBox.IsImeComposing)
        {
            return false;
        }

        Keys keyCode = keyData & Keys.KeyCode;
        if (keyCode == Keys.ProcessKey && hwnd != IntPtr.Zero)
        {
            uint realVk = NativeMethods.ImmGetVirtualKey(hwnd) & 0xFF;
            if (realVk > 0 && realVk <= 254)
            {
                keyCode = (Keys)realVk;
            }
        }

        // 1. Key-capture recording: intercept BEFORE WinForms ProcessDialogKey swallows Esc, Tab, CapsLock, Arrows, Space, Enter, Alt!
        if (_recordingKey)
        {
            if (_editorPanel.IsTextInputFocused)
            {
                _recordingKey = false;
                SyncEditorPanels();
                return false;
            }

            _recordingKey = false;
            BindSelectedTouchKey(keyCode);
            return true;
        }

        bool typingInTextBox = (_imeBar.Visible && _imeBar.ContainsFocus) || _editorPanel.IsTextInputFocused;
        if (!typingInTextBox)
        {
            if (keyCode == Keys.F8)
            {
                TriggerF8HotkeyToggle();
                return true;
            }

            if (keyCode == Keys.F11)
            {
                ToggleFullScreenRequested?.Invoke();
                return true;
            }

            if (keyCode == Keys.F12)
            {
                TriggerF12HotkeyToggle();
                return true;
            }
        }

        // 2. In Play Mode, swallow ALL dialog/command keys (Esc, Tab, CapsLock, Space, Enter, Alt, Arrows, etc.)
        // so WinForms never moves focus to toolbar buttons, clicks focused buttons on Space, or opens Alt system menu!
        if (_controller.Mode == WorkbenchMode.Play)
        {
            if (keyCode == Keys.Escape && !_controller.ActiveProfile.UsesKey(Keys.Escape))
            {
                _controller.TrySetMode(WorkbenchMode.Browse, NativeMethods.IsKeyDown);
                _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
            }

            return true;
        }

        return false;
    }

    private void TriggerF8HotkeyToggle()
    {
        if (_controller.IsSwiping)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastF8HotkeyMs < 180)
        {
            return;
        }

        _lastF8HotkeyMs = now;
        ExecutePlayModeToggle();
    }

    private void TriggerF12HotkeyToggle()
    {
        long now = Environment.TickCount64;
        if (now - _lastF12HotkeyMs < 180)
        {
            return;
        }

        _lastF12HotkeyMs = now;
        TogglePlayKeyHints();
        _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
    }

    public void ExecutePlayModeToggle()
    {
        if (_controller.IsSwiping)
        {
            return;
        }

        _lastF8HotkeyMs = Environment.TickCount64;

        if (_controller.Mode == WorkbenchMode.Play)
        {
            _pendingEnterPlayOnAttach = false;
            _controller.TrySetMode(WorkbenchMode.Browse, NativeMethods.IsKeyDown);
            _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
            return;
        }

        if (!_controller.IsChannelConnected && !_controller.IsPreviewMode)
        {
            if (_controller.IsBusy || _connectingForPlay)
            {
                _pendingEnterPlayOnAttach = !_pendingEnterPlayOnAttach;
                _captureToggle.Text = _pendingEnterPlayOnAttach ? "连接后自动游玩…" : "▶ 开始游玩 · F8";
                _captureToggle.Invalidate();
                _statusLabel.Text = _pendingEnterPlayOnAttach
                    ? "正在完成手机画面连接，就绪后自动进入游玩模式…"
                    : "已取消自动进入游玩，等待画面连接完成。";
                return;
            }

            _connectingForPlay = true;
            _pendingEnterPlayOnAttach = true;
            _captureToggle.Text = "连接后自动游玩…";
            _captureToggle.Invalidate();
            _statusLabel.Text = "正在连接手机画面并启动游玩模式…";
            UiAsyncHelper.RunSafe(this, async () =>
            {
                try
                {
                    await _controller.EnsureSessionAsync();
                    if (!IsDisposed && _pendingEnterPlayOnAttach && _controller.IsChannelConnected)
                    {
                        _pendingEnterPlayOnAttach = false;
                        _lastF8HotkeyMs = Environment.TickCount64;
                        _controller.TrySetMode(WorkbenchMode.Play, NativeMethods.IsKeyDown);
                        _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
                    }
                }
                finally
                {
                    _connectingForPlay = false;
                    if (!IsDisposed && _controller.Mode != WorkbenchMode.Play && !_pendingEnterPlayOnAttach)
                    {
                        _captureToggle.Text = "▶ 开始游玩 · F8";
                        _captureToggle.StyleKind = ButtonStyleKind.Primary;
                        _captureToggle.Invalidate();
                    }
                }
            }, err =>
            {
                _pendingEnterPlayOnAttach = false;
                _captureToggle.Text = "▶ 开始游玩 · F8";
                _captureToggle.StyleKind = ButtonStyleKind.Primary;
                _captureToggle.Invalidate();
                _statusLabel.Text = err.Message;
            });
            return;
        }

        _pendingEnterPlayOnAttach = false;
        _controller.TrySetMode(WorkbenchMode.Play, NativeMethods.IsKeyDown);
        _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
    }

    public void HandleKeyDown(KeyEventArgs e)
    {
        if (_phoneImeBox.Focused && _phoneImeBox.IsImeComposing)
        {
            return;
        }

        if (ProcessHostCmdKey(IsHandleCreated ? Handle : IntPtr.Zero, e.KeyData))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // If user is typing inside top paste bar or Keymap Editor inputs, never intercept normal typing keys
        if ((_imeBar.Visible && _imeBar.ContainsFocus) || _editorPanel.IsTextInputFocused)
        {
            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit)
        {
            if (e.KeyCode == Keys.Delete && !_editorPanel.ContainsFocus && _selectedBindingIndex >= 0)
            {
                DeleteSelectedBinding();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }

            return;
        }

        if (_controller.Mode != WorkbenchMode.Browse || !_controller.IsChannelConnected)
        {
            return;
        }

        if (e.Control && e.Shift && e.KeyCode == Keys.I)
        {
            _phoneImeBox.FlushCommittedTextNow();
            ToggleImeBar(!_imeBar.Visible);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (e.Control && !e.Alt)
        {
            if (e.KeyCode == Keys.V)
            {
                _phoneImeBox.FlushCommittedTextNow();
                TryPasteWindowsClipboardToPhone();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.C)
            {
                _phoneImeBox.FlushCommittedTextNow();
                _controller.RequestPhoneCopy(cut: false);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.X)
            {
                _phoneImeBox.FlushCommittedTextNow();
                _controller.RequestPhoneCopy(cut: true);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
        }

        if (AndroidKeycodes.TryMapBrowseSpecialKey(e.KeyCode, e.Modifiers, out int androidKey, out int meta))
        {
            _phoneImeBox.FlushCommittedTextNow();
            RunPointerAction(() => _controller.SendBrowseKey(androidKey, meta));
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    public void HandleKeyPress(KeyPressEventArgs e)
    {
        if (_recordingKey ||
            _controller.Mode != WorkbenchMode.Browse ||
            !_controller.IsChannelConnected ||
            _phoneImeBox.Focused ||
            (_imeBar.Visible && _imeBar.ContainsFocus) ||
            _editorPanel.IsTextInputFocused)
        {
            return;
        }

        if ((ModifierKeys & (Keys.Control | Keys.Alt)) != 0)
        {
            return;
        }

        if (!char.IsControl(e.KeyChar))
        {
            string s = e.KeyChar.ToString();
            RunPointerAction(() => _controller.SendBrowseText(s));
            e.Handled = true;
        }
    }

    public Task EnsureSessionAsync() => _controller.EnsureSessionAsync();
    public Task ShutdownAsync() => _controller.ShutdownAsync();

    internal void AttachExternalVideoForTesting(IntPtr sourceWindowHandle)
    {
        var host = FindForm() ?? throw new InvalidOperationException("WorkbenchView must be hosted in a Form.");
        _liveVideo?.Dispose();
        _liveVideo = new LiveVideoSurface(host.Handle, sourceWindowHandle);
        AttachOverlayForHost(host);
        FitLiveVideo();
    }

    internal void SetupPreviewFrame(bool editing)
    {
        if (_canvas.StaticImage == null)
        {
            var bmp = CreatePreviewBitmap(1920, 1080, "实时手机模拟器 · 原生 Raw Input 视角 · 音画超低延迟");
            _canvas.StaticImage = bmp;
            _controller.SetPreviewScreenSize(bmp.Size);
        }

        UpdatePhysicalScreenText("物理屏幕：已关闭 · 系统唤醒");
        _controller.TrySetMode(editing ? WorkbenchMode.Edit : WorkbenchMode.Browse, _ => false);
        _statusLabel.Text = editing
            ? "键位编辑 · 右键/双击画面或点右侧「＋新增按键」即可添加；改动自动保存。"
            : "手机模拟器 · 右键返回 · 滚轮滑动 · Ctrl+V 粘贴中文 · F8 开始游玩";
        InvalidateOverlays();
    }

    internal void PreviewRotate(bool landscape)
    {
        _controller.ApplyPendingOrientation(landscape ? 1 : 0);
        _canvas.StaticImage?.Dispose();
        var size = _controller.PhoneScreenSize;
        _canvas.StaticImage = CreatePreviewBitmap(size.Width, size.Height, "横竖屏自适应比例预览");
        InvalidateOverlays();
    }

    internal void PreviewSelectTarget(MappingTargetKind kind, int bindingIndex = -1)
    {
        SelectTarget(kind, bindingIndex);
    }

    internal void PreviewZoom(float zoom)
    {
        if (Math.Abs(zoom - 1f) < 0.001f)
        {
            _controller.FitViewport();
        }
        else
        {
            _controller.ZoomAt(_canvas.ClientSize, zoom, CanvasCenter());
        }
    }

    private void ToggleImeBar(bool show)
    {
        _imeBar.Visible = show;
        _imeToggleButton.Selected = show;
        _imeToggleButton.Invalidate();
        if (show)
        {
            _imeInput.FocusInput();
        }
        else
        {
            FocusInteractiveSurface();
        }

        QueueFitLive();
    }

    private void TogglePlayKeyHints()
    {
        _controller.UpdateSettings(s => s.ShowKeyHintsInPlay = !s.ShowKeyHintsInPlay);
        SyncSettingsToToolbar();
        if (_overlay != null && !_overlay.IsDisposed)
        {
            _overlay.ShowPlayHud = _controller.Settings.ShowKeyHintsInPlay;
        }

        InvalidateOverlays();
        _statusLabel.Text = _controller.Settings.ShowKeyHintsInPlay
            ? "已开启游玩键位提示浮层 (F12 可隐藏)。"
            : "已隐藏游玩键位提示浮层 (F12 可显示)。";
    }

    private void TryPasteWindowsClipboardToPhone()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    _controller.PasteTextToPhone(text);
                    _statusLabel.Text = "已将电脑剪贴板内容粘贴到手机。";
                }
            }
        }
        catch (Exception e)
        {
            _statusLabel.Text = "读取剪贴板失败：" + e.Message;
        }
    }

    private void SyncSettingsToToolbar()
    {
        var s = _controller.Settings;
        _audioToggle.Text = s.AudioEnabled ? "声音: 开" : "声音: 静音";
        _audioToggle.Selected = s.AudioEnabled;
        _audioToggle.Invalidate();

        string sizeBadge = s.MaxVideoSize > 0 ? $"{s.MaxVideoSize}P" : "原生";
        _qualityButton.Text = $"{s.MaxFps}FPS·{sizeBadge}·{s.VideoBitrateMbps}M ▾";
        _qualityButton.Invalidate();

        _hudToggle.Selected = s.ShowKeyHintsInPlay;
        _hudToggle.Invalidate();

        _pinTopButton.Selected = s.AlwaysOnTop;
        _pinTopButton.Invalidate();

        if (_overlay != null && !_overlay.IsDisposed)
        {
            _overlay.ShowPlayHud = s.ShowKeyHintsInPlay;
        }
    }

    private void WireControllerEvents()
    {
        _controller.StatusChanged += text => UiAsyncHelper.MarshalToUi(this, () => _statusLabel.Text = text);
        _controller.ModeChanged += mode => UiAsyncHelper.MarshalToUi(this, () => OnModeChanged(mode));
        _controller.SettingsChanged += () => UiAsyncHelper.MarshalToUi(this, SyncSettingsToToolbar);
        _controller.PhoneClipboardReceived += text => UiAsyncHelper.MarshalToUi(this, () =>
        {
            try
            {
                Clipboard.SetText(text);
                _statusLabel.Text = "手机复制内容已自动同步到电脑剪贴板。";
            }
            catch
            {
            }
        });
        _controller.StaticFrameUpdated += bmp => UiAsyncHelper.MarshalToUi(this, () =>
        {
            _canvas.StaticImage?.Dispose();
            _canvas.StaticImage = bmp;
            InvalidateOverlays();
        });
        _controller.VideoAttached += () => UiAsyncHelper.MarshalToUi(this, OnVideoAttached);
        _controller.SessionStopped += () => UiAsyncHelper.MarshalToUi(this, OnSessionStopped);
        _controller.ViewportChanged += () => UiAsyncHelper.MarshalToUi(this, OnViewportChanged);
        _controller.OrientationChanged += () => UiAsyncHelper.MarshalToUi(this, () =>
        {
            if (!_controller.IsSwiping && _controller.ApplyPendingOrientation())
            {
                PhoneOrientationApplied?.Invoke();
            }
        });
        _controller.ProfilesChanged += () => UiAsyncHelper.MarshalToUi(this, () =>
        {
            RefreshProfileCombo();
            EnsureValidEditorSelection();
            SyncEditorPanels();
            InvalidateOverlays();
        });
        _controller.DevicesChanged += () => UiAsyncHelper.MarshalToUi(this, RefreshDeviceCombo);
    }

    private void WireToolbarEvents()
    {
        _deviceBox.SelectedIndexChanged += (_, _) =>
        {
            if (_syncingDevices || _deviceBox.SelectedItem is not DeviceComboItem { Entry: { } entry })
            {
                return;
            }

            if (string.Equals(entry.Serial, _controller.ConnectedSerial, StringComparison.Ordinal) && _controller.IsStreaming)
            {
                return;
            }

            UiAsyncHelper.RunSafe(
                this,
                () => _controller.SelectDeviceAsync(entry.Serial),
                err => _statusLabel.Text = err.Message);
        };

        _scanDevicesButton.Click += (_, _) =>
        {
            _statusLabel.Text = "正在扫描手机与调试通道…";
            UiAsyncHelper.RunSafe(
                this,
                () => _controller.ScanDevicesAndAutoConnectAsync(manualRescan: true, autoConnectIfIdle: true),
                err => _statusLabel.Text = err.Message);
        };
        _deviceBoxAdbBtn.Click += (_, _) => OpenAdbDoctorRequested?.Invoke();

        _profileBox.SelectedIndexChanged += (_, _) =>
        {
            if (_syncingProfiles || _profileBox.SelectedItem is not GameProfileDescriptor descriptor)
            {
                return;
            }

            _controller.ExitPlayModeIfActive();
            if (!_controller.TryLoadProfile(descriptor, out string? error) && error != null)
            {
                MessageBox.Show(this, error, "配置加载失败，使用未保存的默认布局");
            }

            EnsureValidEditorSelection(preferFirstTouch: true);
            UpdateProfileActionButtons();
            SyncEditorPanels();
            InvalidateOverlays();
        };

        _newProfileButton.Click += (_, _) => OnCreateProfileClicked();
        _renameProfileButton.Click += (_, _) => OnRenameProfileClicked();

        _manageProfilesButton.Click += (_, _) =>
        {
            UpdateProfileActionButtons();
            _profileMenu.Show(_manageProfilesButton, new Point(0, _manageProfilesButton.Height + 2));
        };

        _editToggle.Click += (_, _) =>
        {
            var next = _controller.Mode == WorkbenchMode.Edit ? WorkbenchMode.Browse : WorkbenchMode.Edit;
            _controller.TrySetMode(next, NativeMethods.IsKeyDown);
        };

        _saveToggle.Click += (_, _) =>
        {
            try
            {
                _controller.SaveActiveProfile();
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "无法保存");
            }
        };

        _hudToggle.Click += (_, _) => TogglePlayKeyHints();

        _captureToggle.Click += (_, _) => ExecutePlayModeToggle();

        _audioToggle.Click += (_, _) => UiAsyncHelper.RunSafe(
            this,
            () => _controller.ApplyStreamQualityAndRestartIfStreamingAsync(s => s.AudioEnabled = !s.AudioEnabled),
            err => _statusLabel.Text = err.Message);

        _imeToggleButton.Click += (_, _) => ToggleImeBar(!_imeBar.Visible);
        _snapRatioButton.Click += (_, _) => SnapAspectRatioRequested?.Invoke();
        _pinTopButton.Click += (_, _) =>
        {
            _controller.UpdateSettings(s => s.AlwaysOnTop = !s.AlwaysOnTop);
            AlwaysOnTopChanged?.Invoke(_controller.Settings.AlwaysOnTop);
        };
        _fullScreenButton.Click += (_, _) => ToggleFullScreenRequested?.Invoke();
    }

    private void OnSaveAsDefaultClicked()
    {
        _controller.ExitPlayModeIfActive();
        try
        {
            _controller.SaveActiveAsDefaultProfile();
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, "无法保存为 Default 方案");
        }
    }

    private void OnCreateProfileClicked()
    {
        _controller.ExitPlayModeIfActive();
        var (ok, name, copyCurrent) = ProfileNameDialog.Show(
            this,
            "新建游戏方案",
            "请输入新方案名称（保存为 Data\\mapping-*.json）：",
            "",
            showCopyOption: true);
        if (!ok)
        {
            return;
        }

        try
        {
            _controller.CreateProfile(name, copyCurrent);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, "无法新建方案");
        }
    }

    private void OnRenameProfileClicked()
    {
        _controller.ExitPlayModeIfActive();
        var (ok, name, _) = ProfileNameDialog.Show(
            this,
            "重命名方案",
            "请输入新的方案显示名称：",
            _controller.ActiveDescriptor.DisplayName,
            showCopyOption: false);
        if (!ok)
        {
            return;
        }

        try
        {
            _controller.RenameActiveProfile(name);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, "无法重命名方案");
        }
    }

    private void OnDeleteProfileClicked()
    {
        _controller.ExitPlayModeIfActive();
        var target = _controller.ActiveDescriptor;
        if (_controller.IsActiveProfileBuiltIn)
        {
            MessageBox.Show(this, "内置默认方案不可删除。", "删除方案");
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"确定删除自定义方案「{target.DisplayName}」吗？",
            "删除方案",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _controller.DeleteActiveProfile();
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, "无法删除方案");
        }
    }

    private void ScheduleProfileAutoSave()
    {
        _controller.MarkProfileDirty();
        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void FlushAutoSaveWithFeedback()
    {
        if (_controller.AutoSaveIfDirty())
        {
            _statusLabel.Text = $"✓ 键位改动已自动保存至「{_controller.ActiveDescriptor.DisplayName}」";
        }
    }

    private void DeleteSelectedBinding()
    {
        _controller.ExitPlayModeIfActive();
        if (_selectedBindingIndex >= 0 && _selectedBindingIndex < _controller.ActiveProfile.Bindings.Count)
        {
            int removedIdx = _selectedBindingIndex;
            _controller.ActiveProfile.Bindings.RemoveAt(removedIdx);
            ScheduleProfileAutoSave();

            if (_controller.ActiveProfile.Bindings.Count > 0)
            {
                _selectedTarget = MappingTargetKind.Touch;
                _selectedBindingIndex = Math.Min(removedIdx, _controller.ActiveProfile.Bindings.Count - 1);
            }
            else
            {
                _selectedBindingIndex = -1;
                _selectedTarget = MappingTargetKind.Wheel;
            }

            SyncEditorPanels();
            InvalidateOverlays();
        }
    }

    private void WireEditorPanelEvents()
    {
        _editorPanel.FinishEditingRequested += () => _controller.TrySetMode(WorkbenchMode.Browse, NativeMethods.IsKeyDown);
        _editorPanel.SaveAsDefaultRequested += OnSaveAsDefaultClicked;
        _editorPanel.RenameProfileRequested += newName =>
        {
            _controller.ExitPlayModeIfActive();
            try
            {
                _controller.RenameActiveProfile(newName);
                _canvas.Focus();
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "无法修改方案名称");
            }
        };
        _editorPanel.SaveAsNewProfileRequested += suggestedName =>
        {
            _controller.ExitPlayModeIfActive();
            string initial = string.IsNullOrWhiteSpace(suggestedName) || suggestedName == _controller.ActiveDescriptor.DisplayName
                ? _controller.ActiveDescriptor.DisplayName + " - 副本"
                : suggestedName;
            var (ok, name, copyCurrent) = ProfileNameDialog.Show(
                this,
                "另存为新方案",
                "请输入自定义方案名称（保存为 Data\\mapping-*.json）：",
                initial,
                showCopyOption: true);
            if (!ok)
            {
                return;
            }

            try
            {
                _controller.CreateProfile(name, copyCurrent);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "无法另存新方案");
            }
        };
        _editorPanel.AddBindingRequested += kind => AddBindingAt(null, kind);
        _editorPanel.SelectWheelRequested += () => SelectTarget(MappingTargetKind.Wheel);
        _editorPanel.SelectAimRequested += () => SelectTarget(MappingTargetKind.Aim);
        _editorPanel.TouchSelected += idx => SelectTarget(MappingTargetKind.Touch, idx);
        _editorPanel.DeleteSelectedRequested += DeleteSelectedBinding;
        _editorPanel.CancelKeyCaptureRequested += () =>
        {
            if (_recordingKey)
            {
                _recordingKey = false;
                SyncEditorPanels();
            }
        };

        _editorPanel.PositionEdited += (x, y) =>
        {
            _controller.ExitPlayModeIfActive();
            ApplyNormalizedPosition(x, y);
            ScheduleProfileAutoSave();
            InvalidateOverlays();
        };
        _editorPanel.ActionNameEdited += name =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count)
            {
                return;
            }

            _controller.ExitPlayModeIfActive();
            var binding = _controller.ActiveProfile.Bindings[_selectedBindingIndex];
            binding.Name = name;
            ScheduleProfileAutoSave();
            _editorPanel.SyncBindingNameInPlace(_selectedBindingIndex, binding);
            InvalidateOverlays();
        };
        _editorPanel.BindingKindEdited += kind =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count)
            {
                return;
            }

            _controller.ExitPlayModeIfActive();
            var b = _controller.ActiveProfile.Bindings[_selectedBindingIndex];
            var prev = b.Kind;
            b.Kind = kind;
            if (kind == TouchBindingKind.Swipe && Math.Abs(b.EndX - b.X) < 0.005f && Math.Abs(b.EndY - b.Y) < 0.005f)
            {
                b.EndX = Math.Clamp(b.X + 0.12f, 0.02f, 0.98f);
                b.EndY = Math.Clamp(b.Y - 0.12f, 0.02f, 0.98f);
            }

            if (kind == TouchBindingKind.FreeLook && GameKeys.IsWheelBinding(b.Key))
            {
                b.Key = _controller.ActiveProfile.PickAvailableKey();
            }

            try
            {
                _controller.ActiveProfile.Validate();
                ScheduleProfileAutoSave();
            }
            catch (IOException err)
            {
                b.Kind = prev;
                _statusLabel.Text = err.Message;
            }

            SyncEditorPanels();
            InvalidateOverlays();
        };
        _editorPanel.StartKeyCaptureRequested += () =>
        {
            if (_selectedBindingIndex < 0)
            {
                return;
            }

            if (_recordingKey)
            {
                _recordingKey = false;
                SyncEditorPanels();
                return;
            }

            _recordingKey = true;
            _editorPanel.ShowRecordingPrompt();
        };
        _editorPanel.QuickBindKeyRequested += key =>
        {
            _recordingKey = false;
            BindSelectedTouchKey(key);
        };
        _editorPanel.TurboCpsEdited += cps =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count) return;
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].TurboCps = cps;
            ScheduleProfileAutoSave();
            InvalidateOverlays();
        };
        _editorPanel.SwipeEndEdited += (ex, ey) =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count) return;
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].EndX = ex;
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].EndY = ey;
            ScheduleProfileAutoSave();
            InvalidateOverlays();
        };
        _editorPanel.SwipeDurationEdited += ms =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count) return;
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].SwipeDurationMs = ms;
            ScheduleProfileAutoSave();
        };
        _editorPanel.FreeLookSensitivityEdited += mult =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count) return;
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].FreeLookSensitivity = mult;
            ScheduleProfileAutoSave();
        };

        _editorPanel.WheelEnabledEdited += enabled =>
        {
            _controller.ExitPlayModeIfActive();
            bool prev = _controller.ActiveProfile.WheelEnabled;
            _controller.ActiveProfile.WheelEnabled = enabled;
            try
            {
                _controller.ActiveProfile.Validate();
                ScheduleProfileAutoSave();
            }
            catch (IOException err)
            {
                _controller.ActiveProfile.WheelEnabled = prev;
                _statusLabel.Text = err.Message;
                SyncEditorPanels();
            }

            InvalidateOverlays();
        };
        _editorPanel.WheelRadiusEdited += radius =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Radius = radius;
            ScheduleProfileAutoSave();
            InvalidateOverlays();
        };
        _editorPanel.SprintShiftEdited += enabled =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.WheelSprintKey = enabled ? Keys.LShiftKey : Keys.None;
            ScheduleProfileAutoSave();
        };
        _editorPanel.SprintMultiplierEdited += mult =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.WheelSprintMultiplier = mult;
            ScheduleProfileAutoSave();
        };

        _editorPanel.CameraModeEdited += mode =>
        {
            _controller.ExitPlayModeIfActive();
            var prev = _controller.ActiveProfile.EffectiveCameraMode;
            _controller.ActiveProfile.EffectiveCameraMode = mode;
            try
            {
                _controller.ActiveProfile.Validate();
                ScheduleProfileAutoSave();
            }
            catch (IOException err)
            {
                _controller.ActiveProfile.EffectiveCameraMode = prev;
                _statusLabel.Text = err.Message;
                SyncEditorPanels();
            }

            InvalidateOverlays();
        };
        _editorPanel.AltCursorModeEdited += altMode =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.AltCursorMode = altMode;
            ScheduleProfileAutoSave();
        };
        _editorPanel.SensitivityEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Sensitivity = value;
            ScheduleProfileAutoSave();
        };
        _editorPanel.VerticalSensitivityEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.VerticalSensitivity = value;
            ScheduleProfileAutoSave();
        };
        _editorPanel.LookRangeEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.LookRange = value;
            ScheduleProfileAutoSave();
        };
        _editorPanel.RecoilSpeedEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.FireRecoilVerticalSpeed = value;
            ScheduleProfileAutoSave();
        };
        _editorPanel.InvertYEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.InvertY = value;
            ScheduleProfileAutoSave();
        };
    }

    private void WireCanvasEvents()
    {
        _canvas.SizeChanged += (_, _) =>
        {
            _controller.ClampViewport(_canvas.ClientSize);
            QueueFitLive();
        };
        _canvas.LocationChanged += (_, _) => QueueFitLive();
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
            {
                _overlay?.ClearAndHideImmediately();
            }

            FitLiveVideo();
        };

        _canvas.MouseDown += (_, e) =>
        {
            FocusViewportForPointer(e.Location);
            HandleSurfacePointerDown(_canvas, e);
        };
        _canvas.MouseMove += (_, e) => HandleSurfacePointerMove(e);
        _canvas.MouseUp += (_, e) => HandleSurfacePointerUp(_canvas, e);
        _canvas.MouseDoubleClick += (_, e) => HandleSurfaceDoubleClick(e);
        _canvas.MouseWheel += (_, e) => HandleSurfaceWheel(e);
        _canvas.MouseCaptureChanged += (_, _) => HandleSurfaceCaptureChanged(_canvas);
        _canvas.KeyDown += (_, e) => HandleKeyDown(e);
        _canvas.KeyPress += (_, e) => HandleKeyPress(e);

        _canvas.DragEnter += (_, e) =>
        {
            e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        };
        _canvas.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                OnFilesDropped(files);
            }
        };
    }

    private void OnFilesDropped(IReadOnlyList<string> paths)
    {
        _controller.ExitPlayModeIfActive();
        UiAsyncHelper.RunSafe(
            this,
            () => _controller.HandleDroppedFilesAsync(paths),
            err => _statusLabel.Text = "拖拽传输失败：" + err.Message);
    }

    private void OnVideoAttached()
    {
        var host = FindForm();
        if (host == null || _controller.VideoWindowHandle == IntPtr.Zero)
        {
            return;
        }

        _liveVideo?.Dispose();
        _liveVideo = new LiveVideoSurface(host.Handle, _controller.VideoWindowHandle, syncSourceToViewport: true);
        AttachOverlayForHost(host);

        _rawInput.Register(host.Handle);
        _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
        _inputTimer.Start();
        _healthTimer.Start();
        FitLiveVideo();

        if (_pendingEnterPlayOnAttach && _controller.IsChannelConnected)
        {
            _pendingEnterPlayOnAttach = false;
            _lastF8HotkeyMs = Environment.TickCount64;
            _controller.TrySetMode(WorkbenchMode.Play, NativeMethods.IsKeyDown);
            _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
        }
    }

    private void AttachOverlayForHost(Form host)
    {
        if (_overlay != null)
        {
            _overlay.ClearAndHideImmediately();
            _overlay.Close();
            _overlay.Dispose();
        }

        _overlay = new MappingOverlayForm
        {
            Owner = host,
            Bounds = _canvas.RectangleToScreen(_canvas.ClientRectangle),
            ShowPlayHud = _controller.Settings.ShowKeyHintsInPlay,
            RenderOverlay = (g, _, dpi) =>
            {
                var imageRect = _controller.GetImageRect(_canvas.ClientSize);
                if (_controller.Mode == WorkbenchMode.Edit)
                {
                    MappingOverlayRenderer.Draw(
                        g,
                        imageRect,
                        _controller.ActiveProfile,
                        _selectedTarget,
                        _selectedBindingIndex,
                        dpi);
                }
                else if (_controller.Mode == WorkbenchMode.Play && _controller.Settings.ShowKeyHintsInPlay)
                {
                    MappingOverlayRenderer.DrawPlayHud(
                        g,
                        imageRect,
                        _controller.ActiveProfile,
                        _controller.Settings.KeyHintOpacityPercent,
                        _controller.InputEngine.IsFreeCursorActive,
                        dpi);
                }
            }
        };

        WireOverlayEvents(_overlay);
        _overlay.SetMode(_controller.Mode);
    }

    internal void WireOverlayEvents(MappingOverlayForm surface)
    {
        surface.PointerDown = e => RunPointerAction(() =>
        {
            var host = FindForm();
            if (host != null && NativeMethods.GetForegroundWindow() != host.Handle)
            {
                host.Activate();
            }

            FocusViewportForPointer(e.Location);
            HandleSurfacePointerDown(surface, e);
        });
        surface.PointerMove = e => RunPointerAction(() => HandleSurfacePointerMove(e));
        surface.PointerUp = e => RunPointerAction(() => HandleSurfacePointerUp(surface, e));
        surface.PointerDoubleClick = e => RunPointerAction(() => HandleSurfaceDoubleClick(e));
        surface.PointerWheel = HandleSurfaceWheel;
        surface.OverlayCmdKey = ProcessHostCmdKey;
        surface.OverlayKeyDown = HandleKeyDown;
        surface.OverlayKeyPress = HandleKeyPress;
        surface.FilesDropped = OnFilesDropped;
        surface.MouseCaptureChanged += (_, _) => RunPointerAction(() => HandleSurfaceCaptureChanged(surface));
    }

    private void OnSessionStopped()
    {
        _pendingEnterPlayOnAttach = false;
        _inputTimer.Stop();
        _healthTimer.Stop();
        _rawInput.ResetAccumulators();
        ResetLocalPointerState();

        if (_overlay != null)
        {
            _overlay.ClearAndHideImmediately();
            _overlay.Close();
            _overlay.Dispose();
            _overlay = null;
        }

        _liveVideo?.Dispose();
        _liveVideo = null;
        InvalidateOverlays();
    }

    private void EnsureValidEditorSelection(bool preferFirstTouch = false)
    {
        int count = _controller.ActiveProfile.Bindings.Count;
        if (preferFirstTouch && count > 0)
        {
            _selectedTarget = MappingTargetKind.Touch;
            _selectedBindingIndex = 0;
            return;
        }

        if (_selectedTarget == MappingTargetKind.Touch)
        {
            if (count == 0)
            {
                _selectedTarget = MappingTargetKind.Wheel;
                _selectedBindingIndex = -1;
            }
            else if (_selectedBindingIndex < 0 || _selectedBindingIndex >= count)
            {
                _selectedBindingIndex = 0;
            }
        }
    }

    private void OnModeChanged(WorkbenchMode mode)
    {
        ResetLocalPointerState();
        _rawInput.ResetAccumulators();
        _lastObservedFreeCursor = false;
        _recordingKey = false;

        bool editing = mode == WorkbenchMode.Edit;

        _editToggle.Text = editing ? "完成编辑" : "编辑键位";
        _editToggle.Selected = editing;
        _editToggle.Invalidate();

        _saveToggle.Visible = editing;
        bool playing = mode == WorkbenchMode.Play;
        _captureToggle.Text = playing ? "■ 停止游玩 · F8" : "▶ 开始游玩 · F8";
        _captureToggle.StyleKind = playing ? ButtonStyleKind.Success : ButtonStyleKind.Primary;
        _captureToggle.Invalidate();
        _primaryToolbar.PerformLayout();

        if (editing)
        {
            if ((_selectedTarget != MappingTargetKind.Touch || _selectedBindingIndex < 0) &&
                _controller.ActiveProfile.Bindings.Count > 0)
            {
                _selectedTarget = MappingTargetKind.Touch;
                _selectedBindingIndex = 0;
            }

            SyncEditorPanels();
        }

        bool showDrawer = editing && !_immersiveHidden;
        if (showDrawer != _editorPanel.Visible)
        {
            int drawerWidth = _editorDrawerWidth;
            if (showDrawer)
            {
                // Expand outer host window first so _leftEmulatorColumn & _canvas never shrink!
                EditDrawerToggled?.Invoke(true, drawerWidth);
                _outerSplitGrid.SuspendLayout();
                _editorPanel.Visible = true;
                _outerSplitGrid.ColumnStyles[1].Width = drawerWidth;
                _outerSplitGrid.ResumeLayout(true);
            }
            else
            {
                _outerSplitGrid.SuspendLayout();
                _editorPanel.Visible = false;
                _outerSplitGrid.ColumnStyles[1].Width = 0f;
                _outerSplitGrid.ResumeLayout(true);
                EditDrawerToggled?.Invoke(false, drawerWidth);
            }

            PerformLayout();
        }

        if (_overlay != null && !_overlay.IsDisposed)
        {
            _overlay.ShowPlayHud = _controller.Settings.ShowKeyHintsInPlay;
            _overlay.SetMode(mode);
        }

        if (mode == WorkbenchMode.Browse)
        {
            _phoneImeBox.EnableForBrowse();
        }
        else
        {
            _phoneImeBox.ResetAndDisable();
        }

        if (mode == WorkbenchMode.Play)
        {
            var host = FindForm();
            if (host != null && host.Visible && NativeMethods.GetForegroundWindow() != host.Handle)
            {
                host.Activate();
            }

            _canvas.Focus();
        }
        else if (mode == WorkbenchMode.Edit && !_editorPanel.IsTextInputFocused)
        {
            _canvas.Focus();
        }

        InvalidateOverlays();
        FitLiveVideo();
    }

    private void FocusInteractiveSurface()
    {
        if (_controller.Mode == WorkbenchMode.Browse && !_recordingKey)
        {
            _phoneImeBox.EnableForBrowse();
            _phoneImeBox.FocusAtCanvasPoint(CanvasCenter(), _canvas.ClientSize);
        }
        else
        {
            _canvas.Focus();
        }
    }

    private void FocusViewportForPointer(Point canvasLocation)
    {
        if (_controller.Mode == WorkbenchMode.Browse && !_recordingKey)
        {
            _phoneImeBox.EnableForBrowse();
            _phoneImeBox.FocusAtCanvasPoint(canvasLocation, _canvas.ClientSize);
        }
        else
        {
            _canvas.Focus();
        }
    }

    private void OnViewportChanged()
    {
        _viewFitButton.Text = Math.Abs(_controller.ViewZoom - 1f) < 0.001f
            ? "适配"
            : $"{_controller.ViewZoom:P0} · 适配";
        InvalidateOverlays();
        QueueFitLive();
    }

    private void HandleSurfacePointerDown(Control surface, MouseEventArgs e)
    {
        if (_recordingKey)
        {
            Keys? mouseKey = e.Button switch
            {
                MouseButtons.Left => Keys.LButton,
                MouseButtons.Right => Keys.RButton,
                MouseButtons.Middle => Keys.MButton,
                MouseButtons.XButton1 => Keys.XButton1,
                MouseButtons.XButton2 => Keys.XButton2,
                _ => null
            };
            if (mouseKey.HasValue)
            {
                _recordingKey = false;
                BindSelectedTouchKey(mouseKey.Value);
                return;
            }
        }

        if (_controller.IsSwiping)
        {
            return;
        }

        if (e.Button == MouseButtons.Middle)
        {
            if (_controller.Mode != WorkbenchMode.Play)
            {
                _panning = true;
                _panMoved = false;
                _panStart = e.Location;
                _panOrigin = _controller.ViewPan;
                surface.Capture = true;
            }

            return;
        }

        // Edit mode shortcut: Right-Click anywhere inside the phone viewport immediately adds a new key binding!
        if (_controller.Mode == WorkbenchMode.Edit && e.Button == MouseButtons.Right)
        {
            var imageRect = _controller.GetImageRect(_canvas.ClientSize);
            if (imageRect.Contains(e.Location))
            {
                AddBindingAt(e.Location, TouchBindingKind.Tap);
            }

            return;
        }

        // Browse mode shortcut buttons: Right-Click = Back, Side buttons = Back / AppSwitch
        if (_controller.Mode == WorkbenchMode.Browse && _controller.IsChannelConnected)
        {
            if (e.Button == MouseButtons.Right && _controller.Settings.RightClickBackInBrowse)
            {
                _controller.SendAndroidBack();
                return;
            }

            if (e.Button == MouseButtons.XButton1)
            {
                _controller.SendAndroidBack();
                return;
            }

            if (e.Button == MouseButtons.XButton2)
            {
                _controller.SendAndroidAppSwitch();
                return;
            }
        }

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit)
        {
            if (_controller.IsBusy)
            {
                return;
            }

            var imageRect = _controller.GetImageRect(_canvas.ClientSize);
            var hit = MappingOverlayRenderer.HitTest(
                e.Location,
                imageRect,
                _controller.ActiveProfile,
                DeviceDpi);

            if (!hit.IsHit)
            {
                return;
            }

            SelectTarget(hit.Target, hit.BindingIndex);
            _resizingWheel = hit.IsWheelResizeHandle;
            _draggingSwipeEnd = hit.IsSwipeEndHandle;
            if (!_draggingSwipeEnd &&
                hit.Target == MappingTargetKind.Touch &&
                hit.BindingIndex >= 0 &&
                hit.BindingIndex < _controller.ActiveProfile.Bindings.Count &&
                _controller.ActiveProfile.Bindings[hit.BindingIndex].Kind == TouchBindingKind.Swipe)
            {
                var b = _controller.ActiveProfile.Bindings[hit.BindingIndex];
                _swipeDragOffsetX = b.EndX - b.X;
                _swipeDragOffsetY = b.EndY - b.Y;
            }

            _draggingMarker = true;
            surface.Capture = true;
            return;
        }

        bool directAllowed = _controller.Mode == WorkbenchMode.Browse ||
                             (_controller.Mode == WorkbenchMode.Play &&
                              (_controller.InputEngine.IsFreeCursorActive ||
                               _controller.ActiveProfile.EffectiveCameraMode != CameraControlMode.FpsLocked));

        if (directAllowed && _controller.IsChannelConnected)
        {
            var phonePoint = MapCanvasToPhone(e.Location);
            if (phonePoint.HasValue)
            {
                _normalPointerDown = true;
                surface.Capture = true;
                _controller.SendDirectTouch(InputMapperEngine.NormalPointerId, phonePoint.Value, down: true);
            }
        }
    }

    private void HandleSurfacePointerMove(MouseEventArgs e)
    {
        if (_controller.IsSwiping)
        {
            return;
        }

        if (_panning)
        {
            int dx = e.X - _panStart.X;
            int dy = e.Y - _panStart.Y;
            if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            {
                _panMoved = true;
            }

            if (_panMoved && _controller.ViewZoom > 1.005f)
            {
                var nextPan = new PointF(_panOrigin.X + dx, _panOrigin.Y + dy);
                _controller.SetPan(_canvas.ClientSize, nextPan);
            }

            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit && _draggingMarker)
        {
            var imageRect = _controller.GetImageRect(_canvas.ClientSize);
            if (_resizingWheel && !imageRect.IsEmpty)
            {
                float wheelX = imageRect.X + _controller.ActiveProfile.WheelX * imageRect.Width;
                float shortSide = Math.Max(1f, Math.Min(imageRect.Width, imageRect.Height));
                float radius = Math.Clamp(Math.Abs(e.X - wheelX) / shortSide, 0.01f, 0.25f);
                _controller.ActiveProfile.Radius = radius;
                _controller.MarkProfileDirty();
                InvalidateOverlays();
            }
            else if (_draggingSwipeEnd)
            {
                var norm = ViewportMath.CanvasToNormalized(e.Location, _canvas.ClientRectangle, imageRect);
                if (norm.HasValue &&
                    _selectedBindingIndex >= 0 &&
                    _selectedBindingIndex < _controller.ActiveProfile.Bindings.Count)
                {
                    var b = _controller.ActiveProfile.Bindings[_selectedBindingIndex];
                    b.EndX = norm.Value.X;
                    b.EndY = norm.Value.Y;
                    _controller.MarkProfileDirty();
                    ThrottleDragPositionSync(b.X, b.Y, b.EndX, b.EndY);
                    InvalidateOverlays();
                }
            }
            else
            {
                PlaceSelectedMarkerAt(e.Location, duringDrag: true);
                _controller.MarkProfileDirty();
            }

            return;
        }

        if (_normalPointerDown)
        {
            var phonePoint = MapCanvasToPhone(e.Location);
            if (phonePoint.HasValue)
            {
                _controller.SendDirectTouch(InputMapperEngine.NormalPointerId, phonePoint.Value, down: true);
            }
        }
    }

    private void HandleSurfacePointerUp(Control surface, MouseEventArgs e)
    {
        if (_controller.IsSwiping)
        {
            return;
        }

        if (_panning && e.Button == MouseButtons.Middle)
        {
            bool wasClick = !_panMoved;
            _panning = false;
            _panMoved = false;
            surface.Capture = false;
            if (wasClick && _controller.Mode == WorkbenchMode.Browse && _controller.IsChannelConnected)
            {
                _controller.SendAndroidHome();
            }

            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit && _draggingMarker)
        {
            _draggingMarker = false;
            _resizingWheel = false;
            _draggingSwipeEnd = false;
            surface.Capture = false;
            SyncEditorPanels();
            _autoSaveTimer.Stop();
            FlushAutoSaveWithFeedback();
            return;
        }

        if (_normalPointerDown)
        {
            _normalPointerDown = false;
            surface.Capture = false;
            _controller.SendDirectTouch(InputMapperEngine.NormalPointerId, Point.Empty, down: false);
        }
    }

    private void HandleSurfaceDoubleClick(MouseEventArgs e)
    {
        if (_controller.Mode != WorkbenchMode.Edit || e.Button != MouseButtons.Left)
        {
            return;
        }

        var imageRect = _controller.GetImageRect(_canvas.ClientSize);
        if (!imageRect.Contains(e.Location))
        {
            return;
        }

        var hit = MappingOverlayRenderer.HitTest(e.Location, imageRect, _controller.ActiveProfile, DeviceDpi);
        if (hit.IsHit)
        {
            SelectTarget(hit.Target, hit.BindingIndex);
            return;
        }

        AddBindingAt(e.Location, TouchBindingKind.Tap);
    }

    private void HandleSurfaceWheel(MouseEventArgs e)
    {
        if (_recordingKey && e.Delta != 0)
        {
            _recordingKey = false;
            BindSelectedTouchKey(e.Delta > 0 ? GameKeys.WheelUp : GameKeys.WheelDown);
            return;
        }

        if (_controller.Mode == WorkbenchMode.Play)
        {
            if (_controller.InputEngine.IsFreeCursorActive && _controller.IsChannelConnected)
            {
                var phonePt = MapCanvasToPhone(e.Location);
                if (phonePt.HasValue)
                {
                    UiAsyncHelper.RunSafe(this, () => _controller.SendBrowseScrollAsync(phonePt.Value, e.Delta));
                }
            }
            else if (!_rawInput.IsRegistered)
            {
                _rawInput.AddWheelDelta(e.Delta);
            }

            return;
        }

        bool ctrl = (ModifierKeys & Keys.Control) != 0;
        bool shift = (ModifierKeys & Keys.Shift) != 0;

        if ((ctrl && shift) || (ctrl && (_controller.Mode == WorkbenchMode.Edit || !_controller.IsChannelConnected)))
        {
            _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom * MathF.Pow(1.15f, e.Delta / 120f), e.Location);
            return;
        }

        if (_controller.Mode != WorkbenchMode.Browse || !_controller.IsChannelConnected || e.Delta == 0)
        {
            return;
        }

        var targetPhonePoint = MapCanvasToPhone(e.Location) ??
                               new Point(_controller.PhoneScreenSize.Width / 2, _controller.PhoneScreenSize.Height / 2);

        if (ctrl)
        {
            UiAsyncHelper.RunSafe(this, () => _controller.PinchZoomOnPhoneAsync(targetPhonePoint, zoomIn: e.Delta > 0));
            return;
        }

        UiAsyncHelper.RunSafe(this, () => _controller.SendBrowseScrollAsync(targetPhonePoint, e.Delta, horizontal: shift));
    }

    private void HandleSurfaceCaptureChanged(Control surface)
    {
        if (!surface.Capture)
        {
            _panning = false;
            _panMoved = false;
            _draggingMarker = false;
            _resizingWheel = false;
            _draggingSwipeEnd = false;
            if (_normalPointerDown)
            {
                _normalPointerDown = false;
                _controller.SendDirectTouch(InputMapperEngine.NormalPointerId, Point.Empty, down: false);
            }
        }
    }

    private void OnRawInputArrived()
    {
        if (IsDisposed || _controller.Mode != WorkbenchMode.Play || !_controller.IsStreaming)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastFastInputTickMs >= 2)
        {
            _lastFastInputTickMs = now;
            TickInput();
        }
    }

    private void TickHealth()
    {
        if (IsDisposed || _controller.IsSwiping)
        {
            return;
        }

        if (!_controller.CheckStreamHealth())
        {
            return;
        }

        if (_controller.ApplyPendingOrientation())
        {
            PhoneOrientationApplied?.Invoke();
        }
    }

    private void TickInput()
    {
        if (IsDisposed || _controller.IsSwiping || !_controller.IsStreaming)
        {
            return;
        }

        try
        {
            var host = FindForm();
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            bool focused = host != null &&
                           InputMapperEngine.IsInputFocused(
                               foreground,
                               OverlayHandle,
                               host.Handle,
                               _normalPointerDown);

            Rectangle screenClip = GetVisibleVideoScreenRect();
            Point lockCenter = screenClip.IsEmpty
                ? Point.Empty
                : new Point(screenClip.Left + screenClip.Width / 2, screenClip.Top + screenClip.Height / 2);

            Point rawDelta = _rawInput.ConsumeDelta();
            int wheelSteps = _rawInput.ConsumeWheelSteps();

            Point mouseDelta = Point.Empty;
            if (_controller.Mode == WorkbenchMode.Play && _cursorLocked && !screenClip.IsEmpty)
            {
                if (_rawInput.HasRelativeSamples)
                {
                    mouseDelta = rawDelta;
                }
                else
                {
                    var pos = Cursor.Position;
                    mouseDelta = new Point(pos.X - lockCenter.X, pos.Y - lockCenter.Y);
                }
            }

            var output = _controller.InputEngine.Step(
                isPlayMode: _controller.Mode == WorkbenchMode.Play,
                isFocused: focused,
                isNormalPointerDragging: _normalPointerDown,
                lockMouse: _editorPanel.LockMouseChecked,
                mouseDelta: mouseDelta,
                screen: _controller.PhoneScreenSize,
                profile: _controller.ActiveProfile,
                isKeyDown: NativeMethods.IsKeyDown,
                wheelSteps: wheelSteps);

            if (output.Commands.Count > 0)
            {
                _controller.DispatchCommands(output.Commands);
            }

            if (output.RequestedToggleKeyHints == true)
            {
                TriggerF12HotkeyToggle();
            }

            if (output.RequestedLockMouse.HasValue)
            {
                _editorPanel.LockMouseChecked = output.RequestedLockMouse.Value;
            }

            bool nowFreeCursor = _controller.InputEngine.IsFreeCursorActive;
            if (nowFreeCursor != _lastObservedFreeCursor)
            {
                _lastObservedFreeCursor = nowFreeCursor;
                _overlay?.RefreshOverlayVisual();
            }

            if (output.RequestedMode.HasValue)
            {
                if (NativeMethods.IsKeyDown(Keys.F8))
                {
                    TriggerF8HotkeyToggle();
                }
                else
                {
                    _controller.TrySetMode(output.RequestedMode.Value, NativeMethods.IsKeyDown);
                    _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown, _controller.ActiveProfile.FreeCursorKey);
                }

                return;
            }

            if (output.LockCursor && !screenClip.IsEmpty)
            {
                var tightBox = new Rectangle(lockCenter.X - 2, lockCenter.Y - 2, 4, 4);
                SetCursorLock(true, tightBox);
                if (output.RecenterCursor && !_rawInput.HasRelativeSamples)
                {
                    Cursor.Position = lockCenter;
                }
            }
            else
            {
                SetCursorLock(false, Rectangle.Empty);
            }
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            UiAsyncHelper.RunSafe(this, () => _controller.HandleDisconnectAsync(e.Message));
        }
    }

    public void ForceReleaseOnDeactivate()
    {
        SetCursorLock(false, Rectangle.Empty);
        _rawInput.ResetAccumulators();
        if (_controller.Mode == WorkbenchMode.Play)
        {
            _controller.ExitPlayModeIfActive();
        }
        else if (_normalPointerDown)
        {
            ResetLocalPointerState();
            _controller.ReleaseAllInputs();
        }
    }

    private void RunPointerAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            UiAsyncHelper.RunSafe(this, () => _controller.HandleDisconnectAsync(e.Message));
        }
    }

    private void AddBindingAt(Point? canvasLocation, TouchBindingKind kind)
    {
        _controller.ExitPlayModeIfActive();
        var profile = _controller.ActiveProfile;
        if (profile.Bindings.Count >= GameProfile.MaxBindings)
        {
            _statusLabel.Text = $"最多支持 {GameProfile.MaxBindings} 个键位。";
            return;
        }

        float normX = 0.50f;
        float normY = 0.50f;
        if (canvasLocation.HasValue)
        {
            var normalized = ViewportMath.CanvasToNormalized(
                canvasLocation.Value,
                _canvas.ClientRectangle,
                _controller.GetImageRect(_canvas.ClientSize));
            if (normalized.HasValue)
            {
                normX = normalized.Value.X;
                normY = normalized.Value.Y;
            }
        }
        else
        {
            // Stagger newly added center markers so multiple '+' clicks never stack invisibly on top of each other
            for (int attempt = 0; attempt < 16; attempt++)
            {
                float candidateX = attempt == 0 ? 0.50f : Math.Clamp(0.42f + (attempt % 4) * 0.06f, 0.15f, 0.85f);
                float candidateY = attempt == 0 ? 0.50f : Math.Clamp(0.38f + (attempt / 4) * 0.08f, 0.15f, 0.85f);
                bool occupied = profile.Bindings.Any(b =>
                    Math.Abs(b.X - candidateX) < 0.035f && Math.Abs(b.Y - candidateY) < 0.035f);
                if (!occupied)
                {
                    normX = candidateX;
                    normY = candidateY;
                    break;
                }
            }
        }

        string baseName = kind switch
        {
            TouchBindingKind.TurboTap => "连点 ",
            TouchBindingKind.Swipe => "划屏 ",
            TouchBindingKind.FreeLook => "小眼睛",
            TouchBindingKind.FollowAimTap => "压枪开火",
            _ => "按键 "
        };
        string title = kind is TouchBindingKind.FreeLook or TouchBindingKind.FollowAimTap
            ? baseName
            : baseName + (profile.Bindings.Count + 1);

        profile.Bindings.Add(new TouchBinding
        {
            Name = title,
            Key = profile.PickAvailableKey(),
            Kind = kind,
            X = normX,
            Y = normY,
            EndX = Math.Clamp(normX + 0.12f, 0.02f, 0.98f),
            EndY = Math.Clamp(normY - 0.12f, 0.02f, 0.98f),
            SwipeDurationMs = 110,
            TurboCps = 12,
            FreeLookSensitivity = 1.0f
        });
        ScheduleProfileAutoSave();

        SelectTarget(MappingTargetKind.Touch, profile.Bindings.Count - 1);
        _recordingKey = true;
        _editorPanel.ShowRecordingPrompt();
        _statusLabel.Text = $"已新增「{title}」· 请直接按键盘/鼠标键完成绑定，或点击右侧名称框修改名称";
    }

    private void BindSelectedTouchKey(Keys key)
    {
        if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count)
        {
            return;
        }

        var binding = _controller.ActiveProfile.Bindings[_selectedBindingIndex];
        var oldKey = binding.Key;
        binding.Key = key;
        try
        {
            _controller.ActiveProfile.Validate();
            ScheduleProfileAutoSave();
            _controller.ExitPlayModeIfActive();
            _statusLabel.Text = $"已将「{binding.Name}」绑定为 {GameProfile.FormatKeyLabel(key)}";
        }
        catch (IOException e)
        {
            binding.Key = oldKey;
            _statusLabel.Text = e.Message;
        }

        SyncEditorPanels();
        InvalidateOverlays();
    }

    private void SelectTarget(MappingTargetKind target, int bindingIndex = -1)
    {
        _recordingKey = false;
        _selectedTarget = target;
        _selectedBindingIndex = target == MappingTargetKind.Touch ? bindingIndex : -1;
        SyncEditorPanels();
        InvalidateOverlays();
    }

    private void ThrottleDragPositionSync(float x, float y, float? endX = null, float? endY = null)
    {
        long now = Environment.TickCount64;
        if (now - _lastDragInspectorSyncMs >= 50)
        {
            _lastDragInspectorSyncMs = now;
            _editorPanel.SyncPositionOnly(x, y, endX, endY);
        }
    }

    private void PlaceSelectedMarkerAt(Point canvasLocation, bool duringDrag = false)
    {
        var normalized = ViewportMath.CanvasToNormalized(
            canvasLocation,
            _canvas.ClientRectangle,
            _controller.GetImageRect(_canvas.ClientSize));
        if (!normalized.HasValue)
        {
            return;
        }

        if (_selectedTarget == MappingTargetKind.Touch &&
            _selectedBindingIndex >= 0 &&
            _selectedBindingIndex < _controller.ActiveProfile.Bindings.Count &&
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].Kind == TouchBindingKind.Swipe)
        {
            var b = _controller.ActiveProfile.Bindings[_selectedBindingIndex];
            b.X = normalized.Value.X;
            b.Y = normalized.Value.Y;
            b.EndX = Math.Clamp(b.X + _swipeDragOffsetX, 0f, 1f);
            b.EndY = Math.Clamp(b.Y + _swipeDragOffsetY, 0f, 1f);
            if (duringDrag)
            {
                ThrottleDragPositionSync(b.X, b.Y, b.EndX, b.EndY);
            }
            else
            {
                SyncEditorPanels();
            }
        }
        else
        {
            ApplyNormalizedPosition(normalized.Value.X, normalized.Value.Y);
            if (duringDrag)
            {
                ThrottleDragPositionSync(normalized.Value.X, normalized.Value.Y);
            }
            else
            {
                SyncEditorPanels();
            }
        }

        InvalidateOverlays();
    }

    private void ApplyNormalizedPosition(float x, float y)
    {
        var profile = _controller.ActiveProfile;
        if (_selectedTarget == MappingTargetKind.Wheel)
        {
            profile.WheelX = x;
            profile.WheelY = y;
        }
        else if (_selectedTarget == MappingTargetKind.Aim)
        {
            profile.AimX = x;
            profile.AimY = y;
        }
        else if (_selectedBindingIndex >= 0 && _selectedBindingIndex < profile.Bindings.Count)
        {
            profile.Bindings[_selectedBindingIndex].X = x;
            profile.Bindings[_selectedBindingIndex].Y = y;
        }
    }

    private void SyncEditorPanels()
    {
        _editorPanel.Sync(_controller.ActiveProfile, _controller.ActiveDescriptor.DisplayName, _selectedTarget, _selectedBindingIndex);
    }

    private sealed record DeviceComboItem(AdbDeviceEntry? Entry, string Label)
    {
        public override string ToString() => Label;
    }

    private void RefreshDeviceCombo()
    {
        _syncingDevices = true;
        try
        {
            _deviceBox.Items.Clear();
            if (_controller.IsPreviewMode && _controller.DiscoveredDevices.Count == 0)
            {
                _deviceBox.Items.Add(new DeviceComboItem(null, "预览手机 (USB)"));
                _deviceBox.SelectedIndex = 0;
                return;
            }

            var devices = _controller.DiscoveredDevices;
            if (devices.Count == 0)
            {
                _deviceBox.Items.Add(new DeviceComboItem(null, "未检测到手机 · 点扫描"));
                _deviceBox.SelectedIndex = 0;
                return;
            }

            bool showShortSerial = devices.Count > 1;
            int selectedIdx = 0;
            string? targetSerial = !string.IsNullOrWhiteSpace(_controller.ConnectedSerial)
                ? _controller.ConnectedSerial
                : _controller.PreferredSerial;

            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                _deviceBox.Items.Add(new DeviceComboItem(d, d.FormatSelectorText(showShortSerial)));
                if (!string.IsNullOrWhiteSpace(targetSerial) &&
                    string.Equals(d.Serial, targetSerial, StringComparison.Ordinal))
                {
                    selectedIdx = i;
                }
            }

            _deviceBox.SelectedIndex = selectedIdx;
        }
        finally
        {
            _syncingDevices = false;
        }
    }

    private void RefreshProfileCombo()
    {
        _syncingProfiles = true;
        try
        {
            _profileBox.Items.Clear();
            foreach (var item in _controller.Profiles)
            {
                _profileBox.Items.Add(item);
            }

            int idx = _controller.Profiles.FindIndex(p => p.Id == _controller.ActiveDescriptor.Id);
            _profileBox.SelectedIndex = idx >= 0 ? idx : 0;
            UpdateProfileActionButtons();
        }
        finally
        {
            _syncingProfiles = false;
        }
    }

    private void UpdateProfileActionButtons()
    {
        _deleteProfileMenuItem.Enabled = !_controller.IsActiveProfileBuiltIn;
    }

    private void InvalidateOverlays()
    {
        _canvas.Invalidate();
        _overlay?.RefreshOverlayVisual();
    }

    private void PaintStaticOverlay(PaintEventArgs e)
    {
        if (_controller.IsStreaming)
        {
            return;
        }

        var rect = _controller.GetImageRect(_canvas.ClientSize);
        if (_controller.Mode == WorkbenchMode.Edit)
        {
            MappingOverlayRenderer.Draw(
                e.Graphics,
                rect,
                _controller.ActiveProfile,
                _selectedTarget,
                _selectedBindingIndex,
                DeviceDpi);
        }
        else if (_controller.Mode == WorkbenchMode.Play && _controller.Settings.ShowKeyHintsInPlay)
        {
            MappingOverlayRenderer.DrawPlayHud(
                e.Graphics,
                rect,
                _controller.ActiveProfile,
                _controller.Settings.KeyHintOpacityPercent,
                _controller.InputEngine.IsFreeCursorActive,
                DeviceDpi);
        }
    }

    private Point? MapCanvasToPhone(Point canvasPoint) =>
        ViewportMath.CanvasToPhone(
            canvasPoint,
            _canvas.ClientRectangle,
            _controller.GetImageRect(_canvas.ClientSize),
            _controller.PhoneScreenSize);

    private Point CanvasCenter() => new(_canvas.Width / 2, _canvas.Height / 2);

    private Rectangle GetVisibleVideoScreenRect()
    {
        var visibleCanvas = Rectangle.Intersect(_controller.GetImageRect(_canvas.ClientSize), _canvas.ClientRectangle);
        return visibleCanvas.IsEmpty ? Rectangle.Empty : _canvas.RectangleToScreen(visibleCanvas);
    }

    private void SetCursorLock(bool locked, Rectangle clipBox)
    {
        if (locked && !clipBox.IsEmpty)
        {
            if (!_cursorLocked)
            {
                Cursor.Position = new Point(clipBox.Left + clipBox.Width / 2, clipBox.Top + clipBox.Height / 2);
                Cursor.Hide();
                _cursorLocked = true;
            }

            if (_lastClipBox != clipBox)
            {
                var nativeRect = new NativeMethods.NativeRect(clipBox);
                NativeMethods.ClipCursor(ref nativeRect);
                _lastClipBox = clipBox;
            }
        }
        else if (_cursorLocked)
        {
            NativeMethods.ClipCursor(IntPtr.Zero);
            Cursor.Clip = Rectangle.Empty;
            Cursor.Show();
            _cursorLocked = false;
            _lastClipBox = Rectangle.Empty;
        }
    }

    private void ResetLocalPointerState()
    {
        _normalPointerDown = false;
        _panning = false;
        _panMoved = false;
        _draggingMarker = false;
        _resizingWheel = false;
        _draggingSwipeEnd = false;
        _canvas.Capture = false;
        if (_overlay != null && !_overlay.IsDisposed)
        {
            _overlay.Capture = false;
        }

        SetCursorLock(false, Rectangle.Empty);
    }

    private async Task SetPhysicalScreenUiAsync(bool on)
    {
        try
        {
            await _controller.SetPhysicalScreenAsync(on);
        }
        catch (Exception e)
        {
            _physicalScreenLabel.Text = "物理屏幕：读取或控制失败";
            _statusLabel.Text = e.Message;
        }
    }

    private ModernButton CreateAsyncButton(string text, Func<Task> action)
    {
        var button = ModernButton.Create(text, compact: true);
        button.StyleKind = ButtonStyleKind.Subtle;
        button.Click += (_, _) => UiAsyncHelper.RunSafe(this, action, e => _statusLabel.Text = e.Message);
        return button;
    }

    private static Label CreatePillSeparator() => new()
    {
        Text = "|",
        AutoSize = true,
        ForeColor = ThemePalette.Border,
        BackColor = ThemePalette.Surface,
        Margin = new Padding(2, 4, 5, 0)
    };

    private static Bitmap CreatePreviewBitmap(int width, int height, string text)
    {
        int w = Math.Max(64, width);
        int h = Math.Max(64, height);
        var image = new Bitmap(w, h);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var full = new RectangleF(0, 0, w, h);
        using (var bg = new LinearGradientBrush(
                   full,
                   Color.FromArgb(16, 22, 34),
                   Color.FromArgb(10, 13, 20),
                   LinearGradientMode.ForwardDiagonal))
        {
            g.FillRectangle(bg, full);
        }

        // Subtle studio telemetry grid lines
        using (var gridPen = new Pen(Color.FromArgb(18, 96, 165, 250), 1f))
        {
            int step = Math.Max(48, Math.Min(w, h) / 10);
            for (int x = step; x < w; x += step) g.DrawLine(gridPen, x, 0, x, h);
            for (int y = step; y < h; y += step) g.DrawLine(gridPen, 0, y, w, y);
        }

        // Soft ambient radial glow in center
        float glowR = Math.Min(w, h) * 0.36f;
        using (var glowPath = new GraphicsPath())
        {
            glowPath.AddEllipse(w / 2f - glowR, h / 2f - glowR, glowR * 2f, glowR * 2f);
            using var pgb = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(34, 59, 130, 246),
                SurroundColors = [Color.FromArgb(0, 59, 130, 246)]
            };
            g.FillPath(pgb, glowPath);
        }

        float emblemSz = Math.Clamp(Math.Min(w, h) * 0.085f, 44f, 88f);
        BrandVisuals.DrawEmblem(g, new RectangleF((w - emblemSz) / 2f, h * 0.36f - emblemSz / 2f, emblemSz, emblemSz));

        using var titleFont = new Font("Microsoft YaHei UI", Math.Clamp(Math.Min(w, h) * 0.024f, 15f, 26f), FontStyle.Bold);
        using var subFont = new Font("Microsoft YaHei UI", Math.Clamp(Math.Min(w, h) * 0.015f, 10f, 16f));
        using var titleBrush = new SolidBrush(Color.FromArgb(230, 244, 247, 252));
        using var subBrush = new SolidBrush(Color.FromArgb(165, 148, 163, 184));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.DrawString(text, titleFont, titleBrush, new RectangleF(0, h * 0.48f, w, h * 0.08f), format);
        g.DrawString($"{w}×{h} · DWM 硬件零拷贝合成 · RAW 15ms 音频 · RawInput 1:1 转向", subFont, subBrush, new RectangleF(0, h * 0.56f, w, h * 0.06f), format);
        return image;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inputTimer.Stop();
            _inputTimer.Dispose();
            _healthTimer.Stop();
            _healthTimer.Dispose();
            _autoSaveTimer.Stop();
            _autoSaveTimer.Dispose();
            _hotPlugWatchTimer.Stop();
            _hotPlugWatchTimer.Dispose();
            _controller.AutoSaveIfDirty();
            ResetLocalPointerState();
            _rawInput.Dispose();
            if (_overlay != null)
            {
                _overlay.ClearAndHideImmediately();
                _overlay.Close();
                _overlay.Dispose();
                _overlay = null;
            }

            _liveVideo?.Dispose();
            _canvas.StaticImage?.Dispose();
            _canvas.StaticImage = null;
            _profileMenu.Dispose();
            _qualityMenu.Dispose();
            _viewHint.Dispose();
        }

        base.Dispose(disposing);
    }
}
