using System.ComponentModel;
using PhoneNotify.Domain;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

internal sealed class MappingToolboxPanel : FlowLayoutPanel
{
    private readonly ListBox _bindingsList;
    private readonly List<Control> _fullWidthControls = [];
    private bool _syncing;

    public event Action? AddTouchRequested;
    public event Action? SelectWheelRequested;
    public event Action? SelectAimRequested;
    public event Action<int>? TouchSelected;
    public event Action? DeleteSelectedRequested;

    public MappingToolboxPanel()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        BackColor = ThemePalette.Background;
        Padding = new Padding(0, 2, 8, 4);
        Visible = false;

        Controls.Add(CreateCaption("添加 / 选择"));
        Controls.Add(TrackButton("⊕  新增触点", () => AddTouchRequested?.Invoke()));
        Controls.Add(TrackButton("✥  WASD 轮盘", () => SelectWheelRequested?.Invoke()));
        Controls.Add(TrackButton("◎  鼠标视角", () => SelectAimRequested?.Invoke()));
        Controls.Add(CreateCaption("触点图层"));

        _bindingsList = new ListBox
        {
            Dock = DockStyle.None,
            Size = new Size(140, 210),
            BackColor = ThemePalette.Sidebar,
            ForeColor = ThemePalette.Text,
            BorderStyle = BorderStyle.None,
            ItemHeight = 32,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            Margin = new Padding(0, 0, 0, 8)
        };
        _bindingsList.DrawItem += OnDrawBindingItem;
        _bindingsList.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing && _bindingsList.SelectedIndex >= 0)
            {
                TouchSelected?.Invoke(_bindingsList.SelectedIndex);
            }
        };

        _fullWidthControls.Add(_bindingsList);
        Controls.Add(_bindingsList);
        Controls.Add(TrackButton("删除选中触点", () => DeleteSelectedRequested?.Invoke()));

        ClientSizeChanged += (_, _) => FitControlWidths();
    }

    public void RefreshBindings(GameProfile profile, int selectedIndex)
    {
        _syncing = true;
        try
        {
            _bindingsList.Items.Clear();
            foreach (var binding in profile.Bindings)
            {
                _bindingsList.Items.Add($"{binding.Name} · {GameProfile.FormatKeyLabel(binding.Key)}");
            }

            _bindingsList.SelectedIndex = selectedIndex >= 0 && selectedIndex < _bindingsList.Items.Count
                ? selectedIndex
                : -1;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void FitControlWidths()
    {
        int contentWidth = Math.Max(100, ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 2);
        foreach (var ctrl in _fullWidthControls)
        {
            ctrl.Width = contentWidth;
        }
    }

    private void OnDrawBindingItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _bindingsList.Items.Count)
        {
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var brush = new SolidBrush(selected ? ThemePalette.AccentSoft : ThemePalette.Sidebar);
        e.Graphics.FillRectangle(brush, e.Bounds);

        if (selected)
        {
            using var bar = new SolidBrush(ThemePalette.Accent);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, Math.Max(4, e.Bounds.Height - 8));
        }

        var textBounds = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 10), e.Bounds.Height);
        TextRenderer.DrawText(
            e.Graphics,
            _bindingsList.Items[e.Index]?.ToString() ?? "",
            selected ? Typography.SmallBold : Typography.Small,
            textBounds,
            selected ? ThemePalette.Text : ThemePalette.TextSecondary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private ModernButton TrackButton(string text, Action onClick)
    {
        var button = ModernButton.Create(text, compact: true);
        button.AutoSize = false;
        button.Size = new Size(140, 32);
        button.Margin = new Padding(0, 0, 0, 6);
        button.Click += (_, _) => onClick();
        _fullWidthControls.Add(button);
        return button;
    }

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Typography.Caption,
        ForeColor = ThemePalette.Muted,
        Margin = new Padding(0, 10, 0, 6)
    };
}

internal sealed class MappingInspectorPanel : FlowLayoutPanel
{
    private readonly Label _selectedTitle = new() { AutoSize = true, Font = Typography.SectionTitle, ForeColor = ThemePalette.Text };
    private readonly Label _hint = new() { AutoSize = true, Font = Typography.Small, ForeColor = ThemePalette.Muted };
    private readonly DarkNumericInput _positionX = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };
    private readonly DarkNumericInput _positionY = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };

    private readonly TableLayoutPanel _positionGrid = new() { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Height = 32 };

    private readonly FlowLayoutPanel _tapSettings = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    private readonly ModernSearchBox _actionName = new() { PrefixIcon = "", PlaceholderText = "触点名称", Height = 32, Margin = new Padding(0, 0, 0, 6) };
    private readonly ModernButton _keyCapture = new() { Height = 34, AutoSize = false, StyleKind = ButtonStyleKind.Standard, Margin = new Padding(0, 0, 0, 6) };
    private readonly TableLayoutPanel _mouseRow = new() { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Height = 30 };

    private readonly FlowLayoutPanel _wheelSettings = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    private readonly DarkNumericInput _radius = new() { Minimum = 1, Maximum = 25, DecimalPlaces = 1, Increment = 0.5m };

    private readonly FlowLayoutPanel _aimSettings = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    private readonly CheckBox _fpsMode = new() { Text = "鼠标移动控制视角", AutoSize = true, Margin = new Padding(0, 6, 0, 4) };
    private readonly DarkNumericInput _sensitivity = new() { Minimum = 0.05m, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m };
    private readonly DarkNumericInput _verticalSensitivity = new() { Minimum = 0.05m, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m };
    private readonly DarkNumericInput _lookRange = new() { Minimum = 5, Maximum = 40, DecimalPlaces = 0, Increment = 1m };
    private readonly CheckBox _lockMouse = new() { Text = "锁定并隐藏鼠标", Checked = true, AutoSize = true, Margin = new Padding(0, 8, 0, 4) };
    private readonly CheckBox _invertY = new() { Text = "反转垂直方向", AutoSize = true, Margin = new Padding(0, 2, 0, 4) };
    private readonly Label _tips = new()
    {
        Text = "拖动控件定位，拖动轮盘右侧蓝块改半径；双击画布新增触点。",
        AutoSize = true,
        Font = Typography.Caption,
        ForeColor = ThemePalette.Muted
    };

    private bool _syncing;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool LockMouseChecked
    {
        get => _lockMouse.Checked;
        set => _lockMouse.Checked = value;
    }

    public event Action<float, float>? PositionEdited;
    public event Action<string>? ActionNameEdited;
    public event Action? StartKeyCaptureRequested;
    public event Action<Keys>? QuickBindKeyRequested;
    public event Action<float>? WheelRadiusEdited;
    public event Action<bool>? FpsModeEdited;
    public event Action<float>? SensitivityEdited;
    public event Action<float>? VerticalSensitivityEdited;
    public event Action<float>? LookRangeEdited;
    public event Action<bool>? InvertYEdited;

    public MappingInspectorPanel()
    {
        Dock = DockStyle.Fill;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoScroll = true;
        BackColor = ThemePalette.Background;
        Padding = new Padding(10, 2, 4, 8);
        Visible = false;

        Controls.Add(CreateCaption("控件属性"));
        Controls.Add(_selectedTitle);
        Controls.Add(_hint);
        Controls.Add(CreateCaption("位置 X / Y（%）"));

        _positionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _positionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _positionX.Dock = DockStyle.Fill;
        _positionX.Margin = new Padding(0, 0, 4, 0);
        _positionY.Dock = DockStyle.Fill;
        _positionY.Margin = new Padding(4, 0, 0, 0);
        _positionGrid.Controls.Add(_positionX, 0, 0);
        _positionGrid.Controls.Add(_positionY, 1, 0);
        Controls.Add(_positionGrid);

        // Tap settings
        _tapSettings.Controls.Add(CreateCaption("名称与按键"));
        _tapSettings.Controls.Add(_actionName);
        _tapSettings.Controls.Add(_keyCapture);

        _mouseRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _mouseRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var leftMouse = ModernButton.Create("左键", compact: true);
        var rightMouse = ModernButton.Create("右键", compact: true);
        leftMouse.AutoSize = rightMouse.AutoSize = false;
        leftMouse.Dock = rightMouse.Dock = DockStyle.Fill;
        leftMouse.Margin = new Padding(0, 0, 4, 0);
        rightMouse.Margin = new Padding(4, 0, 0, 0);
        leftMouse.Click += (_, _) => QuickBindKeyRequested?.Invoke(Keys.LButton);
        rightMouse.Click += (_, _) => QuickBindKeyRequested?.Invoke(Keys.RButton);
        _mouseRow.Controls.Add(leftMouse, 0, 0);
        _mouseRow.Controls.Add(rightMouse, 1, 0);
        _tapSettings.Controls.Add(_mouseRow);
        Controls.Add(_tapSettings);

        // Wheel settings
        _wheelSettings.Controls.Add(CreateCaption("轮盘半径（屏幕高 %）"));
        _wheelSettings.Controls.Add(_radius);
        Controls.Add(_wheelSettings);

        // Aim settings
        _aimSettings.Controls.Add(_fpsMode);
        _aimSettings.Controls.Add(CreateCaption("水平灵敏度"));
        _aimSettings.Controls.Add(_sensitivity);
        _aimSettings.Controls.Add(CreateCaption("垂直灵敏度"));
        _aimSettings.Controls.Add(_verticalSensitivity);
        _aimSettings.Controls.Add(CreateCaption("滑屏范围（%）"));
        _aimSettings.Controls.Add(_lookRange);
        _aimSettings.Controls.Add(_lockMouse);
        _aimSettings.Controls.Add(_invertY);
        Controls.Add(_aimSettings);

        Controls.Add(CreateCaption("提示"));
        Controls.Add(_tips);

        _positionX.ValueChanged += (_, _) => EmitPosition();
        _positionY.ValueChanged += (_, _) => EmitPosition();
        _actionName.QueryChanged += (_, _) => { if (!_syncing) ActionNameEdited?.Invoke(_actionName.QueryText); };
        _keyCapture.Click += (_, _) => StartKeyCaptureRequested?.Invoke();
        _radius.ValueChanged += (_, _) => { if (!_syncing) WheelRadiusEdited?.Invoke((float)_radius.Value / 100f); };
        _fpsMode.CheckedChanged += (_, _) => { if (!_syncing) FpsModeEdited?.Invoke(_fpsMode.Checked); };
        _sensitivity.ValueChanged += (_, _) => { if (!_syncing) SensitivityEdited?.Invoke((float)_sensitivity.Value); };
        _verticalSensitivity.ValueChanged += (_, _) => { if (!_syncing) VerticalSensitivityEdited?.Invoke((float)_verticalSensitivity.Value); };
        _lookRange.ValueChanged += (_, _) => { if (!_syncing) LookRangeEdited?.Invoke((float)_lookRange.Value / 100f); };
        _invertY.CheckedChanged += (_, _) => { if (!_syncing) InvertYEdited?.Invoke(_invertY.Checked); };

        ClientSizeChanged += (_, _) => FitControlWidths();
    }

    public void ShowRecordingPrompt()
    {
        _keyCapture.Text = "请按键… Esc 取消";
        _keyCapture.Focus();
    }

    public void Sync(GameProfile profile, MappingTargetKind target, int selectedBindingIndex)
    {
        _syncing = true;
        try
        {
            bool isTap = target == MappingTargetKind.Touch &&
                         selectedBindingIndex >= 0 &&
                         selectedBindingIndex < profile.Bindings.Count;

            _tapSettings.Visible = isTap;
            _wheelSettings.Visible = target == MappingTargetKind.Wheel;
            _aimSettings.Visible = target == MappingTargetKind.Aim;

            _selectedTitle.Text = isTap
                ? profile.Bindings[selectedBindingIndex].Name
                : target == MappingTargetKind.Wheel
                    ? "WASD 轮盘"
                    : "鼠标视角";

            _hint.Text = isTap
                ? "按住触摸、松开释放。"
                : target == MappingTargetKind.Wheel
                    ? "支持八方向移动。"
                    : "鼠标移动映射为视角滑动。";

            if (isTap)
            {
                var binding = profile.Bindings[selectedBindingIndex];
                if (_actionName.QueryText != binding.Name)
                {
                    _actionName.QueryText = binding.Name;
                }

                _keyCapture.Text = "按键：" + GameProfile.FormatKeyLabel(binding.Key);
            }

            float x = isTap
                ? profile.Bindings[selectedBindingIndex].X
                : target == MappingTargetKind.Wheel
                    ? profile.WheelX
                    : profile.AimX;
            float y = isTap
                ? profile.Bindings[selectedBindingIndex].Y
                : target == MappingTargetKind.Wheel
                    ? profile.WheelY
                    : profile.AimY;

            _positionX.Value = Math.Clamp((decimal)x * 100m, 0m, 100m);
            _positionY.Value = Math.Clamp((decimal)y * 100m, 0m, 100m);
            _radius.Value = Math.Clamp((decimal)profile.Radius * 100m, 1m, 25m);
            _sensitivity.Value = Math.Clamp((decimal)profile.Sensitivity, 0.05m, 10m);
            _verticalSensitivity.Value = Math.Clamp((decimal)profile.VerticalSensitivity, 0.05m, 10m);
            _lookRange.Value = Math.Clamp((decimal)profile.LookRange * 100m, 5m, 40m);
            _fpsMode.Checked = profile.Fps;
            _invertY.Checked = profile.InvertY;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void FitControlWidths()
    {
        int w = Math.Max(120, ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 4);
        _hint.MaximumSize = new Size(w, 0);
        _tips.MaximumSize = new Size(w, 0);
        _positionGrid.Width = w;
        _actionName.Width = w;
        _keyCapture.Width = w;
        _mouseRow.Width = w;
        _radius.Width = w;
        _sensitivity.Width = w;
        _verticalSensitivity.Width = w;
        _lookRange.Width = w;
    }

    private void EmitPosition()
    {
        if (!_syncing)
        {
            PositionEdited?.Invoke((float)_positionX.Value / 100f, (float)_positionY.Value / 100f);
        }
    }

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Typography.Caption,
        ForeColor = ThemePalette.Muted,
        Margin = new Padding(0, 10, 0, 4)
    };
}
