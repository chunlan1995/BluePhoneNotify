using System.ComponentModel;
using PhoneNotify.Domain;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

/// <summary>
/// Unified internal right-side Keymap Editor panel using deterministic DockStyle.Top / TableLayoutPanel rows
/// (zero hidden AutoSize FlowLayoutPanel width collapse, 100% visible high-contrast inputs at 100%-200% DPI).
/// </summary>
internal sealed class KeymapEditorPanel : Panel
{
    private readonly Panel _scrollHost;
    private readonly ModernSearchBox _profileNameInput = new() { PrefixIcon = "✎", PlaceholderText = "自定义方案名称（回车改名）" };
    private readonly Label _layerCountLabel;
    private readonly ListBox _bindingsList;
    private readonly ModernButton _wheelTabBtn;
    private readonly ModernButton _aimTabBtn;

    private readonly Label _selectedTitle;
    private readonly Label _hint;
    private readonly DarkNumericInput _positionX = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };
    private readonly DarkNumericInput _positionY = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };

    // Touch Binding section
    private readonly Panel _tapSection;
    private readonly ModernSearchBox _actionName = new() { PrefixIcon = "✎", PlaceholderText = "输入按键名称 (如 射击/背包)" };
    private readonly ModernComboBox _bindingKindBox = new();
    private readonly ModernButton _keyCapture = new() { AutoSize = false, StyleKind = ButtonStyleKind.Primary, ImeMode = ImeMode.Disable };
    private readonly ModernButton _deleteBtn = new() { AutoSize = false, Text = "删除当前选中触点", StyleKind = ButtonStyleKind.DangerSoft };

    // Kind-specific rows
    private readonly Panel _turboRow;
    private readonly DarkNumericInput _turboCps = new() { Minimum = 2, Maximum = 40, DecimalPlaces = 0, Increment = 2m };

    private readonly Panel _swipeRow;
    private readonly DarkNumericInput _swipeEndX = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };
    private readonly DarkNumericInput _swipeEndY = new() { Minimum = 0, Maximum = 100, DecimalPlaces = 1, Increment = 1m };
    private readonly DarkNumericInput _swipeDuration = new() { Minimum = 25, Maximum = 1000, DecimalPlaces = 0, Increment = 15m };

    private readonly Panel _freeLookRow;
    private readonly DarkNumericInput _freeLookSens = new() { Minimum = 0.1m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.1m };

    // Wheel section
    private readonly Panel _wheelSection;
    private readonly ModernCheckBox _wheelEnabled = new() { Text = "启用移动摇杆 (关闭可释放 WASD)", Checked = true };
    private readonly DarkNumericInput _radius = new() { Minimum = 1, Maximum = 25, DecimalPlaces = 1, Increment = 0.5m };
    private readonly ModernCheckBox _sprintShiftCheck = new() { Text = "按住 Shift 外推锁定疾跑", Checked = true };
    private readonly DarkNumericInput _sprintMultiplier = new() { Minimum = 1.0m, Maximum = 2.5m, DecimalPlaces = 2, Increment = 0.1m };

    // Aim section
    private readonly Panel _aimSection;
    private readonly ModernComboBox _cameraModeBox = new();
    private readonly ModernComboBox _altModeBox = new();
    private readonly DarkNumericInput _sensitivity = new() { Minimum = 0.05m, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m };
    private readonly DarkNumericInput _verticalSensitivity = new() { Minimum = 0.05m, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m };
    private readonly DarkNumericInput _lookRange = new() { Minimum = 5, Maximum = 45, DecimalPlaces = 0, Increment = 1m };
    private readonly DarkNumericInput _recoilSpeed = new() { Minimum = 0, Maximum = 20, DecimalPlaces = 1, Increment = 0.5m };
    private readonly ModernCheckBox _lockMouse = new() { Text = "锁定并隐藏鼠标 (F1 切换)", Checked = true };
    private readonly ModernCheckBox _invertY = new() { Text = "反转垂直方向" };

    private bool _syncing;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool LockMouseChecked
    {
        get => _lockMouse.Checked;
        set => _lockMouse.Checked = value;
    }

    internal ModernSearchBox ProfileNameInput => _profileNameInput;
    internal ModernSearchBox ActionNameInput => _actionName;
    internal ModernButton KeyCaptureButton => _keyCapture;

    public bool IsTextInputFocused =>
        _profileNameInput.ContainsFocus ||
        _actionName.ContainsFocus ||
        _positionX.ContainsFocus ||
        _positionY.ContainsFocus ||
        _turboCps.ContainsFocus ||
        _swipeEndX.ContainsFocus ||
        _swipeEndY.ContainsFocus ||
        _swipeDuration.ContainsFocus ||
        _freeLookSens.ContainsFocus ||
        _radius.ContainsFocus ||
        _sprintMultiplier.ContainsFocus ||
        _sensitivity.ContainsFocus ||
        _verticalSensitivity.ContainsFocus ||
        _lookRange.ContainsFocus ||
        _recoilSpeed.ContainsFocus;

    public event Action<TouchBindingKind>? AddBindingRequested;
    public event Action? CancelKeyCaptureRequested;
    public event Action? SelectWheelRequested;
    public event Action? SelectAimRequested;
    public event Action<int>? TouchSelected;
    public event Action? DeleteSelectedRequested;
    public event Action? SaveAsDefaultRequested;
    public event Action<string>? RenameProfileRequested;
    public event Action<string>? SaveAsNewProfileRequested;
    public event Action? FinishEditingRequested;

    public event Action<float, float>? PositionEdited;
    public event Action<string>? ActionNameEdited;
    public event Action<TouchBindingKind>? BindingKindEdited;
    public event Action? StartKeyCaptureRequested;
    public event Action<Keys>? QuickBindKeyRequested;
    public event Action<int>? TurboCpsEdited;
    public event Action<float, float>? SwipeEndEdited;
    public event Action<int>? SwipeDurationEdited;
    public event Action<float>? FreeLookSensitivityEdited;

    public event Action<bool>? WheelEnabledEdited;
    public event Action<float>? WheelRadiusEdited;
    public event Action<bool>? SprintShiftEdited;
    public event Action<float>? SprintMultiplierEdited;

    public event Action<CameraControlMode>? CameraModeEdited;
    public event Action<FreeCursorTriggerMode>? AltCursorModeEdited;
    public event Action<float>? SensitivityEdited;
    public event Action<float>? VerticalSensitivityEdited;
    public event Action<float>? LookRangeEdited;
    public event Action<float>? RecoilSpeedEdited;
    public event Action<bool>? InvertYEdited;

    public KeymapEditorPanel()
    {
        Dock = DockStyle.Fill;
        BackColor = ThemePalette.Surface;
        Visible = false;

        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
        Padding = new Padding(S(8), S(8), S(6), S(8));

        Paint += (_, e) =>
        {
            using var pen = new Pen(ThemePalette.Divider, 1f);
            e.Graphics.DrawLine(pen, 0, 0, 0, Height);
        };

        // Top fixed header inside editor panel: Finish + Save as Default + Quick Add Grid!
        var topHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = ThemePalette.Surface,
            Padding = new Padding(0, 0, 0, S(4)),
            Margin = Padding.Empty
        };
        topHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        topHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        var doneBtn = CreateFillButton("✓ 完成编辑", primary: true, S(28), () => FinishEditingRequested?.Invoke());
        var saveDefBtn = CreateFillButton("存为 Default", primary: false, S(28), () => SaveAsDefaultRequested?.Invoke());
        doneBtn.Margin = new Padding(0, 0, S(3), 0);
        saveDefBtn.Margin = new Padding(S(3), 0, 0, 0);
        topHeader.Controls.Add(doneBtn, 0, 0);
        topHeader.Controls.Add(saveDefBtn, 1, 0);

        // Inline Custom Profile Naming Row: [ 方案名称输入框 ] [改名] [另存]
        var profileRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = S(34),
            ColumnCount = 3,
            RowCount = 1,
            BackColor = ThemePalette.Surface,
            Padding = new Padding(0, 0, 0, S(4)),
            Margin = Padding.Empty
        };
        profileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        profileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(48)));
        profileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(52)));

        _profileNameInput.Dock = DockStyle.Fill;
        _profileNameInput.Height = S(30);
        _profileNameInput.Margin = new Padding(0, 0, S(4), 0);

        var renameProfileBtn = CreateFillButton("改名", primary: false, S(30), () =>
        {
            string trimmed = _profileNameInput.QueryText.Trim();
            if (trimmed.Length > 0)
            {
                RenameProfileRequested?.Invoke(trimmed);
            }
        });
        renameProfileBtn.Margin = new Padding(0, 0, S(3), 0);

        var saveAsNewBtn = CreateFillButton("另存", primary: false, S(30), () =>
        {
            SaveAsNewProfileRequested?.Invoke(_profileNameInput.QueryText.Trim());
        });
        saveAsNewBtn.Margin = Padding.Empty;

        _profileNameInput.InputKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                string trimmed = _profileNameInput.QueryText.Trim();
                if (trimmed.Length > 0)
                {
                    e.SuppressKeyPress = true;
                    RenameProfileRequested?.Invoke(trimmed);
                }
            }
        };

        profileRow.Controls.Add(_profileNameInput, 0, 0);
        profileRow.Controls.Add(renameProfileBtn, 1, 0);
        profileRow.Controls.Add(saveAsNewBtn, 2, 0);

        // Unmistakable 2x2 Add Widget Buttons!
        var addGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = S(60),
            ColumnCount = 2,
            RowCount = 2,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty
        };
        addGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        addGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        addGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        addGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        var addTapBtn = CreateFillButton("＋ 新增按键", primary: true, S(28), () => AddBindingRequested?.Invoke(TouchBindingKind.Tap));
        var addTurboBtn = CreateFillButton("⚡ 新增连点", primary: false, S(28), () => AddBindingRequested?.Invoke(TouchBindingKind.TurboTap));
        var addSwipeBtn = CreateFillButton("↗ 新增划屏", primary: false, S(28), () => AddBindingRequested?.Invoke(TouchBindingKind.Swipe));
        var addEyeBtn = CreateFillButton("◉ 新增小眼睛", primary: false, S(28), () => AddBindingRequested?.Invoke(TouchBindingKind.FreeLook));
        addTapBtn.Margin = new Padding(0, 0, S(3), S(4));
        addTurboBtn.Margin = new Padding(S(3), 0, 0, S(4));
        addSwipeBtn.Margin = new Padding(0, 0, S(3), 0);
        addEyeBtn.Margin = new Padding(S(3), 0, 0, 0);
        addGrid.Controls.Add(addTapBtn, 0, 0);
        addGrid.Controls.Add(addTurboBtn, 1, 0);
        addGrid.Controls.Add(addSwipeBtn, 0, 1);
        addGrid.Controls.Add(addEyeBtn, 1, 1);

        // Scrollable lower body containing Target Selector + Active Property Inspector
        _scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = ThemePalette.Surface,
            Padding = new Padding(0, S(4), S(4), S(8))
        };

        // Build sections inside a deterministic single-column TableLayoutPanel
        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // 1. Wheel / Aim quick tabs
        stack.Controls.Add(CreateSectionCaption("选择要编辑的控件（也可画面右键新增）", S));
        var coreTabs = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = S(30),
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, S(5))
        };
        coreTabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        coreTabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        _wheelTabBtn = CreateFillButton("✥ 移动摇杆", false, S(28), () => SelectWheelRequested?.Invoke());
        _aimTabBtn = CreateFillButton("◎ 视角设置", false, S(28), () => SelectAimRequested?.Invoke());
        _wheelTabBtn.Margin = new Padding(0, 0, S(3), 0);
        _aimTabBtn.Margin = new Padding(S(3), 0, 0, 0);
        coreTabs.Controls.Add(_wheelTabBtn, 0, 0);
        coreTabs.Controls.Add(_aimTabBtn, 1, 0);
        stack.Controls.Add(coreTabs);

        // 2. Compact scrollable bindings list
        _layerCountLabel = CreateSectionCaption("已绑定的按键列表 (0)", S);
        stack.Controls.Add(_layerCountLabel);

        var listFrame = new RoundedPanel
        {
            Dock = DockStyle.Top,
            Height = S(78),
            FillColor = ThemePalette.Sidebar,
            BorderColor = ThemePalette.Border,
            TopAccentColor = ThemePalette.Accent,
            CornerRadius = 7f,
            Padding = new Padding(S(3), S(4), S(3), S(3)),
            Margin = new Padding(0, 0, 0, S(5))
        };
        _bindingsList = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Sidebar,
            ForeColor = ThemePalette.Text,
            BorderStyle = BorderStyle.None,
            ItemHeight = S(22),
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false
        };
        _bindingsList.DrawItem += OnDrawBindingItem;
        _bindingsList.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing && _bindingsList.SelectedIndex >= 0)
            {
                TouchSelected?.Invoke(_bindingsList.SelectedIndex);
            }
        };
        listFrame.Controls.Add(_bindingsList);
        stack.Controls.Add(listFrame);

        // 3. Selected Item Title & Primary Above-the-Fold Inputs (Name + Key Capture BEFORE Coordinates!)
        _selectedTitle = new Label
        {
            Text = "当前选中控件",
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Typography.BodyBold,
            ForeColor = ThemePalette.Accent,
            BackColor = ThemePalette.Surface,
            Margin = new Padding(0, S(1), 0, S(1))
        };
        _hint = new Label
        {
            Text = "拖动画面圆圈定位，改动自动保存。",
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Typography.Caption,
            ForeColor = ThemePalette.Muted,
            BackColor = ThemePalette.Surface,
            Margin = new Padding(0, 0, 0, S(4))
        };
        stack.Controls.Add(_selectedTitle);
        stack.Controls.Add(_hint);

        // 4. Touch Binding Inspector Section (front-and-center above the fold!)
        _tapSection = CreateAutoStack(out var tapInner);
        tapInner.Controls.Add(CreateFieldLabel("按键显示名称（点击下方输入框直接修改）", S));
        _actionName.Dock = DockStyle.Top;
        _actionName.Height = S(32);
        _actionName.Margin = new Padding(0, 0, 0, S(5));
        tapInner.Controls.Add(_actionName);

        tapInner.Controls.Add(CreateFieldLabel("触发按键（点击录制或点下方快捷鼠标键）", S));
        _keyCapture.Dock = DockStyle.Top;
        _keyCapture.Height = S(32);
        _keyCapture.Margin = new Padding(0, 0, 0, S(4));
        tapInner.Controls.Add(_keyCapture);

        tapInner.Controls.Add(BuildQuickMouseBar(S));

        tapInner.Controls.Add(CreateFieldLabel("动作组件类型", S));
        _bindingKindBox.Items.AddRange([
            "普通点击 / 按住",
            "高频连点宏 (按住连发)",
            "方向划屏手势 (起点→终点)",
            "小眼睛自由观察 (按住环顾)",
            "右手压枪开火 (开火跟随视角)"
        ]);
        _bindingKindBox.Dock = DockStyle.Top;
        _bindingKindBox.Height = S(30);
        _bindingKindBox.Margin = new Padding(0, 0, 0, S(5));
        tapInner.Controls.Add(_bindingKindBox);

        // Kind-specific sub-blocks
        _turboRow = CreateAutoStack(out var turboInner);
        turboInner.Controls.Add(CreateFieldLabel("连击频率（次/秒）", S));
        ConfigureSingleInput(_turboCps, S);
        turboInner.Controls.Add(_turboCps);
        tapInner.Controls.Add(_turboRow);

        _swipeRow = CreateAutoStack(out var swipeInner);
        swipeInner.Controls.Add(CreateFieldLabel("划屏终点 X% / Y%（可拖画面箭头）", S));
        swipeInner.Controls.Add(CreateTwoColumnInputs(_swipeEndX, _swipeEndY, S));
        swipeInner.Controls.Add(CreateFieldLabel("划屏耗时（毫秒）", S));
        ConfigureSingleInput(_swipeDuration, S);
        swipeInner.Controls.Add(_swipeDuration);
        tapInner.Controls.Add(_swipeRow);

        _freeLookRow = CreateAutoStack(out var eyeInner);
        eyeInner.Controls.Add(CreateFieldLabel("小眼睛灵敏度倍率", S));
        ConfigureSingleInput(_freeLookSens, S);
        eyeInner.Controls.Add(_freeLookSens);
        tapInner.Controls.Add(_freeLookRow);

        _deleteBtn.Dock = DockStyle.Top;
        _deleteBtn.Height = S(28);
        _deleteBtn.Margin = new Padding(0, S(4), 0, S(4));
        _deleteBtn.Click += (_, _) => DeleteSelectedRequested?.Invoke();
        tapInner.Controls.Add(_deleteBtn);
        stack.Controls.Add(_tapSection);

        stack.Controls.Add(CreateFieldLabel("屏幕坐标 X% / Y%", S));
        var posGrid = CreateTwoColumnInputs(_positionX, _positionY, S);
        stack.Controls.Add(posGrid);

        // 5. Wheel Section
        _wheelSection = CreateAutoStack(out var wheelInner);
        _wheelEnabled.Margin = new Padding(0, S(4), 0, S(6));
        wheelInner.Controls.Add(_wheelEnabled);
        wheelInner.Controls.Add(CreateFieldLabel("常规轮盘半径（屏幕高 %）", S));
        ConfigureSingleInput(_radius, S);
        wheelInner.Controls.Add(_radius);
        _sprintShiftCheck.Margin = new Padding(0, S(4), 0, S(6));
        wheelInner.Controls.Add(_sprintShiftCheck);
        wheelInner.Controls.Add(CreateFieldLabel("Shift 疾跑外推倍率", S));
        ConfigureSingleInput(_sprintMultiplier, S);
        wheelInner.Controls.Add(_sprintMultiplier);
        stack.Controls.Add(_wheelSection);

        // 6. Aim Section
        _aimSection = CreateAutoStack(out var aimInner);
        aimInner.Controls.Add(CreateFieldLabel("鼠标视角控制模式", S));
        _cameraModeBox.Items.AddRange([
            "FPS 准星锁定转视角",
            "RPG 按住右键转视角",
            "关闭鼠标转视角"
        ]);
        _cameraModeBox.Dock = DockStyle.Top;
        _cameraModeBox.Height = S(32);
        _cameraModeBox.Margin = new Padding(0, 0, 0, S(6));
        aimInner.Controls.Add(_cameraModeBox);

        aimInner.Controls.Add(CreateFieldLabel("Alt 呼出鼠标交互方式（奔跑不断触）", S));
        _altModeBox.Items.AddRange([
            "单击 Alt 切换呼出/隐藏鼠标",
            "按住 Alt 临时呼出鼠标"
        ]);
        _altModeBox.Dock = DockStyle.Top;
        _altModeBox.Height = S(32);
        _altModeBox.Margin = new Padding(0, 0, 0, S(6));
        aimInner.Controls.Add(_altModeBox);

        aimInner.Controls.Add(CreateFieldLabel("水平灵敏度 / 垂直灵敏度", S));
        aimInner.Controls.Add(CreateTwoColumnInputs(_sensitivity, _verticalSensitivity, S));

        aimInner.Controls.Add(CreateFieldLabel("单次滑屏回中范围 (%) / 开火垂直压枪", S));
        aimInner.Controls.Add(CreateTwoColumnInputs(_lookRange, _recoilSpeed, S));

        _lockMouse.Margin = new Padding(0, S(4), 0, S(4));
        _invertY.Margin = new Padding(0, S(2), 0, S(4));
        aimInner.Controls.Add(_lockMouse);
        aimInner.Controls.Add(_invertY);
        stack.Controls.Add(_aimSection);

        _scrollHost.Controls.Add(stack);

        // Reverse DockStyle.Top order on this Panel
        Controls.Add(_scrollHost);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(4), BackColor = ThemePalette.Surface });
        Controls.Add(addGrid);
        Controls.Add(profileRow);
        Controls.Add(topHeader);

        WireEvents();
    }

    public void ShowRecordingPrompt()
    {
        _keyCapture.Text = "正在录制：请按任意键 (含 Esc/Tab) 或鼠标键… (再点取消)";
        _keyCapture.Focus();
    }

    public void SyncBindingNameInPlace(int selectedBindingIndex, TouchBinding binding)
    {
        _syncing = true;
        try
        {
            _selectedTitle.Text = $"编辑按键：{binding.Name}";
            if (selectedBindingIndex >= 0 && selectedBindingIndex < _bindingsList.Items.Count)
            {
                string prefix = binding.Kind switch
                {
                    TouchBindingKind.TurboTap => "⚡ ",
                    TouchBindingKind.Swipe => "↗ ",
                    TouchBindingKind.FreeLook => "◉ ",
                    TouchBindingKind.FollowAimTap => "⊕ ",
                    _ => "• "
                };
                _bindingsList.Items[selectedBindingIndex] = $"{prefix}{binding.Name}  [{GameProfile.FormatKeyLabel(binding.Key)}]";
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    public void SyncPositionOnly(float x, float y, float? swipeEndX = null, float? swipeEndY = null)
    {
        _syncing = true;
        try
        {
            _positionX.Value = Math.Clamp((decimal)x * 100m, 0m, 100m);
            _positionY.Value = Math.Clamp((decimal)y * 100m, 0m, 100m);
            if (swipeEndX.HasValue && swipeEndY.HasValue)
            {
                _swipeEndX.Value = Math.Clamp((decimal)swipeEndX.Value * 100m, 0m, 100m);
                _swipeEndY.Value = Math.Clamp((decimal)swipeEndY.Value * 100m, 0m, 100m);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    public void Sync(GameProfile profile, string activeProfileDisplayName, MappingTargetKind target, int selectedBindingIndex)
    {
        _syncing = true;
        SuspendLayout();
        try
        {
            if (!_profileNameInput.ContainsFocus && _profileNameInput.QueryText != activeProfileDisplayName)
            {
                _profileNameInput.QueryText = activeProfileDisplayName;
            }

            _layerCountLabel.Text = $"已绑定的按键列表 ({profile.Bindings.Count}/{GameProfile.MaxBindings})";
            _bindingsList.Items.Clear();
            foreach (var b in profile.Bindings)
            {
                string prefix = b.Kind switch
                {
                    TouchBindingKind.TurboTap => "⚡ ",
                    TouchBindingKind.Swipe => "↗ ",
                    TouchBindingKind.FreeLook => "◉ ",
                    TouchBindingKind.FollowAimTap => "⊕ ",
                    _ => "• "
                };
                _bindingsList.Items.Add($"{prefix}{b.Name}  [{GameProfile.FormatKeyLabel(b.Key)}]");
            }

            bool isTap = target == MappingTargetKind.Touch &&
                         selectedBindingIndex >= 0 &&
                         selectedBindingIndex < profile.Bindings.Count;

            _bindingsList.SelectedIndex = isTap ? selectedBindingIndex : -1;
            _wheelTabBtn.Selected = target == MappingTargetKind.Wheel;
            _aimTabBtn.Selected = target == MappingTargetKind.Aim;
            _wheelTabBtn.Invalidate();
            _aimTabBtn.Invalidate();

            _tapSection.Visible = isTap;
            _wheelSection.Visible = target == MappingTargetKind.Wheel;
            _aimSection.Visible = target == MappingTargetKind.Aim;

            if (isTap)
            {
                var binding = profile.Bindings[selectedBindingIndex];
                _selectedTitle.Text = $"编辑按键：{binding.Name}";
                _hint.Text = binding.Kind switch
                {
                    TouchBindingKind.TurboTap => "按住按键自动高频连击；拖动画面圆圈调整位置。",
                    TouchBindingKind.Swipe => "拖拽画面上的起点圆圈与箭头终点即可调整划屏轨迹。",
                    TouchBindingKind.FreeLook => "按住接管鼠标拖动小眼睛观察四周，WASD 保持奔跑。",
                    TouchBindingKind.FollowAimTap => "开火期间由该触点直接承载鼠标转向与压枪。",
                    _ => "拖动画面圆圈对准游戏按钮；点击下方按钮更换绑定键。"
                };

                if (!_actionName.ContainsFocus && _actionName.QueryText != binding.Name)
                {
                    _actionName.QueryText = binding.Name;
                }

                _bindingKindBox.SelectedIndex = Math.Clamp((int)binding.Kind, 0, _bindingKindBox.Items.Count - 1);
                _keyCapture.Text = $"绑定键：{GameProfile.FormatKeyLabel(binding.Key)}（点击更换）";

                _turboRow.Visible = binding.Kind == TouchBindingKind.TurboTap;
                _swipeRow.Visible = binding.Kind == TouchBindingKind.Swipe;
                _freeLookRow.Visible = binding.Kind == TouchBindingKind.FreeLook;

                _turboCps.Value = Math.Clamp(binding.TurboCps <= 0 ? 12 : binding.TurboCps, 2, 40);
                _swipeEndX.Value = Math.Clamp((decimal)binding.EndX * 100m, 0m, 100m);
                _swipeEndY.Value = Math.Clamp((decimal)binding.EndY * 100m, 0m, 100m);
                _swipeDuration.Value = Math.Clamp(binding.SwipeDurationMs <= 0 ? 110 : binding.SwipeDurationMs, 25, 1000);
                _freeLookSens.Value = Math.Clamp((decimal)(binding.FreeLookSensitivity <= 0f ? 1f : binding.FreeLookSensitivity), 0.1m, 10m);
            }
            else if (target == MappingTargetKind.Wheel)
            {
                _selectedTitle.Text = "移动摇杆 (WASD)";
                _hint.Text = "拖动画面左下角轮盘定位；拖动轮盘右侧小蓝块调节半径。";
            }
            else
            {
                _selectedTitle.Text = "鼠标视角控制";
                _hint.Text = "原生 Raw Input 1:1 转向；Alt 呼出鼠标时 WASD 奔跑不断触。";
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

            _wheelEnabled.Checked = profile.WheelEnabled;
            _radius.Value = Math.Clamp((decimal)profile.Radius * 100m, 1m, 25m);
            _sprintShiftCheck.Checked = profile.WheelSprintKey != Keys.None;
            _sprintMultiplier.Value = Math.Clamp((decimal)profile.WheelSprintMultiplier, 1.0m, 2.5m);

            _cameraModeBox.SelectedIndex = profile.EffectiveCameraMode switch
            {
                CameraControlMode.FpsLocked => 0,
                CameraControlMode.HoldKey => 1,
                _ => 2
            };
            _altModeBox.SelectedIndex = profile.AltCursorMode == FreeCursorTriggerMode.Hold ? 1 : 0;
            _sensitivity.Value = Math.Clamp((decimal)profile.Sensitivity, 0.05m, 10m);
            _verticalSensitivity.Value = Math.Clamp((decimal)profile.VerticalSensitivity, 0.05m, 10m);
            _lookRange.Value = Math.Clamp((decimal)profile.LookRange * 100m, 5m, 45m);
            _recoilSpeed.Value = Math.Clamp((decimal)profile.FireRecoilVerticalSpeed, 0m, 20m);
            _invertY.Checked = profile.InvertY;
        }
        finally
        {
            ResumeLayout(true);
            _syncing = false;
        }
    }

    private void WireEvents()
    {
        _profileNameInput.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();
        _actionName.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();
        _positionX.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();
        _positionY.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();
        _bindingKindBox.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();
        _bindingsList.Enter += (_, _) => CancelKeyCaptureRequested?.Invoke();

        _positionX.ValueChanged += (_, _) => { if (!_syncing) PositionEdited?.Invoke((float)_positionX.Value / 100f, (float)_positionY.Value / 100f); };
        _positionY.ValueChanged += (_, _) => { if (!_syncing) PositionEdited?.Invoke((float)_positionX.Value / 100f, (float)_positionY.Value / 100f); };

        _actionName.QueryChanged += (_, _) => { if (!_syncing) ActionNameEdited?.Invoke(_actionName.QueryText); };
        _bindingKindBox.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing && _bindingKindBox.SelectedIndex >= 0)
            {
                BindingKindEdited?.Invoke((TouchBindingKind)_bindingKindBox.SelectedIndex);
            }
        };
        _keyCapture.Click += (_, _) => StartKeyCaptureRequested?.Invoke();

        _turboCps.ValueChanged += (_, _) => { if (!_syncing) TurboCpsEdited?.Invoke((int)_turboCps.Value); };
        _swipeEndX.ValueChanged += (_, _) => { if (!_syncing) SwipeEndEdited?.Invoke((float)_swipeEndX.Value / 100f, (float)_swipeEndY.Value / 100f); };
        _swipeEndY.ValueChanged += (_, _) => { if (!_syncing) SwipeEndEdited?.Invoke((float)_swipeEndX.Value / 100f, (float)_swipeEndY.Value / 100f); };
        _swipeDuration.ValueChanged += (_, _) => { if (!_syncing) SwipeDurationEdited?.Invoke((int)_swipeDuration.Value); };
        _freeLookSens.ValueChanged += (_, _) => { if (!_syncing) FreeLookSensitivityEdited?.Invoke((float)_freeLookSens.Value); };

        _wheelEnabled.CheckedChanged += (_, _) => { if (!_syncing) WheelEnabledEdited?.Invoke(_wheelEnabled.Checked); };
        _radius.ValueChanged += (_, _) => { if (!_syncing) WheelRadiusEdited?.Invoke((float)_radius.Value / 100f); };
        _sprintShiftCheck.CheckedChanged += (_, _) => { if (!_syncing) SprintShiftEdited?.Invoke(_sprintShiftCheck.Checked); };
        _sprintMultiplier.ValueChanged += (_, _) => { if (!_syncing) SprintMultiplierEdited?.Invoke((float)_sprintMultiplier.Value); };

        _cameraModeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            var mode = _cameraModeBox.SelectedIndex switch
            {
                0 => CameraControlMode.FpsLocked,
                1 => CameraControlMode.HoldKey,
                _ => CameraControlMode.Disabled
            };
            CameraModeEdited?.Invoke(mode);
        };
        _altModeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            var mode = _altModeBox.SelectedIndex == 1 ? FreeCursorTriggerMode.Hold : FreeCursorTriggerMode.Toggle;
            AltCursorModeEdited?.Invoke(mode);
        };
        _sensitivity.ValueChanged += (_, _) => { if (!_syncing) SensitivityEdited?.Invoke((float)_sensitivity.Value); };
        _verticalSensitivity.ValueChanged += (_, _) => { if (!_syncing) VerticalSensitivityEdited?.Invoke((float)_verticalSensitivity.Value); };
        _lookRange.ValueChanged += (_, _) => { if (!_syncing) LookRangeEdited?.Invoke((float)_lookRange.Value / 100f); };
        _recoilSpeed.ValueChanged += (_, _) => { if (!_syncing) RecoilSpeedEdited?.Invoke((float)_recoilSpeed.Value); };
        _invertY.CheckedChanged += (_, _) => { if (!_syncing) InvertYEdited?.Invoke(_invertY.Checked); };
    }

    private TableLayoutPanel BuildQuickMouseBar(Func<int, int> scale)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = scale(58),
            ColumnCount = 4,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, scale(6))
        };
        for (int c = 0; c < 4; c++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        }

        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        var items = new (string Label, Keys Key, int Col, int Row)[]
        {
            ("左键", Keys.LButton, 0, 0),
            ("右键", Keys.RButton, 1, 0),
            ("中键", Keys.MButton, 2, 0),
            ("空格", Keys.Space, 3, 0),
            ("侧键1", Keys.XButton1, 0, 1),
            ("侧键2", Keys.XButton2, 1, 1),
            ("滚轮↑", GameKeys.WheelUp, 2, 1),
            ("滚轮↓", GameKeys.WheelDown, 3, 1)
        };

        foreach (var (label, key, col, row) in items)
        {
            var btn = ModernButton.Create(label, compact: true);
            btn.AutoSize = false;
            btn.MinimumSize = Size.Empty;
            btn.Dock = DockStyle.Fill;
            btn.Padding = Padding.Empty;
            btn.Font = Typography.Caption;
            btn.Margin = new Padding(col == 0 ? 0 : scale(2), row == 0 ? 0 : scale(2), col == 3 ? 0 : scale(2), row == 0 ? scale(2) : 0);
            btn.Click += (_, _) => QuickBindKeyRequested?.Invoke(key);
            grid.Controls.Add(btn, col, row);
        }

        return grid;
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
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 3, 3, Math.Max(4, e.Bounds.Height - 6));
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

    private static ModernButton CreateFillButton(string text, bool primary, int height, Action onClick)
    {
        var btn = ModernButton.Create(text, primary: primary, compact: true);
        btn.AutoSize = false;
        btn.MinimumSize = Size.Empty;
        btn.Dock = DockStyle.Fill;
        btn.Height = height;
        btn.Padding = Padding.Empty;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Panel CreateAutoStack(out TableLayoutPanel inner)
    {
        var wrapper = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        inner = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = ThemePalette.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        wrapper.Controls.Add(inner);
        return wrapper;
    }

    private static TableLayoutPanel CreateTwoColumnInputs(DarkNumericInput left, DarkNumericInput right, Func<int, int> scale)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = scale(32),
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, scale(6))
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        left.Dock = DockStyle.Fill;
        left.Margin = new Padding(0, 0, scale(3), 0);
        right.Dock = DockStyle.Fill;
        right.Margin = new Padding(scale(3), 0, 0, 0);
        grid.Controls.Add(left, 0, 0);
        grid.Controls.Add(right, 1, 0);
        return grid;
    }

    private static void ConfigureSingleInput(DarkNumericInput input, Func<int, int> scale)
    {
        input.Dock = DockStyle.Top;
        input.Height = scale(32);
        input.Margin = new Padding(0, 0, 0, scale(6));
    }

    private static Label CreateSectionCaption(string text, Func<int, int> scale) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        AutoSize = true,
        Font = Typography.Caption,
        ForeColor = ThemePalette.Muted,
        BackColor = ThemePalette.Surface,
        Margin = new Padding(0, scale(4), 0, scale(4))
    };

    private static Label CreateFieldLabel(string text, Func<int, int> scale) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        AutoSize = true,
        Font = Typography.Caption,
        ForeColor = ThemePalette.TextSecondary,
        BackColor = ThemePalette.Surface,
        Margin = new Padding(0, scale(2), 0, scale(3))
    };
}
