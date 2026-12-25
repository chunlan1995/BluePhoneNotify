using System.Diagnostics;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.DeviceTools;

internal sealed class DeviceToolsView : UserControl
{
    private static readonly (string Key, string ShortTitle)[] MetricTileLayout =
    [
        ("电量", "电量"),
        ("充电状态", "充电状态"),
        ("电池温度", "电池温度"),
        ("温控状态", "温控状态"),
        ("CPU 最高传感器", "CPU 最高"),
        ("GPU 最高传感器", "GPU 最高"),
        ("内存", "可用内存"),
        ("共享存储", "共享存储")
    ];

    private readonly DeviceToolsService _service;
    private readonly bool _previewMode;
    private readonly ToolTip _toolTip = new();

    private readonly Label _notice = new()
    {
        AutoSize = true,
        Font = Typography.Small,
        ForeColor = ThemePalette.TextSecondary,
        MaximumSize = new Size(850, 0),
        Text = "连接一台 USB 手机后刷新设备状态。"
    };
    private readonly Label _connection = new()
    {
        AutoSize = true,
        ForeColor = ThemePalette.Muted,
        Font = Typography.Caption
    };
    private readonly Dictionary<string, Label> _metricLabels = new(StringComparer.Ordinal);
    private readonly ModernSearchBox _pathBox = new()
    {
        PrefixIcon = "▸",
        QueryText = "/sdcard/Download",
        PlaceholderText = "/sdcard/Download",
        Dock = DockStyle.Fill
    };
    private readonly ListBox _fileList = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        BackColor = ThemePalette.Sidebar,
        ForeColor = ThemePalette.Text,
        IntegralHeight = false,
        ItemHeight = 30,
        DrawMode = DrawMode.OwnerDrawFixed
    };
    private readonly ModernButton _recordButton = ModernButton.Create("开始录屏", compact: true);
    private readonly ModernButton _cancelButton = ModernButton.Create("取消传输", compact: true);
    private readonly ModernButton _refreshButton = ModernButton.Create("刷新", compact: true);
    private readonly ProgressBar _progress = new()
    {
        Dock = DockStyle.Fill,
        Style = ProgressBarStyle.Marquee,
        Visible = false
    };
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 5000 };

    private string? _listedSerial;
    private CancellationTokenSource? _activeTransferCts;
    private PhoneRecordingSession? _recording;
    private bool _polling;

    public bool IsBusy => _activeTransferCts != null;
    public bool IsRecording => _recording != null;

    public DeviceToolsView(DeviceToolsService service, bool previewMode = false)
    {
        _service = service;
        _previewMode = previewMode;

        Dock = DockStyle.Fill;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        Font = Typography.Body;

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);
        Padding = new Padding(ScaleDpi(20), ScaleDpi(16), ScaleDpi(20), ScaleDpi(12));

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Margin = Padding.Empty
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++)
        {
            root.RowStyles.Add(new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
        }

        Controls.Add(root);

        // Row 0: Responsive single-row header (never wraps title into vertical characters at 850px compact!)
        var headerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, ScaleDpi(8)),
            Padding = Padding.Empty
        };

        headerFlow.Controls.Add(new Label
        {
            Text = "设备与文件",
            AutoSize = true,
            Font = Typography.ToolbarTitle,
            Margin = new Padding(0, ScaleDpi(2), ScaleDpi(14), ScaleDpi(4))
        });

        headerFlow.Controls.Add(_refreshButton);
        AddAsyncButton(headerFlow, "截图", () => RunTransferAsync(async (serial, ct) =>
        {
            string file = await _service.CaptureScreenshotAsync(serial, ct);
            _notice.Text = "截图已保存：" + file;
        }), primary: true);
        headerFlow.Controls.Add(_recordButton);
        var openCapturesBtn = AddAsyncButton(headerFlow, "媒体目录", () =>
        {
            Process.Start(new ProcessStartInfo(_service.CapturesDirectory) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        openCapturesBtn.Margin = Padding.Empty;
        root.Controls.Add(headerFlow, 0, 0);

        // Row 1: 8 sleek rounded metric cards
        var stats = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, ScaleDpi(10))
        };
        for (int i = 0; i < 4; i++)
        {
            stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        }

        int tileHeight = ScaleDpi(58);
        int tileIndex = 0;
        foreach (var (key, shortTitle) in MetricTileLayout)
        {
            Color tileAccent = tileIndex switch
            {
                0 or 1 => ThemePalette.Success,
                2 or 3 => ThemePalette.Warning,
                4 or 5 => Color.FromArgb(56, 189, 248),
                _ => ThemePalette.Accent
            };
            tileIndex++;

            var cell = new RoundedPanel
            {
                Dock = DockStyle.Fill,
                Height = tileHeight,
                Margin = new Padding(0, 0, ScaleDpi(6), ScaleDpi(6)),
                Padding = new Padding(ScaleDpi(10), ScaleDpi(7), ScaleDpi(8), ScaleDpi(5)),
                FillColor = ThemePalette.Surface,
                BorderColor = ThemePalette.BorderSubtle,
                TopAccentColor = Color.FromArgb(145, tileAccent),
                CornerRadius = 8f
            };
            var title = new Label
            {
                Text = shortTitle,
                Dock = DockStyle.Top,
                Height = ScaleDpi(18),
                ForeColor = ThemePalette.Muted,
                BackColor = ThemePalette.Surface,
                Font = Typography.Caption,
                AutoEllipsis = true
            };
            var value = new Label
            {
                Text = "—",
                Dock = DockStyle.Fill,
                ForeColor = ThemePalette.Text,
                BackColor = ThemePalette.Surface,
                Font = Typography.MetricValue,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            if (key != shortTitle)
            {
                _toolTip.SetToolTip(title, key);
                _toolTip.SetToolTip(cell, key);
            }

            cell.Controls.Add(value);
            cell.Controls.Add(title);
            _metricLabels[key] = value;
            stats.Controls.Add(cell);
        }

        root.Controls.Add(stats, 0, 1);

        // Row 2: Section label
        root.Controls.Add(new Label
        {
            Text = "共享文件（/sdcard · 双击进入目录，选中下载）",
            AutoSize = true,
            Font = Typography.Caption,
            ForeColor = ThemePalette.Muted,
            Margin = new Padding(2, 0, 0, ScaleDpi(5))
        }, 0, 2);

        // Row 3: Rounded address bar
        var address = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, ScaleDpi(6))
        };
        address.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        address.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pathBox.Height = ScaleDpi(32);
        _pathBox.Margin = new Padding(0, 0, ScaleDpi(6), 0);
        address.Controls.Add(_pathBox, 0, 0);

        var goButton = ModernButton.Create("打开路径", compact: true);
        goButton.Margin = Padding.Empty;
        goButton.Click += (_, _) => UiAsyncHelper.RunSafe(this, () => BrowseAsync(_pathBox.QueryText), SetNoticeFromError);
        address.Controls.Add(goButton, 1, 0);
        root.Controls.Add(address, 0, 3);

        // Row 4: Rounded file browser frame (always stretches cleanly!)
        var listFrame = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            Padding = new Padding(ScaleDpi(4)),
            Margin = Padding.Empty
        };
        _fileList.ItemHeight = ScaleDpi(28);
        _fileList.DrawItem += OnDrawFileItem;
        listFrame.Controls.Add(_fileList);
        root.Controls.Add(listFrame, 0, 4);

        // Row 5: Transfer actions
        var transfer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(0, ScaleDpi(8), 0, ScaleDpi(4)),
            Margin = Padding.Empty
        };
        AddAsyncButton(transfer, "上一级", async () =>
        {
            string current = AndroidPathRules.ValidateSharedPath(_pathBox.QueryText);
            string parent = current == "/sdcard" ? current : current[..current.LastIndexOf('/')];
            await BrowseAsync(parent);
        });
        AddAsyncButton(transfer, "刷新文件", () => BrowseAsync(_pathBox.QueryText));
        AddAsyncButton(transfer, "上传文件", UploadAsync);
        AddAsyncButton(transfer, "下载选中", DownloadAsync, primary: true);
        _cancelButton.Enabled = false;
        _cancelButton.Click += (_, _) =>
        {
            try { _activeTransferCts?.Cancel(); } catch (ObjectDisposedException) { }
        };
        transfer.Controls.Add(_cancelButton);
        root.Controls.Add(transfer, 0, 5);

        // Row 6: Feedback & progress
        var feedback = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty
        };
        feedback.RowStyles.Add(new RowStyle(SizeType.Absolute, 4));
        feedback.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        feedback.Controls.Add(_progress, 0, 0);
        feedback.Controls.Add(_notice, 0, 1);
        feedback.Controls.Add(_connection, 0, 2);
        root.Controls.Add(feedback, 0, 6);

        root.SizeChanged += (_, _) =>
        {
            var max = new Size(Math.Max(100, root.ClientSize.Width - 8), 0);
            _notice.MaximumSize = max;
            _connection.MaximumSize = max;
        };

        _fileList.DoubleClick += (_, _) =>
        {
            if (_fileList.SelectedItem is PhoneFile file && file.IsDirectory)
            {
                UiAsyncHelper.RunSafe(this, () => BrowseAsync(file.Path), SetNoticeFromError);
            }
        };
        _pathBox.InputKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                UiAsyncHelper.RunSafe(this, () => BrowseAsync(_pathBox.QueryText), SetNoticeFromError);
            }
        };
        _refreshButton.Click += (_, _) => UiAsyncHelper.RunSafe(this, RefreshStatusAsync, SetNoticeFromError);
        _recordButton.Click += (_, _) => UiAsyncHelper.RunSafe(this, ToggleRecordingAsync, SetNoticeFromError);
        _pollTimer.Tick += (_, _) => UiAsyncHelper.RunSafe(this, RefreshStatusAsync);
        VisibleChanged += (_, _) =>
        {
            if (Visible && !_previewMode)
            {
                _pollTimer.Start();
                UiAsyncHelper.RunSafe(this, RefreshStatusAsync);
            }
            else
            {
                _pollTimer.Stop();
            }
        };

        ThemeApplier.Apply(this);
        _fileList.BackColor = ThemePalette.Sidebar;
        _fileList.ForeColor = ThemePalette.Text;
    }

    public async Task FinishRecordingAsync()
    {
        var session = _recording;
        if (session == null)
        {
            return;
        }

        _recordButton.Enabled = false;
        _notice.Text = "正在结束录屏并保存到电脑…";
        try
        {
            await session.StopAsync();
            if (!IsDisposed)
            {
                _notice.Text = "录屏已保存：" + session.LocalPath;
            }
        }
        catch (Exception e)
        {
            if (!IsDisposed)
            {
                _notice.Text = "录屏：" + e.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_recording, session))
            {
                _recording = null;
            }

            if (!IsDisposed)
            {
                _recordButton.Text = "开始录屏";
                _recordButton.Selected = false;
                _recordButton.Enabled = true;
            }
        }
    }

    public void PopulatePreview()
    {
        var sample = DeviceStatusParser.Parse(
            "level: 90\nstatus: 2\ntemperature: 291",
            "Thermal Status: 0\nTemperature{mValue=45.1, mType=0, mName=CPU0}",
            "Total RAM: 12,000,000K\nFree RAM: 6,000,000K",
            "/dev/fuse 220G 83G 137G 38% /storage/emulated");

        foreach (var pair in _metricLabels)
        {
            pair.Value.Text = FormatMetricTileValue(pair.Key, sample.Values[pair.Key]);
        }

        _fileList.Items.Clear();
        _fileList.Items.AddRange([
            new PhoneFile("/sdcard/Download/演示目录", true),
            new PhoneFile("/sdcard/Download/示例文档.pdf", false)
        ]);
        _notice.Text = "预览 · 数据为模拟值";
    }

    private void OnDrawFileItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _fileList.Items.Count)
        {
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(selected ? ThemePalette.AccentSoft : ThemePalette.Sidebar);
        e.Graphics.FillRectangle(bg, e.Bounds);

        if (selected)
        {
            using var bar = new SolidBrush(ThemePalette.Accent);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 3, 3, Math.Max(4, e.Bounds.Height - 6));
        }

        var item = _fileList.Items[e.Index];
        bool isDir = item is PhoneFile f && f.IsDirectory;
        string badge = isDir ? "目录" : "文件";
        Color badgeCol = isDir ? ThemePalette.Accent : ThemePalette.Muted;

        float scale = DeviceDpi / 96f;
        int badgeW = (int)Math.Round(34 * scale);
        int badgeH = Math.Max(14, e.Bounds.Height - (int)Math.Round(10 * scale));
        var badgeRect = new RectangleF(e.Bounds.X + 8, e.Bounds.Y + (e.Bounds.Height - badgeH) / 2f, badgeW, badgeH);
        using (var path = ThemeApplier.CreateRoundedRect(badgeRect, 4f * scale))
        using (var fill = new SolidBrush(Color.FromArgb(isDir ? 42 : 24, badgeCol)))
        using (var pen = new Pen(Color.FromArgb(isDir ? 110 : 70, badgeCol), 1f))
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            e.Graphics,
            badge,
            Typography.Caption,
            Rectangle.Round(badgeRect),
            isDir ? ThemePalette.AccentHover : ThemePalette.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        string displayName = item is PhoneFile pf ? pf.Name : (item?.ToString() ?? "");
        int textLeft = e.Bounds.X + 14 + badgeW;
        var textRect = new Rectangle(textLeft, e.Bounds.Y, Math.Max(1, e.Bounds.Right - textLeft - 8), e.Bounds.Height);
        TextRenderer.DrawText(
            e.Graphics,
            displayName,
            isDir ? Typography.BodyBold : Typography.Body,
            textRect,
            isDir ? ThemePalette.Text : ThemePalette.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static string FormatMetricTileValue(string key, string rawValue) =>
        key is "内存" or "共享存储" && rawValue.StartsWith("可用 ", StringComparison.Ordinal)
            ? rawValue["可用 ".Length..]
            : rawValue;

    private ModernButton AddAsyncButton(Control container, string text, Func<Task> action, bool primary = false)
    {
        var button = ModernButton.Create(text, primary: primary, compact: true);
        button.Click += (_, _) => UiAsyncHelper.RunSafe(this, action, SetNoticeFromError);
        container.Controls.Add(button);
        return button;
    }

    private void SetNoticeFromError(Exception e)
    {
        if (!IsDisposed)
        {
            _notice.Text = e.Message;
        }
    }

    private async Task RunTransferAsync(Func<string, CancellationToken, Task> action)
    {
        if (IsBusy)
        {
            _notice.Text = "请等待当前操作完成，或取消传输。";
            return;
        }

        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        _activeTransferCts = cts;
        _cancelButton.Enabled = true;
        _progress.Visible = true;
        _notice.Text = "正在处理…";

        try
        {
            string serial = await _service.GetSingleDeviceAsync(cts.Token);
            await action(serial, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
            {
                _notice.Text = "操作已取消；手机上未完成的上传文件可能需要手动清理。";
            }
        }
        catch (Exception e)
        {
            if (!IsDisposed)
            {
                _notice.Text = "操作失败：" + e.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_activeTransferCts, cts))
            {
                _activeTransferCts = null;
            }

            cts.Dispose();
            if (!IsDisposed)
            {
                _cancelButton.Enabled = false;
                _progress.Visible = false;
            }
        }
    }

    private async Task RefreshStatusAsync()
    {
        if (_polling || _previewMode || IsDisposed)
        {
            return;
        }

        _polling = true;
        _refreshButton.Enabled = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string serial = await _service.GetSingleDeviceAsync(timeout.Token);
            var metrics = await _service.ReadStatusAsync(serial, timeout.Token);
            if (IsDisposed)
            {
                return;
            }

            if (metrics.IsAllMissing)
            {
                throw new IOException("设备未返回状态，请检查 USB 连接。");
            }

            foreach (var pair in _metricLabels)
            {
                pair.Value.Text = FormatMetricTileValue(pair.Key, metrics.Values[pair.Key]);
            }

            _connection.Text = $"已连接 · {serial} · 更新于 {DateTime.Now:HH:mm:ss} · 温度为系统上报值";
        }
        catch (Exception e)
        {
            if (!IsDisposed)
            {
                foreach (var label in _metricLabels.Values)
                {
                    label.Text = "—";
                }

                _connection.Text = "状态读取失败：" + e.Message;
            }
        }
        finally
        {
            _polling = false;
            if (!IsDisposed)
            {
                _refreshButton.Enabled = true;
            }
        }
    }

    private Task BrowseAsync(string directory) =>
        RunTransferAsync(async (serial, ct) =>
        {
            var list = await _service.ListFilesAsync(serial, directory, ct);
            if (IsDisposed)
            {
                return;
            }

            _fileList.Items.Clear();
            _listedSerial = serial;
            _fileList.Items.AddRange(list.Cast<object>().ToArray());
            _pathBox.QueryText = AndroidPathRules.ValidateSharedPath(directory);
            _notice.Text = $"共 {list.Count} 项 · {_pathBox.QueryText}";
        });

    private async Task UploadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        string targetDirectory = AndroidPathRules.ValidateSharedPath(_pathBox.QueryText);
        using var dialog = new OpenFileDialog { Title = "选择上传到当前手机目录的文件" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await RunTransferAsync(async (serial, ct) =>
        {
            string remote = await _service.PushFileAsync(serial, dialog.FileName, targetDirectory, ct);
            var list = await _service.ListFilesAsync(serial, targetDirectory, ct);
            if (IsDisposed)
            {
                return;
            }

            _fileList.Items.Clear();
            _listedSerial = serial;
            _fileList.Items.AddRange(list.Cast<object>().ToArray());
            _fileList.SelectedItem = list.FirstOrDefault(f => f.Path == remote);
            _notice.Text = "已上传：" + remote;
        });
    }

    private async Task DownloadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (_fileList.SelectedItem is not PhoneFile file || file.IsDirectory)
        {
            _notice.Text = "请先选择一个文件。";
            return;
        }

        using var dialog = new SaveFileDialog
        {
            FileName = file.Name,
            Title = "保存手机文件",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await RunTransferAsync(async (serial, ct) =>
        {
            if (!string.Equals(serial, _listedSerial, StringComparison.Ordinal))
            {
                throw new IOException("手机已切换，请先刷新文件列表。");
            }

            await _service.PullFileAsync(serial, file.Path, dialog.FileName, ct);
            if (!IsDisposed)
            {
                _notice.Text = "已下载：" + dialog.FileName;
            }
        });
    }

    private async Task ToggleRecordingAsync()
    {
        if (IsRecording)
        {
            await FinishRecordingAsync();
            return;
        }

        if (IsBusy)
        {
            _notice.Text = "当前操作完成后再开始录屏。";
            return;
        }

        _recordButton.Enabled = false;
        try
        {
            string serial = await _service.GetSingleDeviceAsync();
            var session = await _service.StartRecordingAsync(serial);
            _recording = session;
            _recordButton.Text = "停止并保存";
            _recordButton.Selected = true;
            _notice.Text = "正在录屏 · 无声，最长 180 秒；停止后自动保存到电脑。";
            UiAsyncHelper.RunSafe(this, () => ObserveRecordingAsync(session));
        }
        catch (Exception e)
        {
            _notice.Text = "无法开始录屏：" + e.Message;
        }
        finally
        {
            if (!IsDisposed)
            {
                _recordButton.Enabled = true;
            }
        }
    }

    private async Task ObserveRecordingAsync(PhoneRecordingSession session)
    {
        try
        {
            await session.Completion;
            if (!IsDisposed && ReferenceEquals(_recording, session))
            {
                _notice.Text = "录屏已保存：" + session.LocalPath;
            }
        }
        catch (Exception e)
        {
            if (!IsDisposed && ReferenceEquals(_recording, session))
            {
                _notice.Text = "录屏保存失败：" + e.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_recording, session))
            {
                _recording = null;
                if (!IsDisposed)
                {
                    _recordButton.Text = "开始录屏";
                    _recordButton.Selected = false;
                    _recordButton.Enabled = true;
                }
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
            _toolTip.Dispose();
            try { _activeTransferCts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        base.Dispose(disposing);
    }
}
