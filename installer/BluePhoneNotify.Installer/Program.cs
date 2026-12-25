using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace BluePhoneNotify.Installer;

internal static class SetupProgram
{
    public const string AppId = "BluePhoneNotify";
    public const string DisplayName = "BluePhoneNotify · 手机模拟器与消息同步";
    public const string Publisher = "chunlan1995";
    public const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BluePhoneNotify";

    [STAThread]
    private static int Main(string[] args)
    {
        bool silent = args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
        bool noShortcuts = args.Contains("--no-shortcuts", StringComparer.OrdinalIgnoreCase);
        bool noLaunch = args.Contains("--no-launch", StringComparer.OrdinalIgnoreCase);
        string installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            AppId);

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
            {
                installDir = Path.GetFullPath(args[i]["--dir=".Length..].Trim('"'));
            }
            else if (args[i].Equals("--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                installDir = Path.GetFullPath(args[++i].Trim('"'));
            }
        }

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.0.0";

        if (silent)
        {
            try
            {
                InstallEngine.PerformInstall(
                    installDir,
                    version,
                    createDesktopShortcut: !noShortcuts,
                    createStartMenuShortcut: !noShortcuts,
                    registerUninstall: !noShortcuts,
                    progress: null);
                if (!noLaunch)
                {
                    InstallEngine.LaunchInstalledApp(installDir);
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        using var form = new SetupWizardForm(installDir, version);
        System.Windows.Forms.Application.Run(form);
        return form.InstallSucceeded ? 0 : 1;
    }
}

internal static class InstallEngine
{
    public static void PerformInstall(
        string targetDir,
        string version,
        bool createDesktopShortcut,
        bool createStartMenuShortcut,
        bool registerUninstall,
        Action<int, string>? progress)
    {
        targetDir = Path.GetFullPath(targetDir);
        progress?.Invoke(10, "正在检查运行中的旧版进程…");
        StopRunningProcessesInDirectory(targetDir);

        Directory.CreateDirectory(targetDir);

        progress?.Invoke(25, "正在解压核心程序与投屏引擎组件（保留已有 Data 数据）…");
        using var payloadStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("安装包内未找到 payload.zip 资源。");

        using (var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read))
        {
            int total = Math.Max(1, archive.Entries.Count);
            int index = 0;
            foreach (var entry in archive.Entries)
            {
                index++;
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                string destination = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                if (!destination.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("非法安装路径条目：" + entry.FullName);
                }

                // Never overwrite user's Data folder contents if any ever existed
                string relative = Path.GetRelativePath(targetDir, destination);
                if (relative.StartsWith("Data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);

                int pct = 25 + (int)Math.Round(index * 50.0 / total);
                progress?.Invoke(pct, $"正在写入：{entry.Name}");
            }
        }

        string exePath = Path.Combine(targetDir, "PhoneNotify.exe");
        string uninstallerScript = Path.Combine(targetDir, "Uninstall-BluePhoneNotify.ps1");
        WriteUninstallerScript(uninstallerScript, targetDir);

        if (createDesktopShortcut)
        {
            progress?.Invoke(82, "正在创建桌面快捷方式…");
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BluePhoneNotify.lnk");
            CreateShortcut(desktopLnk, exePath, targetDir, SetupProgram.DisplayName);
        }

        if (createStartMenuShortcut)
        {
            progress?.Invoke(90, "正在创建开始菜单快捷方式…");
            string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BluePhoneNotify");
            Directory.CreateDirectory(startMenuDir);
            CreateShortcut(Path.Combine(startMenuDir, "BluePhoneNotify.lnk"), exePath, targetDir, SetupProgram.DisplayName);
        }

        if (registerUninstall)
        {
            progress?.Invoke(96, "正在注册 Windows 应用卸载信息…");
            RegisterWindowsUninstaller(targetDir, exePath, uninstallerScript, version);
        }

        progress?.Invoke(100, "✓ 安装完成！");
    }

    public static void LaunchInstalledApp(string targetDir)
    {
        string exePath = Path.Combine(targetDir, "PhoneNotify.exe");
        if (File.Exists(exePath))
        {
            Process.Start(new ProcessStartInfo(exePath)
            {
                WorkingDirectory = targetDir,
                UseShellExecute = true
            });
        }
    }

    private static void StopRunningProcessesInDirectory(string targetDir)
    {
        foreach (string procName in new[] { "PhoneNotify", "scrcpy" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) &&
                        path.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    private static void CreateShortcut(string lnkPath, string targetExe, string workingDir, string description)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                return;
            }

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null)
            {
                return;
            }

            try
            {
                dynamic shortcut = shell.CreateShortcut(lnkPath);
                shortcut.TargetPath = targetExe;
                shortcut.WorkingDirectory = workingDir;
                shortcut.IconLocation = targetExe + ",0";
                shortcut.Description = description;
                shortcut.Save();
                Marshal.FinalReleaseComObject(shortcut);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        catch
        {
        }
    }

    private static void RegisterWindowsUninstaller(string targetDir, string exePath, string uninstallerPs1, string version)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SetupProgram.UninstallRegPath);
            if (key == null)
            {
                return;
            }

            long totalBytes = Directory.GetFiles(targetDir, "*", SearchOption.TopDirectoryOnly)
                .Sum(f => new FileInfo(f).Length);

            string uninstallCmd = $"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{uninstallerPs1}\"";
            key.SetValue("DisplayName", "BluePhoneNotify");
            key.SetValue("DisplayVersion", version);
            key.SetValue("Publisher", SetupProgram.Publisher);
            key.SetValue("DisplayIcon", exePath);
            key.SetValue("InstallLocation", targetDir);
            key.SetValue("UninstallString", uninstallCmd);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(totalBytes / 1024), RegistryValueKind.DWord);
        }
        catch
        {
        }
    }

    private static void WriteUninstallerScript(string scriptPath, string targetDir)
    {
        string content = $$"""
Add-Type -AssemblyName System.Windows.Forms
$installDir = '{{targetDir.Replace("'", "''")}}'
$ans = [System.Windows.Forms.MessageBox]::Show(
    "确定要卸载 BluePhoneNotify 吗？`r`n（您的 Data 本地短信与键位配置目录将默认安全保留）",
    "卸载 BluePhoneNotify",
    [System.Windows.Forms.MessageBoxButtons]::YesNo,
    [System.Windows.Forms.MessageBoxIcon]::Question)
if ($ans -ne [System.Windows.Forms.DialogResult]::Yes) { exit 0 }

Get-Process -Name 'PhoneNotify','scrcpy' -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path -and $_.Path.StartsWith($installDir, [System.StringComparison]::OrdinalIgnoreCase)) {
            Stop-Process -Id $_.Id -Force
        }
    } catch {}
}
Start-Sleep -Milliseconds 400

$desktopLnk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'BluePhoneNotify.lnk'
if (Test-Path $desktopLnk) { Remove-Item -LiteralPath $desktopLnk -Force -ErrorAction SilentlyContinue }

$startMenuDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'BluePhoneNotify'
if (Test-Path $startMenuDir) { Remove-Item -LiteralPath $startMenuDir -Recurse -Force -ErrorAction SilentlyContinue }

Remove-Item -Path 'HKCU:\{{SetupProgram.UninstallRegPath}}' -Recurse -Force -ErrorAction SilentlyContinue

Get-ChildItem -LiteralPath $installDir -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'Data' } | ForEach-Object {
    try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue } catch {}
}

$remaining = @(Get-ChildItem -LiteralPath $installDir -Force -ErrorAction SilentlyContinue)
if ($remaining.Count -eq 0) {
    Start-Process -WindowStyle Hidden cmd.exe -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$installDir`""
} else {
    [System.Windows.Forms.MessageBox]::Show(
        "BluePhoneNotify 程序已卸载。`r`n您的个人数据已保留在：$installDir\Data",
        "卸载完成",
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
}
""";
        File.WriteAllText(scriptPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}

internal sealed class SetupWizardForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    private static readonly Color BgDark = Color.FromArgb(20, 23, 30);
    private static readonly Color SurfaceDark = Color.FromArgb(30, 35, 46);
    private static readonly Color BorderDark = Color.FromArgb(56, 65, 84);
    private static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
    private static readonly Color AccentBottom = Color.FromArgb(37, 99, 235);
    private static readonly Color TextPrimary = Color.FromArgb(244, 247, 252);
    private static readonly Color TextMuted = Color.FromArgb(148, 160, 184);

    private readonly TextBox _dirBox;
    private readonly CheckBox _desktopCheck;
    private readonly CheckBox _startMenuCheck;
    private readonly CheckBox _launchCheck;
    private readonly Label _statusLabel;
    private readonly Panel _progressFill;
    private readonly Button _installBtn;
    private readonly Button _browseBtn;
    private readonly string _version;

    private bool _installing;
    private bool _completed;

    public bool InstallSucceeded => _completed;

    public SetupWizardForm(string defaultDir, string version)
    {
        _version = version;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);

        int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        Text = $"BluePhoneNotify v{version} 安装向导";
        Font = new Font("Microsoft YaHei UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(S(540), S(386));
        BackColor = BgDark;
        ForeColor = TextPrimary;

        try
        {
            using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
            if (iconStream != null)
            {
                Icon = new Icon(iconStream);
            }
        }
        catch
        {
        }

        HandleCreated += (_, _) =>
        {
            int dark = 1;
            int caption = (30 << 16) | (23 << 8) | 20;
            int text = (252 << 16) | (247 << 8) | 244;
            _ = DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            _ = DwmSetWindowAttribute(Handle, 35, ref caption, 4);
            _ = DwmSetWindowAttribute(Handle, 36, ref text, 4);
        };

        // Hero Banner
        var hero = new Panel
        {
            Dock = DockStyle.Top,
            Height = S(96),
            BackColor = Color.FromArgb(16, 20, 28)
        };
        hero.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var grad = new LinearGradientBrush(hero.ClientRectangle, Color.FromArgb(24, 36, 66), Color.FromArgb(15, 19, 28), LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(grad, hero.ClientRectangle);

            var iconRect = new RectangleF(S(24), S(22), S(52), S(52));
            DrawEmblem(g, iconRect);

            TextRenderer.DrawText(
                g,
                $"BluePhoneNotify  v{_version}",
                new Font("Microsoft YaHei UI", 14f, FontStyle.Bold),
                new Rectangle(S(90), S(22), hero.Width - S(110), S(28)),
                TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(
                g,
                "Android USB 手机实时模拟器 · 原生键鼠映射 · 短信与通知本地同步",
                new Font("Microsoft YaHei UI", 9f),
                new Rectangle(S(90), S(52), hero.Width - S(110), S(22)),
                TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            using var linePen = new Pen(BorderDark, 1f);
            g.DrawLine(linePen, 0, hero.Height - 1, hero.Width, hero.Height - 1);
        };

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(S(24), S(18), S(24), S(18)),
            BackColor = BgDark
        };

        var dirLabel = new Label
        {
            Text = "安装目标目录（升级安装会自动保留已有 Data 数据）：",
            AutoSize = true,
            ForeColor = TextMuted,
            Location = new Point(S(24), S(16))
        };

        var dirHost = new Panel
        {
            Bounds = new Rectangle(S(24), S(40), S(402), S(34)),
            BackColor = SurfaceDark,
            Padding = new Padding(S(8), S(7), S(8), S(5))
        };
        dirHost.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderDark, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, dirHost.Width - 1, dirHost.Height - 1);
        };

        _dirBox = new TextBox
        {
            Text = defaultDir,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = SurfaceDark,
            ForeColor = TextPrimary
        };
        dirHost.Controls.Add(_dirBox);

        _browseBtn = CreateStyledButton("浏览…", primary: false, new Rectangle(S(434), S(40), S(82), S(34)));
        _browseBtn.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "选择 BluePhoneNotify 安装目录",
                SelectedPath = _dirBox.Text
            };
            if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
            {
                _dirBox.Text = fbd.SelectedPath;
            }
        };

        _desktopCheck = new CheckBox
        {
            Text = "创建桌面快捷方式 (BluePhoneNotify)",
            Checked = true,
            AutoSize = true,
            ForeColor = TextPrimary,
            Location = new Point(S(26), S(88))
        };
        _startMenuCheck = new CheckBox
        {
            Text = "添加到 Windows 开始菜单与已安装应用列表",
            Checked = true,
            AutoSize = true,
            ForeColor = TextPrimary,
            Location = new Point(S(26), S(116))
        };
        _launchCheck = new CheckBox
        {
            Text = "安装完成后立即启动 BluePhoneNotify",
            Checked = true,
            AutoSize = true,
            ForeColor = TextPrimary,
            Location = new Point(S(26), S(144))
        };

        var progressTrack = new Panel
        {
            Bounds = new Rectangle(S(24), S(186), S(492), S(8)),
            BackColor = SurfaceDark
        };
        _progressFill = new Panel
        {
            Bounds = new Rectangle(0, 0, 0, S(8)),
            BackColor = AccentBlue
        };
        progressTrack.Controls.Add(_progressFill);

        _statusLabel = new Label
        {
            Text = "准备就绪 · 无需预先安装 .NET 运行时，开箱即用",
            AutoSize = false,
            Bounds = new Rectangle(S(24), S(200), S(492), S(22)),
            ForeColor = TextMuted,
            Font = new Font("Microsoft YaHei UI", 8.75f)
        };

        var cancelBtn = CreateStyledButton("关闭", primary: false, new Rectangle(S(318), S(234), S(92), S(36)));
        cancelBtn.Click += (_, _) =>
        {
            if (!_installing)
            {
                Close();
            }
        };

        _installBtn = CreateStyledButton("立即安装", primary: true, new Rectangle(S(418), S(234), S(98), S(36)));
        _installBtn.Click += async (_, _) => await RunInstallClickedAsync(progressTrack.Width);

        body.Controls.AddRange([
            dirLabel, dirHost, _browseBtn,
            _desktopCheck, _startMenuCheck, _launchCheck,
            progressTrack, _statusLabel,
            cancelBtn, _installBtn
        ]);

        Controls.Add(body);
        Controls.Add(hero);
    }

    private async Task RunInstallClickedAsync(int maxBarWidth)
    {
        if (_installing)
        {
            return;
        }

        if (_completed)
        {
            if (_launchCheck.Checked)
            {
                InstallEngine.LaunchInstalledApp(_dirBox.Text.Trim());
            }

            Close();
            return;
        }

        string target = _dirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            MessageBox.Show(this, "请选择有效的安装目录。", "安装提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _installing = true;
        _installBtn.Enabled = false;
        _browseBtn.Enabled = false;
        _dirBox.ReadOnly = true;

        bool desktop = _desktopCheck.Checked;
        bool startMenu = _startMenuCheck.Checked;

        try
        {
            await Task.Run(() =>
            {
                InstallEngine.PerformInstall(
                    target,
                    _version,
                    desktop,
                    startMenu,
                    registerUninstall: startMenu,
                    (pct, msg) =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke((Action)(() =>
                            {
                                _progressFill.Width = (int)Math.Round(maxBarWidth * Math.Clamp(pct, 0, 100) / 100.0);
                                _statusLabel.Text = msg;
                            }));
                        }
                    });
            });

            _completed = true;
            _installing = false;
            _installBtn.Text = _launchCheck.Checked ? "启动并完成" : "完成";
            _installBtn.Enabled = true;

            if (_launchCheck.Checked)
            {
                InstallEngine.LaunchInstalledApp(target);
                Close();
            }
        }
        catch (Exception ex)
        {
            _installing = false;
            _installBtn.Enabled = true;
            _browseBtn.Enabled = true;
            _dirBox.ReadOnly = false;
            _statusLabel.Text = "安装失败：" + ex.Message;
            MessageBox.Show(this, ex.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static Button CreateStyledButton(string text, bool primary, Rectangle bounds)
    {
        var btn = new Button
        {
            Text = text,
            Bounds = bounds,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? AccentBlue : SurfaceDark,
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            Font = new Font("Microsoft YaHei UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular)
        };
        btn.FlatAppearance.BorderColor = primary ? AccentBottom : BorderDark;
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private static void DrawEmblem(Graphics g, RectangleF bounds)
    {
        using var bgBrush = new LinearGradientBrush(bounds, Color.FromArgb(42, 68, 124), Color.FromArgb(19, 28, 52), LinearGradientMode.ForwardDiagonal);
        using var borderPen = new Pen(AccentBlue, 2f);
        g.FillEllipse(bgBrush, bounds);
        g.DrawEllipse(borderPen, bounds);

        float pw = bounds.Width * 0.42f;
        float ph = bounds.Height * 0.60f;
        var phone = new RectangleF(bounds.X + (bounds.Width - pw) / 2f, bounds.Y + (bounds.Height - ph) / 2f, pw, ph);
        using var phoneBrush = new LinearGradientBrush(phone, AccentBlue, AccentBottom, LinearGradientMode.Vertical);
        g.FillRectangle(phoneBrush, phone);

        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float cr = bounds.Width * 0.11f;
        using var ringPen = new Pen(Color.White, 2f);
        g.DrawEllipse(ringPen, cx - cr, cy - cr, cr * 2f, cr * 2f);
    }
}
