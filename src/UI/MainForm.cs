using System.Diagnostics;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.UI.DeviceTools;
using PhoneNotify.UI.Messages;
using PhoneNotify.UI.Theme;
using PhoneNotify.UI.Windowing;
using PhoneNotify.UI.Workbench;

namespace PhoneNotify.UI;

internal sealed class MainForm : Form
{
    private readonly AppPaths _paths;
    private readonly DeviceMonitorService _monitor;
    private readonly Func<WorkbenchView> _workbenchFactory;
    private readonly bool _previewMode;

    private readonly TableLayoutPanel _shell;
    private readonly Panel _messagesPage;
    private readonly MessageBrowserView _messageBrowser = new();
    private readonly DeviceToolsView _deviceToolsPage;
    private readonly ModernButton _inboxNav;
    private readonly ModernButton _workbenchNav;
    private readonly ModernButton _toolsNav;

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
    private readonly CheckBox _autoScreenOffCheck = new()
    {
        AutoSize = true,
        Checked = true,
        Text = "自动关屏",
        BackColor = ThemePalette.Surface,
        Margin = new Padding(6, 4, 0, 0)
    };
    private readonly ModernButton _panelOffButton = ModernButton.Create("关屏", compact: true);
    private readonly ModernButton _panelOnButton = ModernButton.Create("亮屏", compact: true);

    private readonly NotifyIcon _trayIcon = new()
    {
        Icon = SystemIcons.Information,
        Text = "手机消息同步",
        Visible = false
    };
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly WindowDragController _windowDrag;
    private RegisteredWaitHandle? _wakeRegistration;

    private WorkbenchView? _workbenchView;
    private bool _exiting;
    private bool _finishingRecording;
    private bool _finishingExit;
    private bool _exitReady;

    internal WindowDragController WindowDrag => _windowDrag;
    internal WorkbenchView? Workbench => _workbenchView;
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
        bool previewMode = false)
    {
        _paths = paths;
        _monitor = monitor;
        _workbenchFactory = workbenchFactory;
        _previewMode = previewMode;

        _windowDrag = new WindowDragController(this);
        _deviceToolsPage = new DeviceToolsView(toolsService, previewMode) { Visible = false };

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = Typography.Body;
        Text = "PhoneNotify";
        Width = 1120;
        Height = 790;
        MinimumSize = new Size(850, 600);
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        KeyPreview = true;

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        _shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        _shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleDpi(160)));
        _shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(_shell);

        // Sidebar with crisp 1px right divider
        var rail = new Panel
        {
            Margin = Padding.Empty,
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Sidebar,
            Padding = new Padding(ScaleDpi(10), ScaleDpi(18), ScaleDpi(10), ScaleDpi(14))
        };
        rail.Paint += (_, e) =>
        {
            using var pen = new Pen(ThemePalette.Divider, 1f);
            e.Graphics.DrawLine(pen, rail.Width - 1, 0, rail.Width - 1, rail.Height);
        };

        var brand = new Label
        {
            Text = "PhoneNotify",
            AutoSize = true,
            Font = Typography.Brand,
            ForeColor = ThemePalette.Text,
            Dock = DockStyle.Top,
            Padding = new Padding(ScaleDpi(6), 0, 0, 0),
            Height = ScaleDpi(36)
        };
        var navigation = new FlowLayoutPanel
        {
            Name = "SidebarNavigation",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(0, ScaleDpi(16), 0, 0)
        };

        var navSize = new Size(ScaleDpi(138), ScaleDpi(36));
        _inboxNav = ModernButton.CreateNavigation("✉  消息", navSize, selected: true);
        _workbenchNav = ModernButton.CreateNavigation("▣  手机工作台", navSize);
        _toolsNav = ModernButton.CreateNavigation("⚙  设备与文件", navSize);
        navigation.Controls.AddRange([_inboxNav, _workbenchNav, _toolsNav]);

        var railNote = new Label
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            MaximumSize = new Size(ScaleDpi(138), 0),
            Padding = new Padding(ScaleDpi(6), 0, 0, 0),
            Text = "USB 本地同步\n数据仅存本机",
            ForeColor = ThemePalette.Muted,
            Font = Typography.Caption
        };
        rail.Controls.Add(navigation);
        rail.Controls.Add(brand);
        rail.Controls.Add(railNote);
        _shell.Controls.Add(rail, 0, 0);

        // Pages
        _messagesPage = BuildMessagesPage(ScaleDpi);
        _shell.Controls.Add(_messagesPage, 1, 0);
        _shell.Controls.Add(_deviceToolsPage, 1, 0);

        // Navigation events
        _inboxNav.Click += (_, _) =>
        {
            SwitchPage(0);
            _messageBrowser.FocusSearch();
        };
        _workbenchNav.Click += (_, _) => SwitchPage(1);
        _toolsNav.Click += (_, _) => SwitchPage(2);

        // Window lifecycle & live video sync
        Move += (_, _) => _workbenchView?.QueueFitLive();
        Resize += (_, _) => _workbenchView?.QueueFitLive();
        ResizeBegin += (_, _) => _workbenchView?.BeginWindowChange();
        ResizeEnd += (_, _) => _workbenchView?.FitLiveVideo();
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
            {
                _workbenchView?.SuspendPage();
            }

            _workbenchView?.FitLiveVideo();
        };

        KeyDown += (_, e) =>
        {
            if (_workbenchView?.Visible == true)
            {
                _workbenchView.HandleKeyDown(e);
                return;
            }

            if (e.Control && e.KeyCode == Keys.F && _messagesPage.Visible)
            {
                _messageBrowser.FocusSearch();
                e.SuppressKeyPress = true;
            }
        };

        // Tray setup
        _trayMenu.Items.Add("显示窗口", null, (_, _) => BringToFrontFromTray());
        _trayMenu.Items.Add("退出", null, (_, _) =>
        {
            _exiting = true;
            Close();
        });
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

    public void SwitchPage(int pageIndex)
    {
        bool showWorkbench = pageIndex == 1;
        if (showWorkbench && _workbenchView == null)
        {
            _workbenchView = _workbenchFactory();
            ConfigureWorkbenchScreenDelegates(_workbenchView);
            _workbenchView.UpdatePhysicalScreenText(_screenStateLabel.Text);
            _shell.Controls.Add(_workbenchView, 1, 0);
        }

        if (!showWorkbench)
        {
            _workbenchView?.SuspendPage();
        }

        _messagesPage.Visible = pageIndex == 0;
        _deviceToolsPage.Visible = pageIndex == 2;
        if (pageIndex == 2)
        {
            _deviceToolsPage.BringToFront();
        }

        if (_workbenchView != null)
        {
            _workbenchView.Visible = showWorkbench;
            if (showWorkbench)
            {
                _workbenchView.BringToFront();
                if (!_previewMode)
                {
                    UiAsyncHelper.RunSafe(this, () => _workbenchView.EnsureSessionAsync());
                }
            }
        }

        _inboxNav.Selected = pageIndex == 0;
        _workbenchNav.Selected = showWorkbench;
        _toolsNav.Selected = pageIndex == 2;
        _inboxNav.Invalidate();
        _workbenchNav.Invalidate();
        _toolsNav.Invalidate();
    }

    public async Task<List<string>> PrepareExitAsync()
    {
        if (_workbenchView != null)
        {
            await _workbenchView.ShutdownAsync();
        }

        return await _monitor.StopAndRestoreAsync();
    }

    internal void PreviewMessages(IEnumerable<PhoneMessage> sample)
    {
        _messageBrowser.UpdateMessages(sample);
        _statusLabel.Text = "预览 · USB 测试设备 · 已同步";
        UpdateScreenIndicator("物理屏幕：已关闭 · 系统唤醒");
    }

    internal void PreviewWorkbench(bool editing = false)
    {
        SwitchPage(1);
        _workbenchView?.SetupPreviewFrame(editing);
    }

    internal void PreviewTools()
    {
        SwitchPage(2);
        _deviceToolsPage.PopulatePreview();
    }

    internal void PreviewRecoveryNotice()
    {
        ShowRecoveryNotice("已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。");
    }

    protected override void WndProc(ref Message m)
    {
        if (_windowDrag.HandleMessage(ref m))
        {
            return;
        }

        base.WndProc(ref m);
        if (m.Msg == NativeMethods.WmWindowPosChanged)
        {
            _workbenchView?.QueueFitLive();
        }
    }

    private Panel BuildMessagesPage(Func<int, int> scale)
    {
        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(scale(20), scale(16), scale(20), scale(14)) };

        // Single clean header row: title on left, quick actions on right
        var headerRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 0, 0, scale(10)),
            Margin = Padding.Empty
        };
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var titleStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        titleStack.Controls.Add(new Label { Text = "消息", AutoSize = true, Font = Typography.PageTitle, Margin = Padding.Empty });
        titleStack.Controls.Add(new Label
        {
            Text = "手机短信与通知，汇集于此",
            AutoSize = true,
            Font = Typography.Small,
            ForeColor = ThemePalette.Muted,
            Margin = new Padding(1, 2, 0, 0)
        });

        var actionsBar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Padding = new Padding(0, scale(4), 0, 0),
            Margin = Padding.Empty
        };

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
                    this,
                    $"保存目录：{_paths.DataDirectory}\r\n{e.Message}",
                    "无法打开保存目录",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };

        var hideButton = ModernButton.Create("托盘", compact: true);
        hideButton.Margin = Padding.Empty;
        hideButton.Click += (_, _) => Hide();
        actionsBar.Controls.AddRange([syncButton, openDirButton, hideButton]);

        headerRow.Controls.Add(titleStack, 0, 0);
        headerRow.Controls.Add(actionsBar, 1, 0);

        // Sleek rounded physical screen control pill bar (natively wraps & auto-grows height)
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
        _screenStateLabel.TextChanged += (_, _) => _workbenchView?.UpdatePhysicalScreenText(_screenStateLabel.Text);
        screenCard.Controls.AddRange([_screenDot, _screenStateLabel, _panelOffButton, _panelOnButton, _autoScreenOffCheck]);

        var spacer = new Panel { Dock = DockStyle.Top, Height = scale(6), BackColor = ThemePalette.Background };
        _recoveryBanner.Controls.Add(_recoveryNotice);

        // Reverse DockStyle.Top z-order: headerRow -> screenCard -> spacer -> statusLabel -> recoveryBanner -> messageBrowser (Fill)
        content.Controls.Add(_messageBrowser);
        content.Controls.Add(_recoveryBanner);
        content.Controls.Add(_statusLabel);
        content.Controls.Add(spacer);
        content.Controls.Add(screenCard);
        content.Controls.Add(headerRow);

        return content;
    }

    private void WireMonitorEvents()
    {
        _monitor.StatusChanged += text => UiAsyncHelper.MarshalToUi(this, () => _statusLabel.Text = text);
        _monitor.RecoveryNoticeRaised += text => UiAsyncHelper.MarshalToUi(this, () => ShowRecoveryNotice(text));
        _monitor.ScreenStateChanged += state => UiAsyncHelper.MarshalToUi(this, () => ApplyScreenBannerState(state));
        _monitor.MessagesReceived += (messages, isLive) => UiAsyncHelper.MarshalToUi(this, () =>
        {
            _messageBrowser.UpdateMessages(messages);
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
        if (_workbenchView != null)
        {
            ConfigureWorkbenchScreenDelegates(_workbenchView);
        }
    }

    private void UpdateScreenIndicator(string text)
    {
        _screenStateLabel.Text = text;
        _screenDot.ForeColor = text.Contains("亮屏")
            ? ThemePalette.Success
            : text.Contains("已关闭")
                ? ThemePalette.Accent
                : text.Contains("失败")
                    ? ThemePalette.Warning
                    : ThemePalette.Muted;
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
            MessageBox.Show(this, e.Message, "屏幕控制失败");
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

    private void OnMainFormShown(object? sender, EventArgs e)
    {
        if (_previewMode)
        {
            _statusLabel.Text = "界面测试模式 · 模拟消息，不读取手机或保存数据";
            _messageBrowser.UpdateMessages(CreateUiTestMessages());
            return;
        }

        _monitor.Start();
    }

    private void OnMainFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exitReady)
        {
            return;
        }

        if (!_exiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        e.Cancel = true;
        if (_finishingExit)
        {
            return;
        }

        if (_deviceToolsPage.IsBusy)
        {
            _exiting = false;
            MessageBox.Show(this, "请等待当前传输完成，或先取消传输。", "正在传输");
            return;
        }

        if (_deviceToolsPage.IsRecording)
        {
            if (_finishingRecording)
            {
                return;
            }

            _finishingRecording = true;
            UiAsyncHelper.RunSafe(this, async () =>
            {
                try
                {
                    await _deviceToolsPage.FinishRecordingAsync();
                }
                finally
                {
                    _finishingRecording = false;
                }

                if (!IsDisposed && !_deviceToolsPage.IsRecording)
                {
                    Close();
                }
            });
            return;
        }

        _finishingExit = true;
        Enabled = false;
        UiAsyncHelper.RunSafe(this, async () =>
        {
            try
            {
                var failures = await PrepareExitAsync();
                if (!IsDisposed && failures.Count > 0)
                {
                    MessageBox.Show(
                        this,
                        "屏幕尚未恢复：\r\n" + string.Join("\r\n", failures) +
                        "\r\n恢复记录已保留；重新启动本工具并连接手机后会自动重试。",
                        "屏幕恢复未完成");
                }

                _exitReady = true;
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                if (!IsDisposed)
                {
                    Close();
                }
            }
            catch (Exception error)
            {
                _finishingExit = false;
                if (!IsDisposed)
                {
                    Enabled = true;
                    MessageBox.Show(this, error.Message, "退出恢复失败，请重新尝试退出");
                }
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
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
        }

        base.Dispose(disposing);
    }
}
