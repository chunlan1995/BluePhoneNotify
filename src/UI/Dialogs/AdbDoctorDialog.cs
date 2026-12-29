using System.Diagnostics;
using PhoneNotify.Application;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Dialogs;

internal sealed class AdbDoctorDialog : Form
{
    private readonly AdbDoctorService _doctor;
    private readonly WorkbenchController _workbench;
    private readonly Action<bool>? _setBackgroundPollingPaused;
    private readonly Action _triggerRescanAndConnect;

    private readonly Label _headerSummary = new()
    {
        AutoSize = true,
        Font = Typography.BodyBold,
        ForeColor = ThemePalette.Text
    };
    private readonly Label _portAndBackendBadge = new()
    {
        AutoSize = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.AccentHover,
        Margin = new Padding(0, 2, 0, 0)
    };
    private readonly Panel _itemsHost = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        BackColor = ThemePalette.Sidebar,
        Padding = new Padding(10)
    };
    private readonly ModernCheckBox _killExternalCheck = new()
    {
        Text = "仅在「强制重启 ADB」时同时结束外部其他项目的 ADB 进程（日常多项目共存请勿勾选）",
        Checked = false
    };
    private readonly Label _actionStatus = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.TextSecondary,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "默认优先探测并复用电脑上已有的 ADB 守护进程（一个 ADB 同时服务多个项目，互不抢占 USB 句柄）。"
    };

    private readonly ModernSearchBox _endpointInput = new()
    {
        PrefixIcon = "⇄",
        PlaceholderText = "127.0.0.1:5037 (支持自定义通用 ADB 服务 host:port)"
    };
    private readonly ModernButton _connectCustomEndpointBtn = ModernButton.Create("接入指定地址", compact: true);
    private readonly ModernButton _attachSharedBtn = ModernButton.Create("🔗 探测并接入通用 / 已有 ADB (推荐)", primary: true);
    private readonly ModernButton _resetAllBtn = ModernButton.Create("⚡ 强制重启修复 ADB");
    private readonly ModernButton _togglePortBtn = ModernButton.Create("切换免冲突端口 (15037)", compact: true);
    private readonly ModernButton _toggleBackendBtn = ModernButton.Create("切换 USB 后端", compact: true);
    private readonly ModernButton _resetKeyBtn = ModernButton.Create("重置授权密钥 (重弹允许调试)", compact: true);
    private readonly ModernButton _devMgmtBtn = ModernButton.Create("设备管理器", compact: true);
    private readonly ModernButton _recheckBtn = ModernButton.Create("重新检测", compact: true);
    private readonly ModernButton _copyReportBtn = ModernButton.Create("复制报告", compact: true);

    private AdbDiagnosticReport? _lastReport;
    private bool _busy;

    public AdbDoctorDialog(
        AdbDoctorService doctor,
        WorkbenchController workbench,
        Action triggerRescanAndConnect,
        Action<bool>? setBackgroundPollingPaused = null)
    {
        _doctor = doctor;
        _workbench = workbench;
        _triggerRescanAndConnect = triggerRescanAndConnect;
        _setBackgroundPollingPaused = setBackgroundPollingPaused;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        Text = "PhoneNotify · ADB 配置检测与一键重置修复";
        Icon = BrandVisuals.AppIcon;
        Font = Typography.Body;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(S(680), S(575));
        MinimumSize = new Size(S(600), S(500));
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(S(18), S(14), S(18), S(14))
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0: Header banner
        var topBanner = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.BorderSubtle,
            TopAccentColor = ThemePalette.Accent,
            CornerRadius = 8f,
            Padding = new Padding(S(12), S(10), S(12), S(10)),
            Margin = new Padding(0, 0, 0, S(10))
        };
        var topStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty
        };
        _headerSummary.BackColor = ThemePalette.Surface;
        _portAndBackendBadge.BackColor = ThemePalette.Surface;
        topStack.Controls.Add(_headerSummary);
        topStack.Controls.Add(_portAndBackendBadge);
        topBanner.Controls.Add(topStack);
        root.Controls.Add(topBanner, 0, 0);

        // Row 1: Scrollable diagnostic items frame
        var listFrame = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            Padding = new Padding(S(4)),
            Margin = new Padding(0, 0, 0, S(10))
        };
        listFrame.Controls.Add(_itemsHost);
        root.Controls.Add(listFrame, 0, 1);

        // Row 2: Universal ADB Service endpoint bar + Option checkbox + Secondary repair actions bar
        var optionsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, S(8))
        };

        var endpointRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, S(8))
        };
        var endpointLabel = new Label
        {
            Text = "通用 ADB 服务地址：",
            AutoSize = true,
            Font = Typography.SmallBold,
            ForeColor = ThemePalette.TextSecondary,
            Margin = new Padding(0, S(6), S(6), 0)
        };
        _endpointInput.Size = new Size(S(245), S(28));
        _endpointInput.Margin = new Padding(0, 0, S(8), 0);
        _endpointInput.QueryText = $"{_workbench.Settings.AdbServerHost}:{_workbench.Settings.AdbServerPort}";
        _connectCustomEndpointBtn.Margin = Padding.Empty;
        endpointRow.Controls.AddRange([endpointLabel, _endpointInput, _connectCustomEndpointBtn]);
        optionsPanel.Controls.Add(endpointRow);

        _killExternalCheck.BackColor = ThemePalette.Background;
        _killExternalCheck.Margin = new Padding(0, 0, 0, S(8));
        optionsPanel.Controls.Add(_killExternalCheck);

        var toolsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = Padding.Empty
        };
        toolsRow.Controls.AddRange([_togglePortBtn, _toggleBackendBtn, _resetKeyBtn, _devMgmtBtn, _recheckBtn, _copyReportBtn]);
        optionsPanel.Controls.Add(toolsRow);
        root.Controls.Add(optionsPanel, 0, 2);

        // Row 3: Live status text
        var statusHost = new Panel
        {
            Dock = DockStyle.Fill,
            Height = S(24),
            Margin = new Padding(0, 0, 0, S(8))
        };
        statusHost.Controls.Add(_actionStatus);
        root.Controls.Add(statusHost, 0, 3);

        // Row 4: Primary footer buttons
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var closeBtn = ModernButton.Create("关闭");
        closeBtn.Margin = new Padding(0, 0, S(8), 0);
        closeBtn.Click += (_, _) => Close();
        _resetAllBtn.Margin = new Padding(0, 0, S(8), 0);
        _attachSharedBtn.Margin = Padding.Empty;
        footer.Controls.Add(_attachSharedBtn);
        footer.Controls.Add(_resetAllBtn);
        footer.Controls.Add(closeBtn);
        root.Controls.Add(footer, 0, 4);

        Controls.Add(root);
        WireActions();
        ThemeApplier.Apply(this);

        _itemsHost.ClientSizeChanged += (_, _) => ResizeDiagnosticCards();
        Shown += (_, _) => UiAsyncHelper.RunSafe(this, () => RunInspectionUiAsync());
    }

    private void WireActions()
    {
        _recheckBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => RunInspectionUiAsync());

        _attachSharedBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => ExecuteAttachSharedAdbAsync(useInputEndpoint: false));
        _connectCustomEndpointBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => ExecuteAttachSharedAdbAsync(useInputEndpoint: true));
        _endpointInput.InputKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                UiAsyncHelper.RunSafe(this, () => ExecuteAttachSharedAdbAsync(useInputEndpoint: true));
            }
        };

        // Full restart restores standard port 5037 + recommended native WinUSB backend (ADB_LIBUSB=0)
        _resetAllBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, () =>
            ExecuteRepairOperationAsync(
                targetPort: AdbClient.DefaultAdbPort,
                targetLibUsb: false,
                killExternal: _killExternalCheck.Checked,
                preferShared: true));

        _togglePortBtn.Click += (_, _) =>
        {
            bool useIsolated = _workbench.Settings.AdbServerPort == AdbClient.DefaultAdbPort;
            int nextPort = useIsolated ? AdbClient.FallbackIsolatedPort : AdbClient.DefaultAdbPort;
            UiAsyncHelper.RunSafe(this, () =>
                ExecuteRepairOperationAsync(
                    targetPort: nextPort,
                    targetLibUsb: null,
                    killExternal: false,
                    preferShared: !useIsolated));
        };

        _toggleBackendBtn.Click += (_, _) =>
        {
            bool nextLibUsb = !_workbench.Settings.AdbUseLibUsb;
            UiAsyncHelper.RunSafe(this, () =>
                ExecuteRepairOperationAsync(
                    targetPort: null,
                    targetLibUsb: nextLibUsb,
                    killExternal: false,
                    preferShared: _workbench.Settings.PreferSharedAdb));
        };

        _resetKeyBtn.Click += (_, _) =>
        {
            var ans = MessageBox.Show(
                this,
                "重置本机 USB 调试密钥后，手机上需要重新点击一次「允许 USB 调试」。\r\n（旧密钥会自动备份至 .android 目录）\r\n\r\n确定继续吗？",
                "重置 USB 调试授权密钥",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (ans != DialogResult.Yes)
            {
                return;
            }

            UiAsyncHelper.RunSafe(this, async () =>
            {
                SetBusy(true, "正在重置本机 USB 调试授权密钥…");
                SetPollingSuspended(true);
                try
                {
                    string msg = await _doctor.ResetUsbAuthorizationKeysAsync(() => _workbench.StopStreamAsync(userInitiated: false));
                    _actionStatus.ForeColor = ThemePalette.Success;
                    _actionStatus.Text = msg;
                    await RunInspectionUiAsync(preserveActionStatus: true);
                }
                catch (Exception ex)
                {
                    _actionStatus.ForeColor = ThemePalette.Danger;
                    _actionStatus.Text = "密钥重置失败：" + ex.Message;
                }
                finally
                {
                    SetPollingSuspended(false);
                    SetBusy(false);
                    _triggerRescanAndConnect();
                }
            });
        };

        _devMgmtBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _actionStatus.Text = "无法打开设备管理器：" + ex.Message;
            }
        };

        _copyReportBtn.Click += (_, _) =>
        {
            if (_lastReport == null)
            {
                return;
            }

            try
            {
                Clipboard.SetText(_lastReport.FormatPlainText());
                _actionStatus.ForeColor = ThemePalette.Success;
                _actionStatus.Text = "✓ 已复制完整 ADB 诊断报告到剪贴板。";
            }
            catch (Exception ex)
            {
                _actionStatus.Text = "复制失败：" + ex.Message;
            }
        };
    }

    private async Task ExecuteAttachSharedAdbAsync(bool useInputEndpoint)
    {
        if (_busy)
        {
            return;
        }

        string? customHost = null;
        int? customPort = null;
        if (useInputEndpoint)
        {
            if (!AdbEndpointResolver.TryParseHostPort(_endpointInput.QueryText, out string parsedHost, out int parsedPort))
            {
                _actionStatus.ForeColor = ThemePalette.Danger;
                _actionStatus.Text = "服务地址格式无效，请输入如 127.0.0.1:5037 的 host:port 地址。";
                return;
            }

            customHost = parsedHost;
            customPort = parsedPort;
        }

        SetBusy(true, useInputEndpoint
            ? $"正在接入通用 ADB 服务 ({customHost}:{customPort})…"
            : "正在探测并无损接入电脑上已运行的通用 / 共享 ADB 服务…");
        SetPollingSuspended(true);
        bool ok = false;
        try
        {
            var res = await _doctor.AttachAndReuseExistingAdbAsync(
                stopActiveStream: () => _workbench.StopStreamAsync(userInitiated: false),
                onStep: step => UiAsyncHelper.MarshalToUi(this, () =>
                {
                    _actionStatus.ForeColor = ThemePalette.AccentHover;
                    _actionStatus.Text = step;
                }),
                customHostOverride: customHost,
                customPortOverride: customPort);

            bool isDefaultShared = AdbEndpointResolver.IsLoopbackHost(res.EffectiveHost) && res.EffectivePort == AdbClient.DefaultAdbPort;
            _workbench.ApplyAdbConfiguration(
                res.EffectivePort,
                useLibUsb: false,
                preferSharedAdb: isDefaultShared,
                host: res.EffectiveHost);
            _endpointInput.QueryText = $"{res.EffectiveHost}:{res.EffectivePort}";
            ok = res.Success;
            _actionStatus.ForeColor = res.Success ? ThemePalette.Success : ThemePalette.Warning;
            _actionStatus.Text = res.Message;

            await RunInspectionUiAsync(preserveActionStatus: true);
        }
        catch (Exception ex)
        {
            _actionStatus.ForeColor = ThemePalette.Danger;
            _actionStatus.Text = "接入通用 / 共享 ADB 失败：" + ex.Message;
        }
        finally
        {
            SetPollingSuspended(false);
            SetBusy(false);
            if (ok)
            {
                _triggerRescanAndConnect();
            }
        }
    }

    private async Task ExecuteRepairOperationAsync(int? targetPort, bool? targetLibUsb, bool killExternal, bool preferShared)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, "正在重启并修复 ADB 守护进程…");
        SetPollingSuspended(true);
        bool ok = false;
        try
        {
            var result = await _doctor.ResetAndRepairAdbAsync(
                stopActiveStream: () => _workbench.StopStreamAsync(userInitiated: false),
                killExternalConflictingAdb: killExternal,
                targetPortOverride: targetPort,
                targetUseLibUsbOverride: targetLibUsb,
                onStep: step => UiAsyncHelper.MarshalToUi(this, () =>
                {
                    _actionStatus.ForeColor = ThemePalette.AccentHover;
                    _actionStatus.Text = step;
                }));

            // Persist effective port, USB backend, and shared mode into EmulatorSettings
            _workbench.ApplyAdbConfiguration(result.EffectivePort, result.EffectiveUseLibUsb, preferSharedAdb: preferShared, host: "127.0.0.1");
            _endpointInput.QueryText = $"127.0.0.1:{result.EffectivePort}";
            ok = result.Success;

            _actionStatus.ForeColor = result.Success ? ThemePalette.Success : ThemePalette.Danger;
            _actionStatus.Text = result.Message;

            await RunInspectionUiAsync(preserveActionStatus: true);
        }
        catch (Exception ex)
        {
            _actionStatus.ForeColor = ThemePalette.Danger;
            _actionStatus.Text = "ADB 修复失败：" + ex.Message;
        }
        finally
        {
            SetPollingSuspended(false);
            SetBusy(false);
            if (ok)
            {
                _triggerRescanAndConnect();
            }
        }
    }

    private async Task RunInspectionUiAsync(bool preserveActionStatus = false)
    {
        if (!preserveActionStatus)
        {
            _headerSummary.Text = "正在检测本机 ADB 组件、端口、环境变量与 Windows USB 驱动…";
        }

        var report = await _doctor.RunDiagnosticsAsync();
        if (IsDisposed)
        {
            return;
        }

        _lastReport = report;
        UpdateButtonLabels(report.ActivePort, report.UseLibUsb);

        if (report.HasErrors)
        {
            _headerSummary.ForeColor = ThemePalette.Danger;
            _headerSummary.Text = "✖ 检测到 ADB 通道被阻塞或存在异常（点击右下角「一键深度重置并修复 ADB」即可恢复）";
        }
        else if (report.HasWarnings)
        {
            _headerSummary.ForeColor = ThemePalette.Warning;
            _headerSummary.Text = "⚠ ADB 服务运行正常，有注意事项请查看下方明细";
        }
        else
        {
            _headerSummary.ForeColor = ThemePalette.Success;
            _headerSummary.Text = $"✓ ADB 通道健康 · 已识别 {report.DetectedDevices.Count} 台设备";
        }

        string modeLabel = report.IsCustomProxyDaemon
            ? "通用 ADB 服务纯协议直连 (全链路免转发兼容)"
            : report.IsSharingExternalDaemon
                ? "多项目共享分流 (已无损复用其他项目的 ADB)"
                : (report.UseLibUsb ? "LibUSB (ADB_LIBUSB=1)" : "WinUSB 原生驱动 (ADB_LIBUSB=0 · 支持多项目共享)");
        _portAndBackendBadge.Text =
            $"当前服务: {report.ActiveHost}:{report.ActivePort}" +
            (report.ActivePort != AdbClient.DefaultAdbPort ? " (自定义端口)" : " (标准共享端口)") +
            $"   |   运行模式: {modeLabel}";
        if (!_endpointInput.InnerTextBox.Focused)
        {
            _endpointInput.QueryText = $"{report.ActiveHost}:{report.ActivePort}";
        }

        RenderReportItems(report);
    }

    private void UpdateButtonLabels(int port, bool useLibUsb)
    {
        _togglePortBtn.Text = port == AdbClient.DefaultAdbPort
            ? $"切换免冲突端口 ({AdbClient.FallbackIsolatedPort})"
            : $"恢复默认端口 ({AdbClient.DefaultAdbPort})";
        _toggleBackendBtn.Text = useLibUsb
            ? "切回 WinUSB 原生后端 (推荐)"
            : "尝试 LibUSB 后端";
    }

    private void RenderReportItems(AdbDiagnosticReport report)
    {
        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
        _itemsHost.SuspendLayout();
        try
        {
            _itemsHost.Controls.Clear();
            int cardWidth = Math.Max(260, _itemsHost.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - S(20));
            int y = S(6);

            foreach (var item in report.Items)
            {
                Color accent = item.Severity switch
                {
                    AdbCheckSeverity.Healthy => ThemePalette.Success,
                    AdbCheckSeverity.Warning => ThemePalette.Warning,
                    _ => ThemePalette.Danger
                };
                string icon = item.Severity switch
                {
                    AdbCheckSeverity.Healthy => "✓",
                    AdbCheckSeverity.Warning => "⚠",
                    _ => "✖"
                };

                var card = new RoundedPanel
                {
                    Location = new Point(S(8), y),
                    Width = cardWidth,
                    FillColor = ThemePalette.Surface,
                    BorderColor = item.Severity == AdbCheckSeverity.Error ? ThemePalette.Danger : ThemePalette.BorderSubtle,
                    CornerRadius = 7f,
                    Padding = new Padding(S(12), S(8), S(12), S(8))
                };

                var titleLbl = new Label
                {
                    Text = $"{icon}  {item.Title}  —  {item.Summary}",
                    UseMnemonic = false,
                    Font = Typography.SmallBold,
                    ForeColor = item.Severity == AdbCheckSeverity.Healthy ? ThemePalette.Text : accent,
                    BackColor = ThemePalette.Surface,
                    Location = new Point(S(12), S(8)),
                    MaximumSize = new Size(cardWidth - S(24), 0),
                    AutoSize = true
                };
                card.Controls.Add(titleLbl);

                int contentBottom = titleLbl.Bottom;
                if (!string.IsNullOrWhiteSpace(item.Detail))
                {
                    var detailLbl = new Label
                    {
                        Text = item.Detail,
                        UseMnemonic = false,
                        Font = Typography.Caption,
                        ForeColor = ThemePalette.Muted,
                        BackColor = ThemePalette.Surface,
                        Location = new Point(S(12), titleLbl.Bottom + S(4)),
                        MaximumSize = new Size(cardWidth - S(24), 0),
                        AutoSize = true
                    };
                    card.Controls.Add(detailLbl);
                    contentBottom = detailLbl.Bottom;
                }

                card.Height = contentBottom + S(8);
                _itemsHost.Controls.Add(card);
                y += card.Height + S(6);
            }
        }
        finally
        {
            _itemsHost.ResumeLayout(true);
        }
    }

    private void ResizeDiagnosticCards()
    {
        if (_lastReport != null && _itemsHost.Controls.Count > 0)
        {
            RenderReportItems(_lastReport);
        }
    }

    private void SetPollingSuspended(bool suspended)
    {
        _workbench.IsAdbMaintenanceActive = suspended;
        _setBackgroundPollingPaused?.Invoke(suspended);
    }

    private void SetBusy(bool busy, string? statusText = null)
    {
        _busy = busy;
        _attachSharedBtn.Enabled = !busy;
        _connectCustomEndpointBtn.Enabled = !busy;
        _endpointInput.Enabled = !busy;
        _resetAllBtn.Enabled = !busy;
        _togglePortBtn.Enabled = !busy;
        _toggleBackendBtn.Enabled = !busy;
        _resetKeyBtn.Enabled = !busy;
        _recheckBtn.Enabled = !busy;
        if (statusText != null)
        {
            _actionStatus.Text = statusText;
        }
    }
}
