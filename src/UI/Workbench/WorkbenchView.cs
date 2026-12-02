using System.ComponentModel;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

internal sealed class ViewportCanvas : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Bitmap? StaticImage { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<Rectangle>? ImageBoundsProvider { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<PaintEventArgs>? EditOverlayPainter { get; set; }

    public ViewportCanvas()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (StaticImage != null)
        {
            e.Graphics.DrawImage(StaticImage, ImageBoundsProvider?.Invoke() ?? ClientRectangle);
        }

        EditOverlayPainter?.Invoke(e);
        base.OnPaint(e);
    }
}

internal sealed class WorkbenchView : UserControl
{
    private readonly WorkbenchController _controller;
    private readonly ModernComboBox _profileBox = new() { Width = 136, Margin = new Padding(0, 2, 6, 0) };
    private readonly ModernButton _manageProfilesButton = ModernButton.Create("方案 ⋯", compact: true);
    private readonly ContextMenuStrip _profileMenu = new();
    private readonly ToolStripMenuItem _deleteProfileMenuItem;
    private readonly ModernButton _editToggle = ModernButton.Create("编辑按键", compact: true);
    private readonly ModernButton _saveToggle = ModernButton.Create("保存配置", compact: true);
    private readonly ModernButton _captureToggle = ModernButton.Create("开始游玩 · F8", primary: true, compact: true);
    private readonly ModernButton _viewFitButton = ModernButton.Create("适配", compact: true);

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
        Text = "实时串流 · F8 捕获/释放键鼠 · F1 视角锁定 · Alt 临时释放"
    };

    private readonly TableLayoutPanel _workspaceGrid;
    private readonly MappingToolboxPanel _toolbox = new();
    private readonly MappingInspectorPanel _inspector = new();
    private readonly ViewportCanvas _canvas = new() { Dock = DockStyle.Fill, BackColor = ThemePalette.Sidebar };
    private readonly ToolTip _viewHint = new();

    private readonly System.Windows.Forms.Timer _inputTimer = new() { Interval = 8 };
    private readonly System.Windows.Forms.Timer _healthTimer = new() { Interval = 250 };

    private LiveVideoSurface? _liveVideo;
    private MappingOverlayForm? _overlay;

    private MappingTargetKind _selectedTarget = MappingTargetKind.Wheel;
    private int _selectedBindingIndex = -1;
    private bool _recordingKey;
    private bool _syncingProfiles;
    private bool _fitQueued;

    private bool _draggingMarker;
    private bool _resizingWheel;
    private bool _panning;
    private Point _panStart;
    private PointF _panOrigin;
    private bool _normalPointerDown;
    private bool _cursorLocked;
    private Rectangle _lastClipRect;

    public WorkbenchController Controller => _controller;
    public Control CanvasControl => _canvas;
    public string PhysicalScreenText => _physicalScreenLabel.Text;
    public string StatusText => _statusLabel.Text;

    public WorkbenchView(WorkbenchController controller)
    {
        _controller = controller;
        Dock = DockStyle.Fill;
        BackColor = ThemePalette.Background;
        ForeColor = ThemePalette.Text;
        Font = Typography.Body;

        _canvas.ImageBoundsProvider = () => _controller.GetImageRect(_canvas.ClientSize);
        _canvas.EditOverlayPainter = PaintStaticEditOverlay;

        int ScaleDpi(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        // Use clean DockStyle layout (no nested AutoSize TableLayoutPanels that over-expand wrapped FlowLayoutPanels)
        var root = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Background,
            Padding = new Padding(ScaleDpi(14), ScaleDpi(10), ScaleDpi(14), ScaleDpi(8))
        };
        Controls.Add(root);

        // Profile menu (New / Rename / Delete) keeps the primary toolbar clean
        var newProfileItem = new ToolStripMenuItem("新建方案…", null, (_, _) => OnCreateProfileClicked());
        var renameProfileItem = new ToolStripMenuItem("重命名当前方案…", null, (_, _) => OnRenameProfileClicked());
        _deleteProfileMenuItem = new ToolStripMenuItem("删除当前方案", null, (_, _) => OnDeleteProfileClicked());
        _profileMenu.Items.AddRange([newProfileItem, renameProfileItem, new ToolStripSeparator(), _deleteProfileMenuItem]);
        ThemeApplier.Apply(_profileMenu);

        // Row 1: Primary controls
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(0, 0, 0, ScaleDpi(6)),
            Margin = Padding.Empty
        };

        _profileBox.Width = ScaleDpi(136);
        _manageProfilesButton.Margin = new Padding(0, 0, ScaleDpi(10), 0);
        _saveToggle.Visible = false;
        toolbar.Controls.AddRange([
            _profileBox,
            _manageProfilesButton,
            _editToggle,
            _saveToggle,
            _captureToggle
        ]);

        // Row 2: Compact rounded utility strip (DockStyle.Top wraps & auto-sizes height cleanly!)
        var utilities = new RoundedFlowPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FillColor = ThemePalette.Surface,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 8f,
            WrapContents = true,
            Padding = new Padding(ScaleDpi(6), ScaleDpi(4), ScaleDpi(6), ScaleDpi(4)),
            Margin = Padding.Empty
        };

        var connectBtn = CreateAsyncButton("连接", () => _controller.StartStreamAsync());
        var disconnectBtn = CreateAsyncButton("断开", async () =>
        {
            if (!_controller.IsSwiping)
            {
                await _controller.StopStreamAsync();
            }
        });
        var refreshBtn = CreateAsyncButton("刷新", () => _controller.RefreshPictureAsync());
        var swipeBtn = CreateAsyncButton("双指上滑", () => _controller.TwoFingerSwipeAsync());
        var wakeBtn = CreateAsyncButton("亮屏", () => SetPhysicalScreenUiAsync(true));
        var sleepBtn = CreateAsyncButton("关屏", () => SetPhysicalScreenUiAsync(false));

        var zoomOut = ModernButton.Create("−", compact: true);
        var zoomIn = ModernButton.Create("+", compact: true);
        zoomOut.AccessibleName = "缩小手机画面";
        zoomIn.AccessibleName = "放大手机画面";
        zoomOut.Click += (_, _) => _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom / 1.15f, CanvasCenter());
        zoomIn.Click += (_, _) => _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom * 1.15f, CanvasCenter());
        _viewFitButton.Click += (_, _) => _controller.FitViewport();
        _viewHint.SetToolTip(_viewFitButton, "恢复适配窗口；倍率相对适配大小。Ctrl＋滚轮缩放，中键拖动画面。");
        _viewHint.SetToolTip(_manageProfilesButton, "新建、重命名或删除游戏按键方案");

        utilities.Controls.AddRange([
            connectBtn, disconnectBtn, refreshBtn, swipeBtn,
            CreatePillSeparator(),
            wakeBtn, sleepBtn,
            CreatePillSeparator(),
            zoomOut, _viewFitButton, zoomIn
        ]);

        var headerGap = new Panel { Dock = DockStyle.Top, Height = ScaleDpi(8), BackColor = ThemePalette.Background };

        // Main 3-column workspace (Toolbox | Rounded Canvas Frame | Inspector)
        _workspaceGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        _workspaceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        _workspaceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _workspaceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        _workspaceGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var canvasFrame = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Divider,
            CornerRadius = 10f,
            Padding = new Padding(ScaleDpi(6)),
            Margin = Padding.Empty
        };
        canvasFrame.Controls.Add(_canvas);

        _workspaceGrid.Controls.Add(_toolbox, 0, 0);
        _workspaceGrid.Controls.Add(canvasFrame, 1, 0);
        _workspaceGrid.Controls.Add(_inspector, 2, 0);
        _workspaceGrid.SizeChanged += (_, _) => UpdateEditorColumnWidths();

        // Unified compact bottom bar: status hint left, physical screen badge right
        var bottomBar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = ScaleDpi(28),
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, ScaleDpi(4), 0, 0),
            Margin = Padding.Empty
        };
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottomBar.Controls.Add(_statusLabel, 0, 0);
        bottomBar.Controls.Add(_physicalScreenLabel, 1, 0);

        // Reverse z-order: Fill first, then Bottom, then Top from bottom-up (headerGap -> utilities -> toolbar)
        root.Controls.Add(_workspaceGrid);
        root.Controls.Add(bottomBar);
        root.Controls.Add(headerGap);
        root.Controls.Add(utilities);
        root.Controls.Add(toolbar);

        WireControllerEvents();
        WireToolbarEvents();
        WireToolboxAndInspectorEvents();
        WireCanvasEvents();

        _inputTimer.Tick += (_, _) => TickInput();
        _healthTimer.Tick += (_, _) => TickHealth();

        RefreshProfileCombo();
        SyncEditorPanels();
        ThemeApplier.Apply(this);
    }

    public void UpdatePhysicalScreenText(string text)
    {
        _physicalScreenLabel.Text = text;
    }

    public void BeginWindowChange()
    {
        if (_controller.IsSwiping)
        {
            return;
        }

        _controller.ExitPlayModeIfActive();
        ResetLocalPointerState();
    }

    public void SuspendPage()
    {
        _controller.SuspendPage();
        ResetLocalPointerState();
        _overlay?.Hide();
        FitLiveVideo();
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
            return;
        }

        var host = FindForm();
        if (host == null || host.IsDisposed)
        {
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

            _liveVideo.Update(image, new Rectangle(origin, screenBounds.Size), shouldShow);

            if (_overlay != null && !_overlay.IsDisposed)
            {
                _overlay.SyncBounds(screenBounds);
                if (shouldShow && !_overlay.Visible)
                {
                    _overlay.Show(host);
                    _overlay.RefreshOverlayVisual();
                }
                else if (!shouldShow && _overlay.Visible)
                {
                    _overlay.Hide();
                }
            }
        }
        catch (Exception e)
        {
            UiAsyncHelper.RunSafe(this, () => _controller.HandleDisconnectAsync("无法更新实时画面：" + e.Message));
        }
    }

    public void HandleKeyDown(KeyEventArgs e)
    {
        if (_recordingKey)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _recordingKey = false;
            if (e.KeyCode != Keys.Escape)
            {
                BindSelectedTouchKey(e.KeyCode);
            }
            else
            {
                SyncEditorPanels();
            }

            return;
        }

        if (e.KeyCode == Keys.F8 && !_controller.IsSwiping)
        {
            var next = _controller.Mode == WorkbenchMode.Play ? WorkbenchMode.Browse : WorkbenchMode.Play;
            _controller.TrySetMode(next, NativeMethods.IsKeyDown);
            e.Handled = true;
            e.SuppressKeyPress = true;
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
            var bmp = CreatePreviewBitmap(1920, 1080, "实时手机画面 · 离屏布局预览");
            _canvas.StaticImage = bmp;
            _controller.SetPreviewScreenSize(bmp.Size);
        }

        UpdatePhysicalScreenText("物理屏幕：已关闭 · 系统唤醒");
        _controller.TrySetMode(editing ? WorkbenchMode.Edit : WorkbenchMode.Browse, _ => false);
        _statusLabel.Text = editing
            ? "编辑 · 拖动控件定位，完成后收起编辑层。"
            : "实时串流 · F8 开始/停止游玩 · Esc 释放键鼠 · F1 锁定视角";
        InvalidateOverlays();
    }

    internal void PreviewRotate(bool landscape)
    {
        _controller.ApplyPendingOrientation(landscape ? 1 : 0);
        _canvas.StaticImage?.Dispose();
        var size = _controller.PhoneScreenSize;
        _canvas.StaticImage = CreatePreviewBitmap(size.Width, size.Height, "横竖屏布局预览");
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

    private void WireControllerEvents()
    {
        _controller.StatusChanged += text => UiAsyncHelper.MarshalToUi(this, () => _statusLabel.Text = text);
        _controller.ModeChanged += mode => UiAsyncHelper.MarshalToUi(this, () => OnModeChanged(mode));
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
            if (!_controller.IsSwiping)
            {
                _controller.ApplyPendingOrientation();
            }
        });
        _controller.ProfilesChanged += () => UiAsyncHelper.MarshalToUi(this, () =>
        {
            RefreshProfileCombo();
            SyncEditorPanels();
            InvalidateOverlays();
        });
    }

    private void WireToolbarEvents()
    {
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

            _selectedBindingIndex = -1;
            _selectedTarget = MappingTargetKind.Wheel;
            UpdateProfileActionButtons();
            SyncEditorPanels();
            InvalidateOverlays();
        };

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

        _captureToggle.Click += (_, _) =>
        {
            if (_controller.IsSwiping)
            {
                return;
            }

            var next = _controller.Mode == WorkbenchMode.Play ? WorkbenchMode.Browse : WorkbenchMode.Play;
            _controller.TrySetMode(next, NativeMethods.IsKeyDown);
        };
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

    private void WireToolboxAndInspectorEvents()
    {
        _toolbox.AddTouchRequested += () => AddTouchAt(null);
        _toolbox.SelectWheelRequested += () => SelectTarget(MappingTargetKind.Wheel);
        _toolbox.SelectAimRequested += () => SelectTarget(MappingTargetKind.Aim);
        _toolbox.TouchSelected += idx => SelectTarget(MappingTargetKind.Touch, idx);
        _toolbox.DeleteSelectedRequested += () =>
        {
            _controller.ExitPlayModeIfActive();
            if (_selectedBindingIndex >= 0 && _selectedBindingIndex < _controller.ActiveProfile.Bindings.Count)
            {
                _controller.ActiveProfile.Bindings.RemoveAt(_selectedBindingIndex);
                _selectedBindingIndex = -1;
                _selectedTarget = MappingTargetKind.Wheel;
                SyncEditorPanels();
                InvalidateOverlays();
            }
        };

        _inspector.PositionEdited += (x, y) =>
        {
            _controller.ExitPlayModeIfActive();
            ApplyNormalizedPosition(x, y);
            InvalidateOverlays();
        };
        _inspector.ActionNameEdited += name =>
        {
            if (_selectedBindingIndex < 0 || _selectedBindingIndex >= _controller.ActiveProfile.Bindings.Count)
            {
                return;
            }

            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Bindings[_selectedBindingIndex].Name = name;
            _toolbox.RefreshBindings(_controller.ActiveProfile, _selectedBindingIndex);
            InvalidateOverlays();
        };
        _inspector.StartKeyCaptureRequested += () =>
        {
            if (_selectedBindingIndex < 0)
            {
                return;
            }

            _recordingKey = true;
            _inspector.ShowRecordingPrompt();
        };
        _inspector.QuickBindKeyRequested += BindSelectedTouchKey;
        _inspector.WheelRadiusEdited += radius =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Radius = radius;
            InvalidateOverlays();
        };
        _inspector.FpsModeEdited += fps =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Fps = fps;
            InvalidateOverlays();
        };
        _inspector.SensitivityEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.Sensitivity = value;
        };
        _inspector.VerticalSensitivityEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.VerticalSensitivity = value;
        };
        _inspector.LookRangeEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.LookRange = value;
        };
        _inspector.InvertYEdited += value =>
        {
            _controller.ExitPlayModeIfActive();
            _controller.ActiveProfile.InvertY = value;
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
        _workspaceGrid.Layout += (_, _) => QueueFitLive();
        VisibleChanged += (_, _) => FitLiveVideo();

        _canvas.MouseDown += (_, e) => HandleSurfacePointerDown(_canvas, e);
        _canvas.MouseMove += (_, e) => HandleSurfacePointerMove(e);
        _canvas.MouseUp += (_, e) => HandleSurfacePointerUp(_canvas, e);
        _canvas.MouseDoubleClick += (_, e) => HandleSurfaceDoubleClick(e);
        _canvas.MouseWheel += (_, e) => HandleSurfaceWheel(e);
        _canvas.MouseCaptureChanged += (_, _) => HandleSurfaceCaptureChanged(_canvas);
    }

    private void OnVideoAttached()
    {
        var host = FindForm();
        if (host == null || _controller.VideoWindowHandle == IntPtr.Zero)
        {
            return;
        }

        _liveVideo?.Dispose();
        _liveVideo = new LiveVideoSurface(host.Handle, _controller.VideoWindowHandle);
        AttachOverlayForHost(host);

        _controller.InputEngine.SyncEdgeStates(NativeMethods.IsKeyDown);
        _inputTimer.Start();
        _healthTimer.Start();
        FitLiveVideo();
    }

    private void AttachOverlayForHost(Form host)
    {
        _overlay?.Close();
        _overlay?.Dispose();

        _overlay = new MappingOverlayForm
        {
            Owner = host,
            Bounds = _canvas.RectangleToScreen(_canvas.ClientRectangle),
            RenderOverlay = (g, _, dpi) =>
            {
                if (_controller.Mode == WorkbenchMode.Edit)
                {
                    MappingOverlayRenderer.Draw(
                        g,
                        _controller.GetImageRect(_canvas.ClientSize),
                        _controller.ActiveProfile,
                        _selectedTarget,
                        _selectedBindingIndex,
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
            surface.Activate();
            HandleSurfacePointerDown(surface, e);
        });
        surface.PointerMove = e => RunPointerAction(() => HandleSurfacePointerMove(e));
        surface.PointerUp = e => RunPointerAction(() => HandleSurfacePointerUp(surface, e));
        surface.PointerDoubleClick = e => RunPointerAction(() => HandleSurfaceDoubleClick(e));
        surface.PointerWheel = HandleSurfaceWheel;
        surface.MouseCaptureChanged += (_, _) => RunPointerAction(() => HandleSurfaceCaptureChanged(surface));
    }

    private void OnSessionStopped()
    {
        _inputTimer.Stop();
        _healthTimer.Stop();
        ResetLocalPointerState();

        if (_overlay != null)
        {
            _overlay.Close();
            _overlay.Dispose();
            _overlay = null;
        }

        _liveVideo?.Dispose();
        _liveVideo = null;
        InvalidateOverlays();
    }

    private void OnModeChanged(WorkbenchMode mode)
    {
        ResetLocalPointerState();
        bool editing = mode == WorkbenchMode.Edit;

        _toolbox.Visible = editing;
        _inspector.Visible = editing;
        UpdateEditorColumnWidths();

        _editToggle.Text = editing ? "完成编辑" : "编辑按键";
        _editToggle.Selected = editing;
        _editToggle.Invalidate();

        _saveToggle.Visible = editing;
        _captureToggle.Text = mode == WorkbenchMode.Play ? "停止游玩 · F8" : "开始游玩 · F8";
        _captureToggle.Invalidate();

        _overlay?.SetMode(mode);
        if (mode == WorkbenchMode.Play && _overlay != null && !_overlay.IsDisposed)
        {
            _overlay.Activate();
        }

        InvalidateOverlays();
        FitLiveVideo();
    }

    private void UpdateEditorColumnWidths()
    {
        bool editing = _controller.Mode == WorkbenchMode.Edit;
        if (!editing)
        {
            _workspaceGrid.ColumnStyles[0].Width = 0;
            _workspaceGrid.ColumnStyles[2].Width = 0;
            return;
        }

        float scale = DeviceDpi / 96f;
        int avail = Math.Max(400, _workspaceGrid.ClientSize.Width);

        // Always keep >= 50% width for the center live phone canvas even in compact windows.
        int idealToolbox = (int)Math.Round(162 * scale);
        int idealInspector = (int)Math.Round(216 * scale);
        int maxToolbox = Math.Max((int)Math.Round(120 * scale), (int)(avail * 0.22f));
        int maxInspector = Math.Max((int)Math.Round(164 * scale), (int)(avail * 0.27f));

        _workspaceGrid.ColumnStyles[0].Width = Math.Min(idealToolbox, maxToolbox);
        _workspaceGrid.ColumnStyles[2].Width = Math.Min(idealInspector, maxInspector);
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
        if (_controller.IsSwiping)
        {
            return;
        }

        if (e.Button == MouseButtons.Middle)
        {
            BeginWindowChange();
            _panning = true;
            _panStart = e.Location;
            _panOrigin = _controller.ViewPan;
            surface.Capture = true;
            return;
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

            var hit = MappingOverlayRenderer.HitTest(
                e.Location,
                _controller.GetImageRect(_canvas.ClientSize),
                _controller.ActiveProfile,
                DeviceDpi);

            if (!hit.IsHit)
            {
                return;
            }

            SelectTarget(hit.Target, hit.BindingIndex);
            _resizingWheel = hit.IsWheelResizeHandle;
            _draggingMarker = true;
            surface.Capture = true;
            return;
        }

        bool directAllowed = _controller.Mode == WorkbenchMode.Browse ||
                             (_controller.Mode == WorkbenchMode.Play &&
                              (!_inspector.LockMouseChecked || NativeMethods.IsKeyDown(Keys.Menu)));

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
            var nextPan = new PointF(_panOrigin.X + e.X - _panStart.X, _panOrigin.Y + e.Y - _panStart.Y);
            _controller.SetPan(_canvas.ClientSize, nextPan);
            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit && _draggingMarker)
        {
            var imageRect = _controller.GetImageRect(_canvas.ClientSize);
            if (_resizingWheel && !imageRect.IsEmpty)
            {
                float wheelX = imageRect.X + _controller.ActiveProfile.WheelX * imageRect.Width;
                float radius = Math.Clamp(Math.Abs(e.X - wheelX) / imageRect.Height, 0.01f, 0.25f);
                _controller.ActiveProfile.Radius = radius;
                SyncEditorPanels();
                InvalidateOverlays();
            }
            else
            {
                PlaceSelectedMarkerAt(e.Location);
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
            _panning = false;
            surface.Capture = false;
            return;
        }

        if (_controller.Mode == WorkbenchMode.Edit && _draggingMarker)
        {
            _draggingMarker = false;
            _resizingWheel = false;
            surface.Capture = false;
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
        if (_controller.Mode != WorkbenchMode.Edit)
        {
            return;
        }

        var imageRect = _controller.GetImageRect(_canvas.ClientSize);
        if (!imageRect.Contains(e.Location))
        {
            return;
        }

        AddTouchAt(e.Location);
    }

    private void HandleSurfaceWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0)
        {
            _controller.ZoomAt(_canvas.ClientSize, _controller.ViewZoom * MathF.Pow(1.15f, e.Delta / 120f), e.Location);
        }
    }

    private void HandleSurfaceCaptureChanged(Control surface)
    {
        if (!surface.Capture)
        {
            _panning = false;
            _draggingMarker = false;
            _resizingWheel = false;
            if (_normalPointerDown)
            {
                _normalPointerDown = false;
                _controller.SendDirectTouch(InputMapperEngine.NormalPointerId, Point.Empty, down: false);
            }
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

        _controller.ApplyPendingOrientation();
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
            bool focused = _overlay != null &&
                           !_overlay.IsDisposed &&
                           host != null &&
                           InputMapperEngine.IsInputFocused(
                               NativeMethods.GetForegroundWindow(),
                               _overlay.Handle,
                               host.Handle,
                               _normalPointerDown);

            Rectangle screenClip = GetVisibleVideoScreenRect();
            Point lockCenter = screenClip.IsEmpty
                ? Point.Empty
                : new Point(screenClip.Left + screenClip.Width / 2, screenClip.Top + screenClip.Height / 2);

            Point mouseDelta = Point.Empty;
            if (_controller.Mode == WorkbenchMode.Play && _cursorLocked && !screenClip.IsEmpty)
            {
                var pos = Cursor.Position;
                mouseDelta = new Point(pos.X - lockCenter.X, pos.Y - lockCenter.Y);
            }

            var output = _controller.InputEngine.Step(
                isPlayMode: _controller.Mode == WorkbenchMode.Play,
                isFocused: focused,
                isNormalPointerDragging: _normalPointerDown,
                lockMouse: _inspector.LockMouseChecked,
                mouseDelta: mouseDelta,
                screen: _controller.PhoneScreenSize,
                profile: _controller.ActiveProfile,
                isKeyDown: NativeMethods.IsKeyDown);

            if (output.Commands.Count > 0)
            {
                _controller.DispatchCommands(output.Commands);
            }

            if (output.RequestedLockMouse.HasValue)
            {
                _inspector.LockMouseChecked = output.RequestedLockMouse.Value;
            }

            if (output.RequestedMode.HasValue)
            {
                _controller.TrySetMode(output.RequestedMode.Value, NativeMethods.IsKeyDown);
                return;
            }

            if (output.LockCursor && !screenClip.IsEmpty)
            {
                SetCursorLock(true, screenClip);
                if (output.RecenterCursor)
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

    private void AddTouchAt(Point? canvasLocation)
    {
        _controller.ExitPlayModeIfActive();
        var profile = _controller.ActiveProfile;
        if (profile.Bindings.Count >= GameProfile.MaxBindings)
        {
            _statusLabel.Text = "最多 8 个触点。";
            return;
        }

        float normX = 0.5f;
        float normY = 0.5f;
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

        profile.Bindings.Add(new TouchBinding
        {
            Name = "触点 " + (profile.Bindings.Count + 1),
            Key = profile.PickAvailableKey(),
            X = normX,
            Y = normY
        });

        SelectTarget(MappingTargetKind.Touch, profile.Bindings.Count - 1);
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
            _controller.ExitPlayModeIfActive();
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

    private void PlaceSelectedMarkerAt(Point canvasLocation)
    {
        var normalized = ViewportMath.CanvasToNormalized(
            canvasLocation,
            _canvas.ClientRectangle,
            _controller.GetImageRect(_canvas.ClientSize));
        if (!normalized.HasValue)
        {
            return;
        }

        ApplyNormalizedPosition(normalized.Value.X, normalized.Value.Y);
        SyncEditorPanels();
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
        _toolbox.RefreshBindings(_controller.ActiveProfile, _selectedBindingIndex);
        _inspector.Sync(_controller.ActiveProfile, _selectedTarget, _selectedBindingIndex);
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

    private void PaintStaticEditOverlay(PaintEventArgs e)
    {
        if (!_controller.IsStreaming && _controller.Mode == WorkbenchMode.Edit)
        {
            MappingOverlayRenderer.Draw(
                e.Graphics,
                _controller.GetImageRect(_canvas.ClientSize),
                _controller.ActiveProfile,
                _selectedTarget,
                _selectedBindingIndex,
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

    private void SetCursorLock(bool locked, Rectangle clipRect)
    {
        if (locked)
        {
            if (!_cursorLocked || _lastClipRect != clipRect)
            {
                Cursor.Clip = clipRect;
                _lastClipRect = clipRect;
            }

            if (!_cursorLocked)
            {
                Cursor.Hide();
                _cursorLocked = true;
            }
        }
        else if (_cursorLocked)
        {
            Cursor.Clip = Rectangle.Empty;
            Cursor.Show();
            _cursorLocked = false;
            _lastClipRect = Rectangle.Empty;
        }
    }

    private void ResetLocalPointerState()
    {
        _normalPointerDown = false;
        _panning = false;
        _draggingMarker = false;
        _resizingWheel = false;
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
        Margin = new Padding(2, 4, 6, 0)
    };

    private static Bitmap CreatePreviewBitmap(int width, int height, string text)
    {
        var image = new Bitmap(Math.Max(1, width), Math.Max(1, height));
        using var g = Graphics.FromImage(image);
        g.Clear(Color.FromArgb(18, 20, 25));
        using var font = new Font("Microsoft YaHei UI", 24f);
        using var brush = new SolidBrush(ThemePalette.Muted);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, new RectangleF(0, 0, width, height), format);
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
            ResetLocalPointerState();
            _overlay?.Close();
            _overlay?.Dispose();
            _liveVideo?.Dispose();
            _canvas.StaticImage?.Dispose();
            _canvas.StaticImage = null;
            _profileMenu.Dispose();
            _viewHint.Dispose();
        }

        base.Dispose(disposing);
    }
}
