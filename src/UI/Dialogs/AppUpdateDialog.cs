using System.Diagnostics;
using PhoneNotify.Application;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Dialogs;

internal sealed class AppUpdateDialog : Form
{
    private readonly AppUpdateService _updater;
    private readonly Action _requestGracefulAppCloseForUpgrade;

    private readonly Label _versionTitle = new()
    {
        AutoSize = true,
        Font = Typography.SectionTitle,
        ForeColor = ThemePalette.Text
    };
    private readonly Label _subInfo = new()
    {
        AutoSize = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.TextSecondary,
        Margin = new Padding(0, 4, 0, 0)
    };
    private readonly TextBox _notesBox = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Sidebar,
        ForeColor = ThemePalette.Text,
        Font = Typography.Small
    };
    private readonly Panel _progressTrack = new()
    {
        Dock = DockStyle.Fill,
        BackColor = ThemePalette.Surface
    };
    private readonly Panel _progressFill = new()
    {
        Location = Point.Empty,
        Size = new Size(0, 8),
        BackColor = ThemePalette.Accent
    };
    private readonly Label _statusLabel = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.Muted,
        TextAlign = ContentAlignment.MiddleLeft
    };

    private readonly ModernButton _upgradeBtn = ModernButton.Create("⬆ 立即下载并覆盖更新", primary: true);
    private readonly ModernButton _recheckBtn = ModernButton.Create("重新检查", compact: true);
    private readonly ModernButton _openGithubBtn = ModernButton.Create("打开 GitHub Release 页面", compact: true);

    private UpdateCheckResult? _latestCheck;
    private CancellationTokenSource? _downloadCts;
    private bool _downloading;

    public AppUpdateDialog(
        AppUpdateService updater,
        UpdateCheckResult? initialResult,
        Action requestGracefulAppCloseForUpgrade)
    {
        _updater = updater;
        _latestCheck = initialResult;
        _requestGracefulAppCloseForUpgrade = requestGracefulAppCloseForUpgrade;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        Text = "BluePhoneNotify · 版本更新与一键覆盖升级";
        Icon = BrandVisuals.AppIcon;
        Font = Typography.Body;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(S(560), S(430));
        MinimumSize = new Size(S(500), S(380));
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(12)));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0: Header summary card
        var headerCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.BorderSubtle,
            TopAccentColor = ThemePalette.Accent,
            CornerRadius = 8f,
            Padding = new Padding(S(14), S(10), S(14), S(10)),
            Margin = new Padding(0, 0, 0, S(10))
        };
        var headerStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty
        };
        _versionTitle.BackColor = ThemePalette.Surface;
        _subInfo.BackColor = ThemePalette.Surface;
        headerStack.Controls.Add(_versionTitle);
        headerStack.Controls.Add(_subInfo);
        headerCard.Controls.Add(headerStack);
        root.Controls.Add(headerCard, 0, 0);

        // Row 1: Release notes frame
        var notesFrame = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            Padding = new Padding(S(10)),
            Margin = new Padding(0, 0, 0, S(10))
        };
        notesFrame.Controls.Add(_notesBox);
        root.Controls.Add(notesFrame, 0, 1);

        // Row 2: Download progress track
        _progressTrack.Margin = new Padding(0, 0, 0, S(4));
        _progressFill.Height = S(10);
        _progressTrack.Controls.Add(_progressFill);
        root.Controls.Add(_progressTrack, 0, 2);

        // Row 3: Status line
        var statusHost = new Panel
        {
            Dock = DockStyle.Fill,
            Height = S(24),
            Margin = new Padding(0, 0, 0, S(8))
        };
        statusHost.Controls.Add(_statusLabel);
        root.Controls.Add(statusHost, 0, 3);

        // Row 4: Action buttons
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var leftTools = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty
        };
        leftTools.Controls.AddRange([_recheckBtn, _openGithubBtn]);

        var rightActions = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var closeBtn = ModernButton.Create("关闭");
        closeBtn.Margin = new Padding(0, 0, S(8), 0);
        closeBtn.Click += (_, _) =>
        {
            if (_downloading)
            {
                try { _downloadCts?.Cancel(); } catch { }
            }

            Close();
        };
        _upgradeBtn.Margin = Padding.Empty;
        rightActions.Controls.Add(_upgradeBtn);
        rightActions.Controls.Add(closeBtn);

        footer.Controls.Add(leftTools, 0, 0);
        footer.Controls.Add(rightActions, 1, 0);
        root.Controls.Add(footer, 0, 4);

        Controls.Add(root);

        _recheckBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, RunCheckUiAsync);
        _openGithubBtn.Click += (_, _) =>
        {
            string url = _latestCheck?.LatestRelease?.HtmlUrl ?? AppUpdateService.ReleasesPageUrl;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "无法打开浏览器：" + ex.Message;
            }
        };
        _upgradeBtn.Click += (_, _) => UiAsyncHelper.RunSafe(this, RunDownloadAndInstallUiAsync);

        ThemeApplier.Apply(this);
        _notesBox.BackColor = ThemePalette.Sidebar;
        _notesBox.ForeColor = ThemePalette.Text;

        Shown += (_, _) =>
        {
            _notesBox.SelectionLength = 0;
            if (_latestCheck != null)
            {
                ApplyCheckResult(_latestCheck);
            }
            else
            {
                UiAsyncHelper.RunSafe(this, RunCheckUiAsync);
            }
        };
    }

    private async Task RunCheckUiAsync()
    {
        if (_downloading)
        {
            return;
        }

        _recheckBtn.Enabled = false;
        _upgradeBtn.Enabled = false;
        _versionTitle.ForeColor = ThemePalette.Text;
        _versionTitle.Text = $"当前版本 v{_updater.CurrentVersion} · 正在连接 GitHub 检查更新…";
        _subInfo.Text = "将自动比对最新 Release 标签并校验安装包信息";
        _statusLabel.ForeColor = ThemePalette.Muted;
        _statusLabel.Text = "正在查询 chunlan1995/BluePhoneNotify 最新版本…";

        try
        {
            var res = await _updater.CheckForUpdateAsync();
            if (!IsDisposed)
            {
                _latestCheck = res;
                ApplyCheckResult(res);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                _recheckBtn.Enabled = true;
            }
        }
    }

    private void ApplyCheckResult(UpdateCheckResult result)
    {
        string installDir = Path.GetFullPath(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (result.HasNewVersion && result.LatestRelease != null)
        {
            var rel = result.LatestRelease;
            _versionTitle.ForeColor = ThemePalette.Success;
            _versionTitle.Text = $"⬆ 发现新版本 v{rel.ParsedVersion}（当前版本 v{result.CurrentVersion}）";
            _subInfo.Text = $"覆盖升级目标目录：{installDir}（保留全部 Data 短信与键位配置）";
            _notesBox.Text = FormatReleaseNotes(rel);
            _notesBox.SelectionStart = 0;
            _notesBox.SelectionLength = 0;

            bool hasInstaller = !string.IsNullOrWhiteSpace(rel.SetupExeDownloadUrl);
            _upgradeBtn.Enabled = hasInstaller;
            _upgradeBtn.StyleKind = ButtonStyleKind.Success;
            _upgradeBtn.Text = hasInstaller ? $"⬆ 立即更新至 v{rel.ParsedVersion}" : "前往网页下载";
            _statusLabel.ForeColor = ThemePalette.Success;
            _statusLabel.Text = result.StatusMessage;
        }
        else if (result.LatestRelease != null)
        {
            var rel = result.LatestRelease;
            _versionTitle.ForeColor = ThemePalette.Text;
            _versionTitle.Text = $"✓ 当前已是最新版本 (v{result.CurrentVersion})";
            _subInfo.Text = $"当前运行目录：{installDir}";
            _notesBox.Text = FormatReleaseNotes(rel);
            _notesBox.SelectionStart = 0;
            _notesBox.SelectionLength = 0;

            bool hasInstaller = !string.IsNullOrWhiteSpace(rel.SetupExeDownloadUrl);
            _upgradeBtn.Enabled = hasInstaller;
            _upgradeBtn.StyleKind = ButtonStyleKind.Standard;
            _upgradeBtn.Text = "重新覆盖安装当前版本";
            _statusLabel.ForeColor = ThemePalette.TextSecondary;
            _statusLabel.Text = result.StatusMessage;
        }
        else
        {
            _versionTitle.ForeColor = ThemePalette.Warning;
            _versionTitle.Text = $"当前版本 v{result.CurrentVersion} · 暂无法连接更新源";
            _subInfo.Text = $"当前运行目录：{installDir}";
            _notesBox.Text = result.StatusMessage + "\r\n\r\n您可以点击左下角「打开 GitHub Release 页面」在浏览器查看最新版本，或稍后点击「重新检查」。";
            _upgradeBtn.Enabled = false;
            _statusLabel.ForeColor = ThemePalette.Warning;
            _statusLabel.Text = result.StatusMessage;
        }
    }

    private async Task RunDownloadAndInstallUiAsync()
    {
        if (_downloading || _latestCheck?.LatestRelease == null)
        {
            return;
        }

        _downloading = true;
        _upgradeBtn.Enabled = false;
        _recheckBtn.Enabled = false;
        _downloadCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<(int Percent, string Status)>(p =>
            {
                if (IsDisposed)
                {
                    return;
                }

                int fillW = (int)Math.Round(_progressTrack.Width * Math.Clamp(p.Percent, 0, 100) / 100.0);
                _progressFill.Size = new Size(fillW, _progressTrack.Height);
                _statusLabel.ForeColor = ThemePalette.AccentHover;
                _statusLabel.Text = p.Status;
            });

            string downloadedExe = await _updater.DownloadAndVerifyInstallerAsync(
                _latestCheck.LatestRelease,
                progress,
                _downloadCts.Token);

            AppUpdateService.LaunchInPlaceOverwriteInstaller(downloadedExe);
            _statusLabel.ForeColor = ThemePalette.Success;
            _statusLabel.Text = "✓ 正在退出旧版并自动完成原地覆盖升级与重启…";

            Close();
            _requestGracefulAppCloseForUpgrade();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
            {
                _statusLabel.ForeColor = ThemePalette.Warning;
                _statusLabel.Text = "已取消下载更新。";
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _statusLabel.ForeColor = ThemePalette.Danger;
                _statusLabel.Text = "更新失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "在线更新失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _downloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            if (!IsDisposed)
            {
                _upgradeBtn.Enabled = _latestCheck?.LatestRelease?.SetupExeDownloadUrl != null;
                _recheckBtn.Enabled = true;
            }
        }
    }

    private static string FormatReleaseNotes(ReleaseUpdateInfo rel)
    {
        string dateLine = rel.PublishedAt.HasValue
            ? $"发布时间：{rel.PublishedAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}\r\n"
            : "";
        string notes = string.IsNullOrWhiteSpace(rel.ReleaseNotes)
            ? "（该版本暂无详细更新说明）"
            : rel.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", "\r\n").Trim();

        return $"{rel.Title} ({rel.TagName})\r\n{dateLine}{new string('─', 42)}\r\n{notes}";
    }
}
