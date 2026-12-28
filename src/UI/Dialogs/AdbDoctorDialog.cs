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
        Text = "重置时一并结束电脑上其他冲突的第三方 ADB 进程（如旧手机助手 / 模拟器残留 adb.exe）",
        Checked = true
    };
    private readonly Label _actionStatus = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.TextSecondary,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "点击「一键深度重置并修复 ADB」可自动解除端口占用、修复 Win11 WinUSB 驱动后端并重连手机。"
    };

    private readonly ModernButton _resetAllBtn = ModernButton.Create("⚡ 一键深度重置并修复 ADB", primary: true);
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
        ClientSize = new Size(S(680), S(540));
        MinimumSize = new Size(S(600), S(470));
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

        // Row 2: Option checkbox + Secondary repair actions bar
        var optionsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, S(8))
        };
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
        _resetAllBtn.Margin = Padding.Empty;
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

        // Full one-click reset restores standard port 5037 + recommended native WinUSB backend (ADB_LIBUSB=0),
        // automatically hopping to 15037 only if port 5037 actually fails to bind!
        _resetAllBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, () =>
            ExecuteRepairOperationAsync(
                targetPort: AdbClient.DefaultAdbPort,
                targetLibUsb: false,
                killExternal: _killExternalCheck.Checked));

        _togglePortBtn.Click += (_, _) =>
        {
            int nextPort = _workbench.Settings.AdbServerPort == AdbClient.DefaultAdbPort
                ? AdbClient.FallbackIsolatedPort
                : AdbClient.DefaultAdbPort;
            UiAsyncHelper.RunSafe(this, () =>
                ExecuteRepairOperationAsync(
                    targetPort: nextPort,
                    targetLibUsb: null,
                    killExternal: false));
        };

        _toggleBackendBtn.Click += (_, _) =>
        {
            bool nextLibUsb = !_workbench.Settings.AdbUseLibUsb;
            UiAsyncHelper.RunSafe(this, () =>
                ExecuteRepairOperationAsync(
                    targetPort: null,
                    targetLibUsb: nextLibUsb,
                    killExternal: false));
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

    private async Task ExecuteRepairOperationAsync(int? targetPort, bool? targetLibUsb, bool killExternal)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, "正在重置并修复 ADB 守护进程…");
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

            // Persist effective port & USB backend into EmulatorSettings
            _workbench.ApplyAdbConfiguration(result.EffectivePort, result.EffectiveUseLibUsb);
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

        _portAndBackendBadge.Text =
            $"当前端口: 127.0.0.1:{report.ActivePort}" +
            (report.ActivePort != AdbClient.DefaultAdbPort ? " (免冲突独立端口)" : " (标准端口)") +
            $"   |   USB 驱动后端: {(report.UseLibUsb ? "LibUSB (ADB_LIBUSB=1)" : "WinUSB 原生驱动 (ADB_LIBUSB=0 · 推荐)")}";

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
