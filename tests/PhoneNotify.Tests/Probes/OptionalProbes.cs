using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.UI.Windowing;

namespace PhoneNotify.Tests.Probes;

/// <summary>
/// Opt-in live/visual probes moved cleanly out of the production binary into the test runner.
/// Never executed during normal automated build.ps1 runs.
/// </summary>
internal static class OptionalProbes
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint operation);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("SDL3.dll")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_Init(uint flags);
    [DllImport("SDL3.dll")] private static extern IntPtr SDL_CreateWindow(string title, int w, int h, ulong flags);
    [DllImport("SDL3.dll")] private static extern IntPtr SDL_CreateRenderer(IntPtr window, string? name);
    [DllImport("SDL3.dll")] private static extern void SDL_SetWindowPosition(IntPtr window, int x, int y);
    [DllImport("SDL3.dll")] private static extern void SDL_SetHint(string name, string value);
    [DllImport("SDL3.dll")] private static extern void SDL_ShowWindow(IntPtr window);
    [DllImport("SDL3.dll")] private static extern uint SDL_GetWindowProperties(IntPtr window);
    [DllImport("SDL3.dll")] private static extern IntPtr SDL_GetPointerProperty(uint properties, string name, IntPtr fallback);
    [DllImport("SDL3.dll")] private static extern void SDL_SetRenderDrawColor(IntPtr renderer, byte r, byte g, byte b, byte a);
    [DllImport("SDL3.dll")] private static extern void SDL_RenderClear(IntPtr renderer);
    [DllImport("SDL3.dll")] private static extern void SDL_RenderPresent(IntPtr renderer);
    [DllImport("SDL3.dll")] private static extern void SDL_PumpEvents();
    [DllImport("SDL3.dll")] private static extern void SDL_RenderFillRect(IntPtr renderer, ref FloatRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct FloatRect { public float X, Y, W, H; }

    private static string Root => AppContext.BaseDirectory;

    private static void CaptureScreenRect(Graphics graphics, Rectangle rect)
    {
        IntPtr target = graphics.GetHdc();
        IntPtr source = GetDC(IntPtr.Zero);
        try
        {
            Assert.True(BitBlt(target, 0, 0, rect.Width, rect.Height, source, rect.X, rect.Y, 0x40CC0020), "Screen BitBlt failed");
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, source);
            graphics.ReleaseHdc(target);
        }
    }

    public static int RunNativeSdlSource(string handlePath)
    {
        string dll = Path.GetFullPath(Path.Combine(Root, "../../Data/scrcpy-5.0.1/scrcpy-win64-v5.0.1/SDL3.dll"));
        NativeLibrary.SetDllImportResolver(typeof(OptionalProbes).Assembly, (name, _, _) =>
            name == "SDL3.dll" ? NativeLibrary.Load(dll) : IntPtr.Zero);

        Assert.True(SDL_Init(0x20), "SDL video init failed");
        SDL_SetHint("SDL_WINDOW_ACTIVATE_WHEN_SHOWN", "0");
        IntPtr window = SDL_CreateWindow("PhoneNotify synthetic SDL video", 640, 360, 0x18);
        Assert.True(window != IntPtr.Zero, "SDL window creation failed");
        SDL_SetWindowPosition(window, -32000, -32000);
        IntPtr renderer = SDL_CreateRenderer(window, null);
        Assert.True(renderer != IntPtr.Zero, "SDL renderer creation failed");
        SDL_ShowWindow(window);

        IntPtr hwnd = SDL_GetPointerProperty(SDL_GetWindowProperties(window), "SDL.window.win32.hwnd", IntPtr.Zero);
        ShowWindow(hwnd, 4);
        File.WriteAllText(handlePath, hwnd.ToInt64().ToString());

        for (int frame = 0; frame < 9000; frame++)
        {
            SDL_PumpEvents();
            SDL_SetRenderDrawColor(renderer, 0, (byte)(frame % 2 == 0 ? 0 : 255), (byte)(frame % 2 == 0 ? 255 : 0), 255);
            SDL_RenderClear(renderer);
            SDL_SetRenderDrawColor(renderer, 255, 255, 255, 255);
            var stripe = new FloatRect { X = frame % 600, Y = 240, W = 30, H = 40 };
            SDL_RenderFillRect(renderer, ref stripe);
            SDL_SetRenderDrawColor(renderer, 255, 0, 0, 255);
            var corner = new FloatRect { W = 128, H = 72 };
            SDL_RenderFillRect(renderer, ref corner);
            SDL_RenderPresent(renderer);
            Thread.Sleep(33);
        }

        return 0;
    }

    private sealed class VisualProbeHost : Form
    {
        public int NativeBegin, NativeEnd, MoveSteps, SizeSteps;
        public bool ManualDrag;
        private WindowDragController? _drag;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle = (p.ExStyle & ~NativeMethods.WsExAppWindow) |
                            NativeMethods.WsExToolWindow |
                            (ManualDrag ? 0 : NativeMethods.WsExNoActivate);
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (ManualDrag)
            {
                _drag ??= new WindowDragController(this);
                if (_drag.HandleMessage(ref m))
                {
                    return;
                }
            }

            if (m.Msg == NativeMethods.WmEnterSizeMove) NativeBegin++;
            if (m.Msg == NativeMethods.WmExitSizeMove) NativeEnd++;
            if (NativeBegin > NativeEnd)
            {
                if (m.Msg == NativeMethods.WmMove) MoveSteps++;
                if (m.Msg == NativeMethods.WmSize) SizeSteps++;
            }

            base.WndProc(ref m);
        }
    }

    public static int RunVisualResizeProbe(bool manualDrag)
    {
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.SystemAware);
        IntPtr foreground = GetForegroundWindow();
        string handleFile = Path.Combine(Root, "resize-source-hwnd.txt");
        File.Delete(handleFile);

        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("--native-source");
        info.ArgumentList.Add(handleFile);

        using var process = Process.Start(info)!;
        using var host = new VisualProbeHost
        {
            ManualDrag = manualDrag,
            TopMost = manualDrag,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            ClientSize = new Size(1060, 720),
            FormBorderStyle = manualDrag ? FormBorderStyle.Sizable : FormBorderStyle.None,
            Text = "PhoneNotify 拖窗验证：请拖动标题栏，再拖动右下角缩放"
        };
        using var dir = new TempTestDirectory("visual");
        using var app = Program.BuildApplication(new AppPaths(dir.Path), previewMode: true);
        var monitor = app.MainForm;

        try
        {
            TestRunner.PumpUntil(() => File.Exists(handleFile));
            IntPtr sourceHwnd = new(long.Parse(File.ReadAllText(handleFile).Trim()));
            ScrcpyVideoProcess.PrepareOffscreenVideoWindow(sourceHwnd);

            monitor.TopLevel = false;
            monitor.FormBorderStyle = FormBorderStyle.None;
            monitor.Dock = DockStyle.Fill;
            host.Controls.Add(monitor);
            monitor.Show();

            var area = Screen.FromHandle(foreground).WorkingArea;
            host.Location = manualDrag
                ? new Point(area.Left + (area.Width - host.Width) / 2, area.Top + (area.Height - host.Height) / 2)
                : new Point(area.Right - host.Width - 24, area.Bottom - host.Height - 24);
            host.Show();
            ShowWindow(host.Handle, 4);
            Assert.True(IsWindowVisible(host.Handle), "Visual test host is hidden");

            monitor.PreviewWorkbench(editing: false);
            var wb = monitor.Workbench!;
            wb.AttachExternalVideoForTesting(sourceHwnd);
            host.Refresh();
            TestRunner.AwaitOnUiThread(Task.Delay(500));

            var samples = new HashSet<int>();
            if (manualDrag)
            {
                var deadline = DateTime.UtcNow.AddMinutes(3);
                while (host.MoveSteps == 0 || host.SizeSteps == 0 || host.NativeBegin != host.NativeEnd)
                {
                    if (DateTime.UtcNow > deadline || host.IsDisposed)
                    {
                        throw new Exception("Manual drag/resize was not completed");
                    }

                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(10);
                }
            }
            else
            {
                for (int i = 0; i < 16; i++)
                {
                    var size = new Size(960 + i % 4 * 35, 680 + i % 3 * 20);
                    host.Bounds = new Rectangle(area.Right - size.Width - 24 - i % 3 * 8, area.Bottom - size.Height - 24, size.Width, size.Height);
                    monitor.PerformLayout();
                    wb.FitLiveVideo();
                    Thread.Sleep(90);
                    DwmFlush();

                    var rect = wb.CanvasControl.RectangleToScreen(wb.CanvasControl.ClientRectangle);
                    using var image = new Bitmap(rect.Width, rect.Height);
                    using (var g = Graphics.FromImage(image)) CaptureScreenRect(g, rect);
                    var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
                    samples.Add(pixel.ToArgb());
                    Assert.True((pixel.B > 200 && pixel.R < 30) || (pixel.G > 200 && pixel.R < 30), "Composed canvas blank: " + pixel);
                    System.Windows.Forms.Application.DoEvents();
                }

                Assert.True(samples.Count >= 2, "Composed video froze during resize");
                Assert.Equal(foreground, GetForegroundWindow(), "Visual test stole foreground focus");
            }

            File.WriteAllText(
                Path.Combine(Root, manualDrag ? "native-drag-result.txt" : "visual-resize-result.txt"),
                "PASS: bundled SDL3 animated source verified with DWM composition.");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Root, manualDrag ? "native-drag-failure.txt" : "visual-resize-failure.txt"), ex.ToString());
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    // Explicit opt-in live device probe (never executed in normal build.ps1).
    public static int RunLiveScreenProbe(string adbPath, string serial)
    {
        string folder = Path.Combine(Root, "live-screen");
        Directory.CreateDirectory(folder);

        var paths = new AppPaths(Path.Combine(Root, "Data"));
        var adb = new AdbClient(adbPath);
        var extractor = new BundledToolsExtractor(paths);
        var hub = new ControlChannelHub(new ScrcpyControlChannelFactory(adb, extractor));
        var screenService = new PhysicalScreenService(adb, hub, new ScreenJournalStore(paths.ScreenJournalPath));

        Process? stream = null;
        bool settingsOpened = false;
        string stayAwake = adb.ShellAsync(serial, "settings get global stay_on_while_plugged_in").GetAwaiter().GetResult().Trim();

        try
        {
            Assert.Equal(PanelPowerState.On, screenService.ReadPanelStateAsync(serial).GetAwaiter().GetResult(),
                "Live probe requires panel initially ON");

            adb.ShellAsync(serial, "am start -W -a android.settings.SETTINGS").GetAwaiter().GetResult();
            settingsOpened = true;
            Thread.Sleep(1000);

            string activities = adb.ShellAsync(serial, "dumpsys activity activities").GetAwaiter().GetResult();
            Assert.True(Regex.IsMatch(activities, @"topResumedActivity=.*com\.android\.settings/"),
                "Settings must be foreground");

            string scrcpyExe = extractor.EnsureScrcpy();
            // Shared control channel handles BOTH physical screen off AND touch injection!
            var channel = hub.AcquireAsync(serial, ScrcpyChannelRole.Workbench, stayAwake: false).GetAwaiter().GetResult();

            var info = new ProcessStartInfo(scrcpyExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(scrcpyExe)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.Environment["ADB"] = adbPath;
            foreach (string arg in new[] { "--serial=" + serial, "--no-audio", "--no-control", "--no-power-on", "--no-playback", "--record=" + Path.Combine(folder, "stream.mp4"), "--time-limit=12", "--video-bit-rate=4M" })
            {
                info.ArgumentList.Add(arg);
            }

            stream = Process.Start(info)!;
            var stdout = stream.StandardOutput.ReadToEndAsync();
            var stderr = stream.StandardError.ReadToEndAsync();
            Thread.Sleep(1200);
            Assert.False(stream.HasExited, "Live video failed to start");

            screenService.SetAsync(serial, on: false).GetAwaiter().GetResult();
            Assert.Equal(PanelPowerState.Off, screenService.ReadPanelStateAsync(serial).GetAwaiter().GetResult(), "Panel must be OFF");

            var tools = new DeviceToolsService(adb, new AppPaths(folder));
            string beforePath = tools.CaptureScreenshotAsync(serial).GetAwaiter().GetResult();
            using var beforeImg = Image.FromFile(beforePath);
            var size = beforeImg.Size;

            void Swipe(bool reverse)
            {
                int x = size.Width / 2;
                int y0 = (int)(size.Height * (reverse ? 0.35 : 0.75));
                int y1 = (int)(size.Height * (reverse ? 0.75 : 0.35));
                try
                {
                    channel.SendTouch(99, TouchAction.Down, new Point(x, y0), size);
                    for (int step = 1; step <= 32; step++)
                    {
                        Thread.Sleep(25);
                        channel.SendTouch(99, TouchAction.Move, new Point(x, y0 + (y1 - y0) * step / 32), size);
                    }

                    Thread.Sleep(120);
                }
                finally
                {
                    channel.SendTouch(99, TouchAction.Up, new Point(x, y1), size);
                }

                Thread.Sleep(500);
            }

            Swipe(false);
            Swipe(true);

            stream.WaitForExit();
            Assert.Equal(0, stream.ExitCode, "Video recording exited non-zero");
            File.WriteAllText(Path.Combine(folder, "scrcpy.log"), stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult());

            hub.ReleaseAsync(serial, ScrcpyChannelRole.Workbench).GetAwaiter().GetResult();
            var failures = screenService.RestoreAllAsync().GetAwaiter().GetResult();
            Assert.Equal(0, failures.Count, "RestoreAll must succeed");
            Assert.Equal(PanelPowerState.On, screenService.ReadPanelStateAsync(serial).GetAwaiter().GetResult(), "Panel must restore ON");
            Assert.Equal(stayAwake, adb.ShellAsync(serial, "settings get global stay_on_while_plugged_in").GetAwaiter().GetResult().Trim(),
                "stay_on_while_plugged_in must remain untouched");

            Console.WriteLine("PASS: live screen probe completed with unified single control channel.");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(folder, "failure.txt"), ex.ToString());
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            screenService.RestoreAllAsync().GetAwaiter().GetResult();
            hub.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if (stream != null)
            {
                if (!stream.HasExited) stream.Kill();
                stream.Dispose();
            }

            if (settingsOpened)
            {
                try { adb.ShellAsync(serial, "input keyevent KEYCODE_BACK").GetAwaiter().GetResult(); } catch { }
            }
        }
    }
}
