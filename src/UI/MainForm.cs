using System.ComponentModel;
using System.Diagnostics;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.UI.DeviceTools;
using PhoneNotify.UI.Dialogs;
using PhoneNotify.UI.Messages;
using PhoneNotify.UI.Theme;
using PhoneNotify.UI.Windowing;
using PhoneNotify.UI.Workbench;

namespace PhoneNotify.UI;

/// <summary>
/// Reusable dark-themed modeless secondary window hosting auxiliary tools (SMS/Notifications or Device & /sdcard Manager)
/// so the primary Phone Emulator window stays continuously visible without page-switching interruptions.
/// </summary>
internal sealed class SecondaryFeatureForm : Form
{
    private readonly WindowDragController _windowDrag;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowDestroy { get; set; }

    public SecondaryFeatureForm(string title, Control content, Size logicalClientSize, Size minSize)
    {
        _windowDrag = new WindowDragController(this);

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = Typography.Body;
        Icon = BrandVisuals.AppIcon;
        Text = title;
        ClientSize = new Size(ScaleDpi(logicalClientSize.Width), ScaleDpi(logicalClientSize.Height));
        MinimumSize = minSize;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        KeyPreview = true;

        var root = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        content.Dock = DockStyle.Fill;
        content.Visible = true;
        root.Controls.Add(content);
        Controls.Add(root);

        FormClosing += (_, e) =>
        {
            if (!AllowDestroy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        };

        ThemeApplier.Apply(this);
    }

    protected override void WndProc(ref Message m)
    {
        if (_windowDrag.HandleMessage(ref m))
        {
            return;
        }

        base.WndProc(ref m);
    }
}

/// <summary>
/// Dedicated Phone Emulator Main Window.
/// Launches directly into the real-time Phone Emulator while providing one-click pop-out sub-windows
/// for SMS/Notification Sync and Device Telemetry & /sdcard File Management.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly AppPaths _paths;
    private readonly DeviceMonitorService _monitor;
    private readonly WorkbenchView _workbench;
    private readonly AdbDoctorService? _adbDoctor;
    private readonly AppUpdateService _appUpdater;
    private readonly bool _previewMode;
    private UpdateCheckResult? _cachedUpdateCheck;

    private readonly Panel _shell;
    private readonly TableLayoutPanel _topNavBar;
    private readonly Panel _messagesPage;
    private readonly MessageBrowserView _messageBrowser = new();
    private readonly DeviceToolsView _deviceToolsPage;
    private readonly SecondaryFeatureForm _messagesWindow;
    private readonly SecondaryFeatureForm _deviceToolsWindow;

    private readonly ModernButton _inboxPopupButton;
    private readonly ModernButton _toolsPopupButton;
    private readonly ModernButton _updateButton;
    private readonly StatusPillBadge _topStatusPill = new()
    {
        BackColor = ThemePalette.Sidebar,
        Margin = new Padding(0, 3, 5, 0)
    };

    private readonly Label _statusLabel = new()
    {
        Dock = DockStyle.Top,
        Height = 26,
        AutoEllipsis = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.Muted,
        Padding = new Padding(2, 2, 0, 2),
        Text = "正在连接 USB 手机…"
    };
    private readonly RoundedPanel _recoveryBanner = new()
    {
        Dock = DockStyle.Top,
        FillColor = ThemePalette.WarningSurface,
        BorderColor = ThemePalette.WarningBorder,
        CornerRadius = 7f,
        Height = 32,
        Padding = new Padding(10, 0, 10, 0),
        Margin = new Padding(0, 0, 0, 6),
        Visible = false
    };
    private readonly Label _recoveryNotice = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.Warning,
        BackColor = ThemePalette.WarningSurface,
        TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly Label _screenDot = new()
    {
        AutoSize = true,
        Text = "●",
        Font = Typography.Caption,
        ForeColor = ThemePalette.Muted,
        BackColor = ThemePalette.Surface,
        Margin = new Padding(0, 6, 4, 0)
    };
    private readonly Label _screenStateLabel = new()
    {
        AutoSize = true,
        Text = "物理屏幕：等待设备",
        ForeColor = ThemePalette.TextSecondary,
        BackColor = ThemePalette.Surface,
        Margin = new Padding(0, 4, 10, 0)
    };
    private readonly ModernCheckBox _autoScreenOffCheck = new()
    {
        Checked = true,
        Text = "自动关屏",
        BackColor = ThemePalette.Surface,
        Margin = new Padding(6, 4, 0, 0)
    };
    private readonly ModernButton _panelOffButton = ModernButton.Create("关屏", compact: true);
    private readonly ModernButton _panelOnButton = ModernButton.Create("亮屏", compact: true);

    private readonly NotifyIcon _trayIcon = new()
    {
        Icon = BrandVisuals.AppIcon,
        Text = "BluePhoneNotify · 手机模拟器与消息同步",
        Visible = false
    };
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly WindowDragController _windowDrag;
    private RegisteredWaitHandle? _wakeRegistration;

    private bool _fullScreen;
    private FormBorderStyle _savedBorderStyle = FormBorderStyle.Sizable;
    private FormWindowState _savedWindowState = FormWindowState.Normal;
    private Rectangle _savedBounds;
    private int _appliedEditWidthDelta;
    private bool _forceExitConfirmed;
    private bool _finishingExit;
    private bool _exitReady;

    public bool IsFullScreen => _fullScreen;
    internal WindowDragController WindowDrag => _windowDrag;
    internal WorkbenchView Workbench => _workbench;
    internal SecondaryFeatureForm MessagesWindow => _messagesWindow;
    internal SecondaryFeatureForm DeviceToolsWindow => _deviceToolsWindow;
    internal string StatusText => _statusLabel.Text;
    internal string ScreenStateText => _screenStateLabel.Text;
    internal string RecoveryNoticeText => _recoveryNotice.Text;
    internal bool AutoScreenOffChecked => _autoScreenOffCheck.Checked;
    internal bool PanelButtonsEnabled => _panelOffButton.Enabled && _panelOnButton.Enabled;

    public MainForm(
        AppPaths paths,
        DeviceMonitorService monitor,
        DeviceToolsService toolsService,
        Func<WorkbenchView> workbenchFactory,
        EventWaitHandle? showWindowEvent = null,
        bool previewMode = false,
        AdbDoctorService? adbDoctor = null,
        AppUpdateService? appUpdater = null)
    {
        _paths = paths;
        _monitor = monitor;
        _previewMode = previewMode;
        _adbDoctor = adbDoctor;
        _appUpdater = appUpdater ?? new AppUpdateService();

        _windowDrag = new WindowDragController(this);
        _workbench = workbenchFactory();
        ConfigureWorkbenchScreenDelegates(_workbench);

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = Typography.Body;
        Icon = BrandVisuals.AppIcon;
        Text = "BluePhoneNotify · 手机模拟器";
        ClientSize = new Size(ScaleDpi(1180), ScaleDpi(760));
        MinimumSize = new Size(850, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        KeyPreview = true;
        TopMost = _workbench.Controller.Settings.AlwaysOnTop;

        // Build pop-out sub-windows for Messages Sync and Device Tools
        _messagesPage = BuildMessagesPage(ScaleDpi);
        _messagesWindow = new SecondaryFeatureForm(
            "PhoneNotify · 消息同步",
            _messagesPage,
            new Size(920, 650),
            new Size(680, 480));
        _messagesWindow.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.F)
            {
                _messageBrowser.FocusSearch();
                e.SuppressKeyPress = true;
            }
        };

        _deviceToolsPage = new DeviceToolsView(toolsService, previewMode);
        _deviceToolsWindow = new SecondaryFeatureForm(
            "PhoneNotify · 设备与文件",
            _deviceToolsPage,
            new Size(940, 680),
            new Size(700, 500));

        // Single root panel so offscreen DrawToBitmap(Controls[0]) captures both TopNavBar and Emulator Workbench
        _shell = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        Controls.Add(_shell);

        // Top Bar: Brand + Sub-Window Pop-out Triggers [✉ 消息同步 ↗] [⚙ 设备与文件 ↗] + Right Screen Status & Tray Hide
        _topNavBar = new TableLayoutPanel
        {
            Name = "TopNavigationBar",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = ThemePalette.Sidebar,
            Padding = new Padding(ScaleDpi(7), ScaleDpi(5), ScaleDpi(7), ScaleDpi(6)),
            Margin = Padding.Empty
        };
        _topNavBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _topNavBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topNavBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _topNavBar.Paint += (_, e) =>
        {
            using var pen = new Pen(ThemePalette.Divider, 1f);
            e.Graphics.DrawLine(pen, 0, _topNavBar.Height - 1, _topNavBar.Width, _topNavBar.Height - 1);
        };

        var leftNavFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = ThemePalette.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        var brandEmblem = new Panel
        {
            Size = new Size(ScaleDpi(20), ScaleDpi(20)),
            BackColor = ThemePalette.Sidebar,
            Margin = new Padding(ScaleDpi(1), ScaleDpi(4), ScaleDpi(5), 0)
        };
        brandEmblem.Paint += (_, e) => BrandVisuals.DrawEmblem(e.Graphics, new RectangleF(1f, 1f, brandEmblem.Width - 2f, brandEmblem.Height - 2f));

        var brand = new Label
        {
            Text = "PhoneNotify",
            AutoSize = true,
            Font = Typography.BodyBold,
            ForeColor = ThemePalette.Text,
            BackColor = ThemePalette.Sidebar,
            Margin = new Padding(0, ScaleDpi(5), ScaleDpi(5), ScaleDpi(2))
        };

        _inboxPopupButton = ModernButton.Create("✉ 消息同步 ↗", compact: true);
        _toolsPopupButton = ModernButton.Create("⚙ 设备与文件 ↗", compact: true);
        _inboxPopupButton.Padding = new Padding(ScaleDpi(7), ScaleDpi(4), ScaleDpi(7), ScaleDpi(4));
        _inboxPopupButton.Margin = new Padding(0, 0, ScaleDpi(3), 0);
        _toolsPopupButton.Padding = new Padding(ScaleDpi(7), ScaleDpi(4), ScaleDpi(7), ScaleDpi(4));
        _toolsPopupButton.Margin = Padding.Empty;
        leftNavFlow.Controls.AddRange([brandEmblem, brand, _inboxPopupButton, _toolsPopupButton]);

        var rightNavFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = ThemePalette.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        _topStatusPill.Margin = new Padding(0, 3, ScaleDpi(3), 0);
        _topStatusPill.SetBadge("待连接", ThemePalette.Muted);

        _updateButton = ModernButton.Create("更新", compact: true);
        _updateButton.StyleKind = ButtonStyleKind.Subtle;
        _updateButton.BackColor = ThemePalette.Sidebar;
        _updateButton.Padding = new Padding(ScaleDpi(6), ScaleDpi(4), ScaleDpi(6), ScaleDpi(4));
        _updateButton.Margin = new Padding(0, 0, ScaleDpi(2), 0);
        _updateButton.Click += (_, _) => OpenAppUpdateDialog();

        var trayHideBtn = ModernButton.Create("托盘", compact: true);
        trayHideBtn.StyleKind = ButtonStyleKind.Subtle;
        trayHideBtn.BackColor = ThemePalette.Sidebar;
        trayHideBtn.Padding = new Padding(ScaleDpi(6), ScaleDpi(4), ScaleDpi(6), ScaleDpi(4));
        trayHideBtn.Margin = Padding.Empty;
        trayHideBtn.Click += (_, _) => HideToTray();

        var topTip = new ToolTip();
        topTip.SetToolTip(_updateButton, "检查 GitHub Release 新版本并一键原地覆盖更新");
        topTip.SetToolTip(trayHideBtn, "最小化隐藏到右下角系统托盘");

        rightNavFlow.Controls.AddRange([_topStatusPill, _updateButton, trayHideBtn]);

        _topNavBar.Controls.Add(leftNavFlow, 0, 0);
        _topNavBar.Controls.Add(rightNavFlow, 1, 0);

        _workbench.Dock = DockStyle.Fill;
        _workbench.Visible = true;

        // Reverse DockStyle insertion on _shell
        _shell.Controls.Add(_workbench);
        _shell.Controls.Add(_topNavBar);

        // Pop-out sub-window triggers
        _inboxPopupButton.Click += (_, _) => OpenMessagesWindow(showWindow: true);
        _toolsPopupButton.Click += (_, _) => OpenDeviceToolsWindow(showWindow: true);

        _messagesWindow.VisibleChanged += (_, _) =>
        {
            _inboxPopupButton.Selected = _messagesWindow.Visible;
            _inboxPopupButton.Invalidate();
        };
        _deviceToolsWindow.VisibleChanged += (_, _) =>
        {
            _toolsPopupButton.Selected = _deviceToolsWindow.Visible;
            _toolsPopupButton.Invalidate();
        };

        WireWorkbenchHostEvents();

        // System Tray Menu
        _trayMenu.Items.Add("显示手机模拟器", null, (_, _) => BringToFrontFromTray());
        _trayMenu.Items.Add("打开消息同步窗口", null, (_, _) => OpenMessagesWindow(showWindow: true));
        _trayMenu.Items.Add("打开设备与文件窗口", null, (_, _) => OpenDeviceToolsWindow(showWindow: true));
        _trayMenu.Items.Add("ADB 配置检测与重置…", null, (_, _) => OpenAdbDoctorDialog());
        _trayMenu.Items.Add("检查版本更新…", null, (_, _) => OpenAppUpdateDialog());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("退出程序", null, (_, _) => Close());
        ThemeApplier.Apply(_trayMenu);
        _trayIcon.ContextMenuStrip = _trayMenu;
        _trayIcon.Visible = !_previewMode;
        _trayIcon.DoubleClick += (_, _) => BringToFrontFromTray();

        if (showWindowEvent != null)
        {
            _wakeRegistration = ThreadPool.RegisterWaitForSingleObject(
                showWindowEvent,
                (_, _) => UiAsyncHelper.MarshalToUi(this, BringToFrontFromTray),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }

        WireMonitorEvents();
        FormClosing += OnMainFormClosing;
        Shown += OnMainFormShown;

        ThemeApplier.Apply(this);
    }

    public void OpenAdbDoctorDialog()
    {
        if (_adbDoctor == null)
        {
            return;
        }

        _workbench.Controller.ExitPlayModeIfActive();
        BringToFrontFromTray();
        using var dialog = new AdbDoctorDialog(
            _adbDoctor,
            _workbench.Controller,
            () =>
            {
                _monitor.NotifyUsbHotPlugEvent();
                _workbench.NotifyUsbHotPlugEvent();
            },
            paused => _monitor.PollingPaused = paused);
        dialog.ShowDialog(this);
    }

    public void OpenAppUpdateDialog()
    {
        _workbench.Controller.ExitPlayModeIfActive();
        BringToFrontFromTray();
        using var dialog = new AppUpdateDialog(
            _appUpdater,
            _cachedUpdateCheck,
            () =>
            {
                _forceExitConfirmed = true;
                Close();
            });
        dialog.ShowDialog(this);
    }

    private void StartBackgroundUpdateProbe()
    {
        UiAsyncHelper.RunSafe(this, async () =>
        {
            await Task.Delay(2500);
            if (IsDisposed || _previewMode)
            {
                return;
            }

            var check = await _appUpdater.CheckForUpdateAsync();
            if (IsDisposed)
            {
                return;
            }

            _cachedUpdateCheck = check;
            if (check.HasNewVersion && check.LatestRelease != null)
            {
                _updateButton.Text = $"⬆ 更新 v{check.LatestRelease.ParsedVersion}";
                _updateButton.StyleKind = ButtonStyleKind.Success;
                _updateButton.Invalidate();
            }
        });
    }

    public SecondaryFeatureForm OpenMessagesWindow(bool showWindow = true)
    {
        if (showWindow)
        {
            _workbench.Controller.ExitPlayModeIfActive();
            _messagesWindow.TopMost = TopMost;
            if (!_messagesWindow.Visible)
            {
                _messagesWindow.Show();
            }

            if (_messagesWindow.WindowState == FormWindowState.Minimized)
            {
                _messagesWindow.WindowState = FormWindowState.Normal;
            }

            _messagesWindow.BringToFront();
            _messagesWindow.Activate();
            _messageBrowser.FocusSearch();
        }

        return _messagesWindow;
    }

    public SecondaryFeatureForm OpenDeviceToolsWindow(bool showWindow = true)
    {
        if (showWindow)
        {
            _workbench.Controller.ExitPlayModeIfActive();
            _deviceToolsWindow.TopMost = TopMost;
            if (!_deviceToolsWindow.Visible)
            {
                _deviceToolsWindow.Show();
            }

            if (_deviceToolsWindow.WindowState == FormWindowState.Minimized)
            {
                _deviceToolsWindow.WindowState = FormWindowState.Normal;
            }

            _deviceToolsWindow.BringToFront();
            _deviceToolsWindow.Activate();
        }

        return _deviceToolsWindow;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_workbench.ProcessHostCmdKey(msg.HWnd, keyData))
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void WireWorkbenchHostEvents()
    {
        _workbench.AlwaysOnTopChanged += topMost =>
        {
            TopMost = topMost;
            if (_messagesWindow.Visible)
            {
                _messagesWindow.TopMost = topMost;
            }

            if (_deviceToolsWindow.Visible)
            {
                _deviceToolsWindow.TopMost = topMost;
            }
        };
        _workbench.ToggleFullScreenRequested += ToggleFullScreen;
        _workbench.SnapAspectRatioRequested += () => SnapToPhoneAspectRatio(userInitiated: true);
        _workbench.EditDrawerToggled += OnEditDrawerToggled;
        _workbench.OpenAdbDoctorRequested += OpenAdbDoctorDialog;
        _workbench.PhoneOrientationApplied += () =>
        {
            if (!_fullScreen && _workbench.Controller.Settings.AutoSnapAspectRatio)
            {
                SnapToPhoneAspectRatio(userInitiated: false);
            }
        };
        _workbench.Controller.ModeChanged += _ =>
        {
            UpdateWindowTitle();
            RefreshTopStatusPill();
        };
        _workbench.Controller.VideoAttached += () => UiAsyncHelper.MarshalToUi(this, () =>
        {
            RefreshTopStatusPill();
            if (!_fullScreen && _workbench.Controller.Settings.AutoSnapAspectRatio)
            {
                SnapToPhoneAspectRatio(userInitiated: false);
            }
        });
        _workbench.Controller.SessionStopped += () => UiAsyncHelper.MarshalToUi(this, RefreshTopStatusPill);
        _workbench.Controller.DevicesChanged += () => UiAsyncHelper.MarshalToUi(this, RefreshTopStatusPill);
        _workbench.Controller.PreferredSerialChanged += serial => _monitor.PreferredSerial = serial;

        HandleCreated += (_, _) => _workbench.RawInput.Register(Handle);
        Move += (_, _) => _workbench.QueueFitLive();
        Resize += (_, _) => _workbench.QueueFitLive();
        ResizeBegin += (_, _) => _workbench.BeginWindowChange();
        ResizeEnd += (_, _) => _workbench.EndWindowChange();
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
            {
                _workbench.SuspendPage();
            }
            else
            {
                _workbench.FitLiveVideo();
            }
        };

        KeyDown += (_, e) => _workbench.HandleKeyDown(e);
        KeyPress += (_, e) => _workbench.HandleKeyPress(e);
    }

    private void OnEditDrawerToggled(bool opening, int drawerWidth)
    {
        if (_fullScreen || WindowState != FormWindowState.Normal)
        {
            _appliedEditWidthDelta = 0;
            return;
        }

        if (opening)
        {
            if (!Visible)
            {
                _appliedEditWidthDelta = drawerWidth;
                Width += drawerWidth;
            }
            else
            {
                var workArea = Screen.FromControl(this).WorkingArea;
                int targetWidth = Math.Min(workArea.Width, Width + drawerWidth);
                int delta = Math.Max(0, targetWidth - Width);
                int newLeft = Left;
                if (Left >= workArea.Left && Left + targetWidth > workArea.Right)
                {
                    newLeft = Math.Max(workArea.Left, workArea.Right - targetWidth);
                }

                _appliedEditWidthDelta = delta;
                Bounds = new Rectangle(newLeft, Top, targetWidth, Height);
            }
        }
        else if (_appliedEditWidthDelta > 0)
        {
            int shrink = _appliedEditWidthDelta;
            _appliedEditWidthDelta = 0;
            Width = Math.Max(MinimumSize.Width, Width - shrink);
        }
        else
        {
            _appliedEditWidthDelta = 0;
        }
    }

    public void ToggleFullScreen()
    {
        _workbench.BeginWindowChange();

        if (!_fullScreen)
        {
            if (_workbench.Controller.Mode == WorkbenchMode.Edit)
            {
                _workbench.Controller.TrySetMode(WorkbenchMode.Browse, _ => false);
            }

            _savedBorderStyle = FormBorderStyle;
            _savedWindowState = WindowState;
            _savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;

            _fullScreen = true;
            _topNavBar.Visible = false;
            _workbench.SetImmersiveChromeHidden(true);
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            _fullScreen = false;
            FormBorderStyle = _savedBorderStyle;
            _topNavBar.Visible = true;
            _workbench.SetImmersiveChromeHidden(false);
            if (_savedBounds.Width > 0 && _savedBounds.Height > 0)
            {
                Bounds = _savedBounds;
            }

            WindowState = _savedWindowState;
        }

        _workbench.FitLiveVideo();
    }

    public void SnapToPhoneAspectRatio(bool userInitiated)
    {
        var phone = _workbench.Controller.PhoneScreenSize;
        if (phone.Width <= 0 ||
            phone.Height <= 0 ||
            _fullScreen ||
            WindowState == FormWindowState.Maximized)
        {
            return;
        }

        if (_workbench.Controller.Mode == WorkbenchMode.Edit && !userInitiated)
        {
            return;
        }

        PerformLayout();
        _workbench.PerformLayout();

        var canvasSize = _workbench.CanvasControl.ClientSize;
        int chromeW = Math.Max(40, Width - canvasSize.Width);
        int chromeH = Math.Max(80, Height - canvasSize.Height);

        var workArea = Screen.FromControl(this).WorkingArea;
        int maxCanvasW = Math.Max(280, workArea.Width - chromeW - 24);
        int maxCanvasH = Math.Max(320, workArea.Height - chromeH - 24);

        bool landscape = phone.Width >= phone.Height;
        double ratio = (double)phone.Width / phone.Height;

        int targetCanvasW;
        int targetCanvasH;
        if (landscape)
        {
            targetCanvasW = Math.Min(maxCanvasW, Math.Max(760, (int)(workArea.Width * 0.68)));
            targetCanvasH = (int)Math.Round(targetCanvasW / ratio);
            if (targetCanvasH > maxCanvasH)
            {
                targetCanvasH = maxCanvasH;
                targetCanvasW = (int)Math.Round(targetCanvasH * ratio);
            }
        }
        else
        {
            targetCanvasH = Math.Min(maxCanvasH, Math.Max(560, (int)(workArea.Height * 0.76)));
            targetCanvasW = (int)Math.Round(targetCanvasH * ratio);
            if (targetCanvasW > maxCanvasW)
            {
                targetCanvasW = maxCanvasW;
                targetCanvasH = (int)Math.Round(targetCanvasW / ratio);
            }
        }

        int newWidth = Math.Max(MinimumSize.Width, targetCanvasW + chromeW);
        int newHeight = Math.Max(MinimumSize.Height, targetCanvasH + chromeH);

        int centerX = Left + Width / 2;
        int centerY = Top + Height / 2;
        int newLeft = Left < -10000
            ? Left
            : Math.Clamp(centerX - newWidth / 2, workArea.Left, Math.Max(workArea.Left, workArea.Right - newWidth));
        int newTop = Top < -10000
            ? Top
            : Math.Clamp(centerY - newHeight / 2, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - newHeight));

        _workbench.Controller.FitViewport();
        Bounds = new Rectangle(newLeft, newTop, newWidth, newHeight);
        _workbench.QueueFitLive();
    }

    public async Task<List<string>> PrepareExitAsync(CancellationToken ct = default)
    {
        _workbench.PrepareImmediateHideForExit();
        try
        {
            await _workbench.ShutdownAsync().WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }

        return await _monitor.StopAndRestoreAsync(ct);
    }

    internal void PreviewWorkbench(bool editing = false)
    {
        _workbench.SetupPreviewFrame(editing);
        UpdateScreenIndicator("物理屏幕：已关闭 · 系统唤醒");
    }

    internal SecondaryFeatureForm PreviewMessages(IEnumerable<PhoneMessage> sample)
    {
        var list = sample.ToList();
        _messageBrowser.UpdateMessages(list);
        UpdateInboxBadge(list.Count);
        _statusLabel.Text = "预览 · USB 测试设备 · 已同步";
        UpdateScreenIndicator("物理屏幕：已关闭 · 系统唤醒");
        return _messagesWindow;
    }

    internal SecondaryFeatureForm PreviewTools()
    {
        _deviceToolsPage.PopulatePreview();
        return _deviceToolsWindow;
    }

    internal SecondaryFeatureForm PreviewRecoveryNotice()
    {
        ShowRecoveryNotice("已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。");
        return _messagesWindow;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WmInput)
        {
            _workbench.RawInput.ProcessMessage(ref m);
        }
        else if (m.Msg == NativeMethods.WmActivate && ((int)m.WParam & 0xFFFF) == NativeMethods.WaInactive)
        {
            // Ignore internal focus transfer to our own owned MappingOverlayForm so Play mode never auto-cancels!
            IntPtr activatedHwnd = m.LParam;
            IntPtr overlayHwnd = _workbench.OverlayHandle;
            bool stillInsideEmulator = activatedHwnd != IntPtr.Zero &&
                                       (activatedHwnd == Handle || (overlayHwnd != IntPtr.Zero && activatedHwnd == overlayHwnd));
            if (!stillInsideEmulator)
            {
                _workbench.ForceReleaseOnDeactivate();
            }
        }
        else if (m.Msg == NativeMethods.WmDeviceChange && !_previewMode)
        {
            // Immediately react when user hot-plugs a USB phone or switches USB mode after opening the app!
            _monitor.NotifyUsbHotPlugEvent();
            _workbench.NotifyUsbHotPlugEvent();
        }

        if (!_fullScreen && _windowDrag.HandleMessage(ref m))
        {
            return;
        }

        base.WndProc(ref m);
        if (m.Msg == NativeMethods.WmWindowPosChanged)
        {
            _workbench.QueueFitLive();
        }
    }

    private Panel BuildMessagesPage(Func<int, int> scale)
    {
        var content = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Background,
            Padding = new Padding(scale(20), scale(14), scale(20), scale(14))
        };

        var headerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(0, 0, 0, scale(8)),
            Margin = Padding.Empty
        };

        headerFlow.Controls.Add(new Label
        {
            Text = "消息同步",
            AutoSize = true,
            Font = Typography.ToolbarTitle,
            Margin = new Padding(0, scale(2), scale(10), scale(4))
        });
        headerFlow.Controls.Add(new Label
        {
            Text = "手机短信与通知实时备份（Data 目录持久化）",
            AutoSize = true,
            Font = Typography.Small,
            ForeColor = ThemePalette.Muted,
            Margin = new Padding(0, scale(8), scale(16), scale(4))
        });

        var syncButton = ModernButton.Create("同步短信", primary: true, compact: true);
        syncButton.Click += (_, _) => _monitor.RequestFullSmsResync();

        var openDirButton = ModernButton.Create("保存目录", compact: true);
        openDirButton.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_paths.DataDirectory);
                Process.Start(new ProcessStartInfo(_paths.DataDirectory) { UseShellExecute = true, Verb = "open" });
            }
            catch (Exception e)
            {
                MessageBox.Show(
                    _messagesWindow.Visible ? _messagesWindow : this,
                    $"保存目录：{_paths.DataDirectory}\r\n{e.Message}",
                    "无法打开保存目录",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };

        var closeSubBtn = ModernButton.Create("收起窗口", compact: true);
        closeSubBtn.Margin = Padding.Empty;
        closeSubBtn.Click += (_, _) => _messagesWindow.Hide();

        headerFlow.Controls.AddRange([syncButton, openDirButton, closeSubBtn]);

        var screenCard = new RoundedFlowPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            WrapContents = true,
            Padding = new Padding(scale(10), scale(6), scale(10), scale(6)),
            Margin = Padding.Empty
        };

        _panelOffButton.Enabled = false;
        _panelOnButton.Enabled = false;
        _panelOffButton.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => SetPanelAsync(on: false));
        _panelOnButton.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => SetPanelAsync(on: true));
        _autoScreenOffCheck.CheckedChanged += (_, _) => _monitor.AutoScreenOffEnabled = _autoScreenOffCheck.Checked;
        _screenStateLabel.TextChanged += (_, _) => _workbench.UpdatePhysicalScreenText(_screenStateLabel.Text);
        screenCard.Controls.AddRange([_screenDot, _screenStateLabel, _panelOffButton, _panelOnButton, _autoScreenOffCheck]);

        var spacer = new Panel { Dock = DockStyle.Top, Height = scale(6), BackColor = ThemePalette.Background };
        _recoveryBanner.Controls.Add(_recoveryNotice);

        content.Controls.Add(_messageBrowser);
        content.Controls.Add(_recoveryBanner);
        content.Controls.Add(_statusLabel);
        content.Controls.Add(spacer);
        content.Controls.Add(screenCard);
        content.Controls.Add(headerFlow);

        return content;
    }

    private void UpdateWindowTitle()
    {
        string releaseHint = _workbench.Controller.ActiveProfile.UsesKey(Keys.Escape) ? "F8 释放" : "F8/Esc 释放";
        Text = _workbench.Controller.Mode switch
        {
            WorkbenchMode.Play => $"BluePhoneNotify · 手机模拟器 [游玩捕获中 · {releaseHint}]",
            WorkbenchMode.Edit => "BluePhoneNotify · 手机模拟器 [键位编辑]",
            _ => "BluePhoneNotify · 手机模拟器"
        };
    }

    private void RefreshTopStatusPill()
    {
        if (_workbench.Controller.Mode == WorkbenchMode.Play)
        {
            _topStatusPill.SetBadge("游玩捕获中", ThemePalette.Success, ThemePalette.SuccessSoft, ThemePalette.Success);
            return;
        }

        if (_workbench.Controller.Mode == WorkbenchMode.Edit)
        {
            _topStatusPill.SetBadge("键位编辑中", ThemePalette.AccentHover, ThemePalette.AccentSoft, ThemePalette.Accent);
            return;
        }

        string text = _screenStateLabel.Text;
        var discovered = _workbench.Controller.DiscoveredDevices;
        if (_workbench.Controller.IsStreaming)
        {
            if (text.Contains("已关闭", StringComparison.Ordinal))
            {
                _topStatusPill.SetBadge("已息屏", ThemePalette.Accent, ThemePalette.AccentSoft, Color.FromArgb(65, 95, 155));
            }
            else
            {
                string? activeName = discovered.FirstOrDefault(d => d.Serial == _workbench.Controller.ConnectedSerial)?.EffectiveName;
                string badge = string.IsNullOrWhiteSpace(activeName) ? "手机已连接" : activeName;
                _topStatusPill.SetBadge(badge, ThemePalette.Success, ThemePalette.Surface, ThemePalette.BorderSubtle);
            }

            return;
        }

        if (discovered.Any(d => d.State == Domain.Parsers.AdbDeviceState.Unauthorized))
        {
            _topStatusPill.SetBadge("待手机授权", ThemePalette.Warning, ThemePalette.WarningSurface, ThemePalette.WarningBorder);
        }
        else if (discovered.Any(d => d.State == Domain.Parsers.AdbDeviceState.Offline))
        {
            _topStatusPill.SetBadge("手机离线", ThemePalette.Warning, ThemePalette.WarningSurface, ThemePalette.WarningBorder);
        }
        else if (text.Contains("亮屏", StringComparison.Ordinal) || discovered.Any(d => d.IsReady))
        {
            _topStatusPill.SetBadge("手机就绪", ThemePalette.Success, ThemePalette.Surface, ThemePalette.BorderSubtle);
        }
        else
        {
            _topStatusPill.SetBadge("待连接", ThemePalette.Muted, ThemePalette.Surface, ThemePalette.BorderSubtle);
        }
    }

    private void UpdateInboxBadge(int totalCount)
    {
        _inboxPopupButton.Text = totalCount > 0 ? $"✉ 消息同步 ({totalCount}) ↗" : "✉ 消息同步 ↗";
        _inboxPopupButton.Invalidate();
    }

    private void WireMonitorEvents()
    {
        _monitor.StatusChanged += text => UiAsyncHelper.MarshalToUi(this, () => _statusLabel.Text = text);
        _monitor.RecoveryNoticeRaised += text => UiAsyncHelper.MarshalToUi(this, () => ShowRecoveryNotice(text));
        _monitor.ScreenStateChanged += state => UiAsyncHelper.MarshalToUi(this, () => ApplyScreenBannerState(state));
        _monitor.MessagesReceived += (messages, isLive) => UiAsyncHelper.MarshalToUi(this, () =>
        {
            _messageBrowser.UpdateMessages(messages);
            UpdateInboxBadge(messages.Count);
            if (isLive && messages.Count > 0 && !_previewMode)
            {
                var latest = messages[^1];
                string title = latest.Title.Length > 0
                    ? latest.Title[..Math.Min(60, latest.Title.Length)]
                    : "手机新消息";
                string body = latest.Body.Length > 0
                    ? latest.Body[..Math.Min(240, latest.Body.Length)]
                    : latest.Kind;
                _trayIcon.ShowBalloonTip(6000, title, body, ToolTipIcon.Info);
            }
        });
    }

    private void ApplyScreenBannerState(ScreenBannerState state)
    {
        UpdateScreenIndicator(state.DisplayText);
        _panelOffButton.Enabled = state.ControlsEnabled;
        _panelOnButton.Enabled = state.ControlsEnabled;
        ConfigureWorkbenchScreenDelegates(_workbench);

        if (!_previewMode &&
            Visible &&
            WindowState != FormWindowState.Minimized &&
            !_workbench.Controller.IsStreaming &&
            !_workbench.Controller.IsBusy &&
            _monitor.SingleConnectedSerial != null)
        {
            StartEmulatorAutoConnect();
        }
    }

    private void UpdateScreenIndicator(string text)
    {
        _screenStateLabel.Text = text;
        Color dotColor = text.Contains("亮屏", StringComparison.Ordinal)
            ? ThemePalette.Success
            : text.Contains("已关闭", StringComparison.Ordinal)
                ? ThemePalette.Accent
                : text.Contains("失败", StringComparison.Ordinal)
                    ? ThemePalette.Warning
                    : ThemePalette.Muted;

        _screenDot.ForeColor = dotColor;
        _workbench.UpdatePhysicalScreenText(text);
        RefreshTopStatusPill();
    }

    private void ConfigureWorkbenchScreenDelegates(WorkbenchView view)
    {
        view.Controller.SharedPhysicalScreenControl = _monitor.SupportsShellPanelControl
            ? (serial, on) => _monitor.ChangePhysicalScreenAsync(serial, on)
            : null;
        view.Controller.SharedPhysicalScreenRefresh = serial => _monitor.RefreshPhysicalScreenAsync(serial);
        view.Controller.GetCachedSdkVersion = serial => _monitor.GetCachedSdkVersion(serial);
    }

    private async Task SetPanelAsync(bool on)
    {
        string? serial = _monitor.SingleConnectedSerial;
        if (serial == null)
        {
            return;
        }

        _panelOffButton.Enabled = false;
        _panelOnButton.Enabled = false;
        try
        {
            await _monitor.ChangePhysicalScreenAsync(serial, on);
        }
        catch (Exception e)
        {
            MessageBox.Show(_messagesWindow.Visible ? _messagesWindow : this, e.Message, "屏幕控制失败");
        }
        finally
        {
            if (!IsDisposed)
            {
                bool enabled = _monitor.SingleConnectedSerial != null && _monitor.SupportsShellPanelControl;
                _panelOffButton.Enabled = enabled;
                _panelOnButton.Enabled = enabled;
            }
        }
    }

    private void StartEmulatorAutoConnect()
    {
        UiAsyncHelper.RunSafe(this, async () =>
        {
            await _workbench.EnsureSessionAsync();
            if (!IsDisposed && !_fullScreen && _workbench.Controller.Settings.AutoSnapAspectRatio)
            {
                SnapToPhoneAspectRatio(userInitiated: false);
            }
        });
    }

    private void OnMainFormShown(object? sender, EventArgs e)
    {
        if (_previewMode)
        {
            _statusLabel.Text = "界面测试模式 · 模拟消息，不读取手机或保存数据";
            var synthetic = CreateUiTestMessages().ToList();
            _messageBrowser.UpdateMessages(synthetic);
            UpdateInboxBadge(synthetic.Count);
            _deviceToolsPage.PopulatePreview();
            _workbench.SetupPreviewFrame(editing: false);
            UpdateScreenIndicator("物理屏幕：已关闭 · 系统唤醒");
            return;
        }

        _monitor.Start();
        _workbench.StartDeviceHotPlugMonitoring();
        StartBackgroundUpdateProbe();
    }

    private void HideToTray()
    {
        _workbench.SuspendPage();
        if (_messagesWindow.Visible)
        {
            _messagesWindow.Hide();
        }

        if (_deviceToolsWindow.Visible)
        {
            _deviceToolsWindow.Hide();
        }

        Hide();
    }

    private void OnMainFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exitReady)
        {
            return;
        }

        if (_deviceToolsPage.IsBusy && e.CloseReason == CloseReason.UserClosing && !_forceExitConfirmed)
        {
            var answer = MessageBox.Show(
                this,
                "当前正在传输手机文件，确定中止传输并退出程序吗？",
                "正在传输文件",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _forceExitConfirmed = true;
        }

        e.Cancel = true;
        if (_finishingExit)
        {
            return;
        }

        _finishingExit = true;

        // Immediately clear DWM overlay, auto-save dirty keymap, and hide all sub-windows & main window with zero ghosting!
        _workbench.PrepareImmediateHideForExit();
        _messagesWindow.AllowDestroy = true;
        _deviceToolsWindow.AllowDestroy = true;
        if (_messagesWindow.Visible)
        {
            _messagesWindow.Hide();
        }

        if (_deviceToolsWindow.Visible)
        {
            _deviceToolsWindow.Hide();
        }

        _trayIcon.Visible = false;
        if (Visible)
        {
            Hide();
        }

        UiAsyncHelper.RunSafe(this, async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
            try
            {
                if (_deviceToolsPage.IsRecording)
                {
                    await _deviceToolsPage.FinishRecordingAsync().WaitAsync(cts.Token);
                }

                if (_workbench.IsDockRecording)
                {
                    await _workbench.FinishDockRecordingIfActiveAsync().WaitAsync(cts.Token);
                }
            }
            catch
            {
            }

            try
            {
                await PrepareExitAsync(cts.Token);
            }
            catch
            {
            }
            finally
            {
                _exitReady = true;
                if (!_messagesWindow.IsDisposed)
                {
                    _messagesWindow.Close();
                }

                if (!_deviceToolsWindow.IsDisposed)
                {
                    _deviceToolsWindow.Close();
                }

                if (!IsDisposed)
                {
                    Close();
                }

                System.Windows.Forms.Application.ExitThread();
            }
        });
    }

    private void ShowRecoveryNotice(string text)
    {
        _recoveryNotice.Text = "⚠ " + text;
        _recoveryBanner.Visible = true;
    }

    private void BringToFrontFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        _workbench.FitLiveVideo();
    }

    private static IEnumerable<PhoneMessage> CreateUiTestMessages() =>
        Enumerable.Range(0, 35).Select(i => new PhoneMessage(
            "preview" + i,
            "USB 测试手机",
            i % 3 == 0 ? "短信 / 已发送" : "短信",
            i == 0 ? "界面测试 · 多行短信" : "测试联系人 " + i,
            i == 0
                ? "这是一条模拟短信，用于检查卡片排版。\r\n右键或按 Ctrl+C 可复制完整正文。\r\n" +
                  string.Join("\r\n", Enumerable.Repeat("长短信测试：保持每条消息独立显示，完整正文可展开查看。", 16))
                : "这是一条测试消息，用于确认联系人、日期和正文分别显示。",
            DateTimeOffset.Now.AddMinutes(-i)));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _wakeRegistration?.Unregister(null);
            if (!_messagesWindow.IsDisposed)
            {
                _messagesWindow.AllowDestroy = true;
                _messagesWindow.Dispose();
            }

            if (!_deviceToolsWindow.IsDisposed)
            {
                _deviceToolsWindow.AllowDestroy = true;
                _deviceToolsWindow.Dispose();
            }

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
        }

        base.Dispose(disposing);
    }
}
