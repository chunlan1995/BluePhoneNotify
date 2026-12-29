using System.Text.Json;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.Tests.Fakes;
using PhoneNotify.UI.Workbench;

namespace PhoneNotify.Tests.Suites;

internal static class InputAndWorkbenchTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("Input/IsInputFocused, ShouldRecenter & TwoFingerSwipePoints geometry", () =>
        {
            Assert.True(InputMapperEngine.IsInputFocused((IntPtr)1, (IntPtr)1, (IntPtr)2, false), "Overlay focused");
            Assert.True(InputMapperEngine.IsInputFocused((IntPtr)2, (IntPtr)1, (IntPtr)2, false), "Standalone EmulatorForm host focused");
            Assert.False(InputMapperEngine.IsInputFocused((IntPtr)3, (IntPtr)1, (IntPtr)2, true), "Unrelated window");

            var profile = new GameProfile();
            Assert.False(InputMapperEngine.ShouldRecenter(new Point(650, 450), new Size(1000, 1000), profile), "Inside look range");
            Assert.True(InputMapperEngine.ShouldRecenter(new Point(990, 450), new Size(1000, 1000), profile), "Outside look range");

            var start = ViewportMath.TwoFingerSwipePoints(new Size(2400, 1080), 0, 24);
            var end = ViewportMath.TwoFingerSwipePoints(new Size(2400, 1080), 24, 24);
            Assert.True(start.First.X != start.Second.X && end.First.Y < start.First.Y && end.First.Y == end.Second.Y,
                "Two-finger swipe must move upward in parallel");
        });

        runner.Add("Input/Sub-pixel FPS mouse look accumulation preserves slow movement", () =>
        {
            var engine = new InputMapperEngine();
            var profile = new GameProfile { Fps = true, Sensitivity = 0.25f, VerticalSensitivity = 0.5f, AimX = 0.5f, AimY = 0.5f };
            var screen = new Size(2000, 1000);
            engine.BeginPlayMode(profile, _ => false);

            var first = engine.Step(true, true, false, true, Point.Empty, screen, profile, _ => false);
            Assert.True(first.LockCursor && first.RecenterCursor, "First frame must lock and recenter cursor");

            var second = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
            Assert.Equal(1, second.Commands.Count);
            Assert.Equal(TouchAction.Down, second.Commands[0].Action);
            Assert.Equal(new Point(1000, 500), second.Commands[0].Point);

            for (int i = 0; i < 3; i++)
            {
                var sub = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
                Assert.Equal(0, sub.Commands.Count, "Sub-pixel below 1px should accumulate without jitter");
            }

            var moved = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
            Assert.Equal(1, moved.Commands.Count);
            Assert.Equal(TouchAction.Move, moved.Commands[0].Action);
            Assert.Equal(new Point(1001, 500), moved.Commands[0].Point);
        });

        runner.Add("Input/FPS Alt Toggle & Hold free-cursor keeps WASD running while releasing Aim and LButton fire", () =>
        {
            var engine = new InputMapperEngine();
            var profile = new GameProfile
            {
                Fps = true,
                AltCursorMode = FreeCursorTriggerMode.Toggle
            };
            var screen = new Size(2000, 1000);
            var pressed = new HashSet<Keys> { Keys.W }; // Initially held W blocked until released

            engine.BeginPlayMode(profile, pressed.Contains);
            var blocked = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.Equal(0, blocked.Commands.Count, "Initially held W must stay blocked");

            // Release W, then press W + LButton fire + move mouse -> Wheel, Fire, and Aim all engage!
            pressed.Clear();
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);

            pressed.Add(Keys.W);
            pressed.Add(Keys.LButton);
            var engage = engine.Step(true, true, false, true, new Point(10, 0), screen, profile, pressed.Contains);
            Assert.True(engage.LockCursor);
            Assert.True(engage.Commands.Any(c => c.PointerId == InputMapperEngine.WheelPointerId && c.Action == TouchAction.Down));
            Assert.True(engage.Commands.Any(c => c.PointerId == InputMapperEngine.AimPointerId && c.Action == TouchAction.Down));
            Assert.True(engage.Commands.Any(c => c.PointerId >= TouchSlotAllocator.FirstSlotId && c.Action == TouchAction.Down),
                "LButton fire must press down");

            // Tap Alt once (Toggle mode) -> Cursor unlocks, Aim & LButton fire release, WASD wheel MUST NOT release!
            pressed.Add(Keys.Menu);
            var altOpen = engine.Step(true, true, false, true, new Point(15, 0), screen, profile, pressed.Contains);
            Assert.False(altOpen.LockCursor, "Alt toggle must unlock cursor");
            Assert.True(engine.IsFreeCursorActive);
            Assert.True(altOpen.Commands.Any(c => c.PointerId == InputMapperEngine.AimPointerId && c.Action == TouchAction.Up),
                "Aim pointer must release on Alt");
            Assert.True(altOpen.Commands.Any(c => c.PointerId >= TouchSlotAllocator.FirstSlotId && c.Action == TouchAction.Up),
                "LButton fire pointer must release on Alt so inventory clicks don't shoot");
            Assert.False(altOpen.Commands.Any(c => c.PointerId == InputMapperEngine.WheelPointerId && c.Action == TouchAction.Up),
                "WASD movement wheel MUST keep running uninterrupted when Alt opens cursor!");

            // Release Alt physical key -> stays in FreeCursor because AltCursorMode == Toggle!
            pressed.Remove(Keys.Menu);
            var stillFree = engine.Step(true, true, false, true, new Point(10, 0), screen, profile, pressed.Contains);
            Assert.False(stillFree.LockCursor);
            Assert.True(engine.IsFreeCursorActive);

            // Tap Alt again -> returns to FPS locked crosshair! (LButton still held is blocked until re-clicked)
            pressed.Add(Keys.Menu);
            var altClose = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.True(altClose.LockCursor, "Second Alt tap must re-lock FPS cursor");
            Assert.False(engine.IsFreeCursorActive);

            // Focus loss still releases 100% of pointers including WASD wheel and returns to Browse mode
            var blur = engine.Step(true, isFocused: false, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.Equal(WorkbenchMode.Browse, blur.RequestedMode);
            Assert.Equal(0, engine.ActivePointerCount, "Focus loss must clear all active pointers");
        });

        runner.Add("Input/FreeLook eye, Shift sprint, TurboTap, Swipe, WheelUp weapon tap & RPG HoldKey camera", () =>
        {
            var engine = new InputMapperEngine();
            var screen = new Size(2000, 1000);
            var profile = new GameProfile
            {
                Fps = true,
                Radius = 0.10f,
                WheelSprintKey = Keys.LShiftKey,
                WheelSprintMultiplier = 1.6f,
                Bindings =
                [
                    new TouchBinding { Name = "小眼睛", Key = Keys.V, X = 0.75f, Y = 0.25f, Kind = TouchBindingKind.FreeLook, FreeLookSensitivity = 2.0f },
                    new TouchBinding { Name = "连点拾取", Key = Keys.F, X = 0.70f, Y = 0.60f, Kind = TouchBindingKind.TurboTap, TurboCps = 10 },
                    new TouchBinding { Name = "翻滚划屏", Key = Keys.E, X = 0.50f, Y = 0.80f, EndX = 0.50f, EndY = 0.40f, SwipeDurationMs = 100, Kind = TouchBindingKind.Swipe },
                    new TouchBinding { Name = "切主武器", Key = GameKeys.WheelUp, X = 0.45f, Y = 0.90f, Kind = TouchBindingKind.Tap }
                ]
            };

            var pressed = new HashSet<Keys>();
            engine.BeginPlayMode(profile, pressed.Contains);
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 0);

            // 1. WASD Wheel: Frame 0 anchors strictly at exact center (no same-frame Move collapse!), Frame +16ms moves to walk rim,
            //    Shift sprint pushes further radially, and switching direction (W -> D -> W) re-anchors at exact center with zero skew!
            var exactWheelCenter = new Point((int)(profile.WheelX * screen.Width), (int)(profile.WheelY * screen.Height));
            pressed.Add(Keys.W);
            var anchorStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 10);
            var anchorDown = anchorStep.Commands.Single(c => c.PointerId == InputMapperEngine.WheelPointerId);
            Assert.Equal(TouchAction.Down, anchorDown.Action);
            Assert.Equal(exactWheelCenter, anchorDown.Point, "Initial WASD frame must touch DOWN strictly at exact joystick center");

            var walkStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 28);
            int normalWheelY = walkStep.Commands.Last(c => c.PointerId == InputMapperEngine.WheelPointerId).Point.Y;
            Assert.Equal(exactWheelCenter.X, walkStep.Commands.Last(c => c.PointerId == InputMapperEngine.WheelPointerId).Point.X,
                "Pure W must have 0 horizontal skew");

            pressed.Add(Keys.LShiftKey);
            var sprintStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 34);
            int sprintWheelY = sprintStep.Commands.Last(c => c.PointerId == InputMapperEngine.WheelPointerId).Point.Y;
            Assert.True(sprintWheelY < normalWheelY - 40, "Shift sprint must push joystick further upward than normal walk");

            // Switch direction while sprinting (Shift+W -> Shift+D -> W): must lift, re-anchor at exactWheelCenter, and move dead-straight up!
            pressed.Remove(Keys.W);
            pressed.Add(Keys.D);
            var dirSwitchLift = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 40);
            Assert.True(dirSwitchLift.Commands.Any(c => c.PointerId == InputMapperEngine.WheelPointerId && c.Action == TouchAction.Up),
                "Changing displaced direction must lift finger to reset floating-joystick drift");
            var dirSwitchAnchor = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 58);
            Assert.Equal(exactWheelCenter, dirSwitchAnchor.Commands.Single(c => c.PointerId == InputMapperEngine.WheelPointerId).Point);
            var dirSwitchMoveD = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 76);
            var rightPt = dirSwitchMoveD.Commands.Single(c => c.PointerId == InputMapperEngine.WheelPointerId).Point;
            Assert.True(rightPt.X > exactWheelCenter.X + 80 && rightPt.Y == exactWheelCenter.Y, "Pure D after W must move dead-straight right");

            pressed.Remove(Keys.LShiftKey);
            pressed.Remove(Keys.D);
            pressed.Add(Keys.W);
            _ = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 80); // lift
            _ = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 98); // re-anchor center
            var backToW = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 116);
            var straightUpPt = backToW.Commands.Single(c => c.PointerId == InputMapperEngine.WheelPointerId).Point;
            Assert.Equal(new Point(exactWheelCenter.X, normalWheelY), straightUpPt,
                "Returning to W after Shift+D must land at exact 0-degree straight-up coordinate without drift");

            // 2. Hold V FreeLook Eye diverts mouse delta to FreeLookPointerId while keeping WASD running
            pressed.Add(Keys.V);
            var eyeDown = engine.Step(true, true, false, true, new Point(10, 0), screen, profile, pressed.Contains, nowMsOverride: 120);
            Assert.True(engine.IsFreeLookActive);
            Assert.True(eyeDown.Commands.Any(c => c.PointerId == InputMapperEngine.FreeLookPointerId && c.Action == TouchAction.Down));
            Assert.True(eyeDown.Commands.Any(c => c.PointerId == InputMapperEngine.FreeLookPointerId && c.Action == TouchAction.Move && c.Point.X == 1520),
                "FreeLook sensitivity 2.0x must move 1500 -> 1520 on +10 delta");
            pressed.Remove(Keys.V);
            var eyeUp = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 125);
            Assert.False(engine.IsFreeLookActive);
            Assert.True(eyeUp.Commands.Any(c => c.PointerId == InputMapperEngine.FreeLookPointerId && c.Action == TouchAction.Up));

            // 3. TurboTap (10 CPS = 100ms period, 24ms down / 76ms up)
            pressed.Add(Keys.F);
            var t0 = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 100);
            Assert.True(t0.Commands.Any(c => c.PointerId >= 10 && c.Action == TouchAction.Down), "Turbo initial down");
            var t1 = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 130);
            Assert.True(t1.Commands.Any(c => c.PointerId >= 10 && c.Action == TouchAction.Up), "Turbo duty cycle up");
            var t2 = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 210);
            Assert.True(t2.Commands.Any(c => c.PointerId >= 10 && c.Action == TouchAction.Down), "Turbo second pulse down");
            pressed.Remove(Keys.F);
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 220);

            // 4. Directional Swipe (100ms from Y=800 to Y=400)
            pressed.Add(Keys.E);
            var sStart = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 300);
            Assert.True(sStart.Commands.Any(c => c.Action == TouchAction.Down && c.Point == new Point(1000, 800)));
            var sMid = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 350);
            Assert.True(sMid.Commands.Any(c => c.Action == TouchAction.Move && c.Point == new Point(1000, 600)));
            var sEnd = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 405);
            Assert.True(sEnd.Commands.Any(c => c.Action == TouchAction.Up));
            pressed.Remove(Keys.E);

            // 5. WheelUp weapon tap pulse
            var wDown = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, wheelSteps: 1, nowMsOverride: 500);
            Assert.True(wDown.Commands.Any(c => c.Action == TouchAction.Down && c.Point == new Point(900, 900)));
            var wUp = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, wheelSteps: 0, nowMsOverride: 560);
            Assert.True(wUp.Commands.Any(c => c.Action == TouchAction.Up));

            // 6. RPG HoldKey Camera Mode (unlocked normally, locks only while RButton held)
            pressed.Clear();
            profile.EffectiveCameraMode = CameraControlMode.HoldKey;
            profile.CameraHoldKey = Keys.RButton;
            engine.BeginPlayMode(profile, pressed.Contains);
            var rpgIdle = engine.Step(true, true, false, true, new Point(10, 0), screen, profile, pressed.Contains, nowMsOverride: 600);
            Assert.False(rpgIdle.LockCursor, "RPG HoldKey camera must keep cursor free when RButton is not held");
            pressed.Add(Keys.RButton);
            var rpgHold1 = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains, nowMsOverride: 610);
            Assert.True(rpgHold1.LockCursor, "Holding RButton must engage RPG camera lock");
            var rpgHold2 = engine.Step(true, true, false, true, new Point(12, 0), screen, profile, pressed.Contains, nowMsOverride: 620);
            Assert.True(rpgHold2.Commands.Any(c => c.PointerId == InputMapperEngine.AimPointerId && c.Action == TouchAction.Down));
        });

        runner.Add("Workbench/Emulator daily controls: Back/Home/Recents, Chinese paste, scroll & APK/file drop", async () =>
        {
            using var dir = new TempTestDirectory("emu-daily");
            var paths = new AppPaths(dir.Path);
            var state = new FakeScenarioState();
            var fakeAdb = new FakeAdbClient(state);
            await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
            await using var controller = new WorkbenchController(
                fakeAdb,
                new FakeVideoProcessFactory(),
                hub,
                new GameProfileStore(paths.DataDirectory),
                paths,
                previewMode: true);

            var channel = new FakeControlChannel("usb", false, state);
            controller.AttachChannelForTesting(channel, new Size(1080, 2400));

            controller.SendAndroidBack();
            controller.SendAndroidHome();
            controller.SendAndroidAppSwitch();
            controller.SendVolumeStep(up: true);
            controller.ToggleNotificationPanel();
            controller.SendRotateDevice();

            Assert.True(channel.SentControlActions.Contains("back-or-screen-on"));
            Assert.True(channel.SentKeycodes.Any(k => k.Keycode == AndroidKeycodes.Home && k.Action == TouchAction.Down));
            Assert.True(channel.SentKeycodes.Any(k => k.Keycode == AndroidKeycodes.AppSwitch && k.Action == TouchAction.Down));
            Assert.True(channel.SentKeycodes.Any(k => k.Keycode == AndroidKeycodes.VolumeUp));
            Assert.True(channel.SentControlActions.Contains("expand-notifications"));
            Assert.True(channel.SentControlActions.Contains("rotate-device"));

            // ASCII goes via SendText; Chinese text goes via instant SetClipboard(paste: true)
            controller.PasteCoalesceIntervalMs = 25;
            controller.SendBrowseText("abc123");
            Assert.Equal("abc123", channel.SentTexts.Single());
            controller.SendBrowseText("你好模拟器");
            Assert.Equal(("你好模拟器", true), channel.SentClipboards.Single());
            await Task.Delay(45);

            // Rapid 1-char burst ('早','安','世','界' in <1ms) must coalesce instead of overwriting Android clipboard with only '界'!
            channel.SentClipboards.Clear();
            controller.SendBrowseText("早");
            controller.SendBrowseText("安");
            controller.SendBrowseText("世");
            controller.SendBrowseText("界");
            await Task.Delay(60);
            Assert.Equal("早安世界", string.Concat(channel.SentClipboards.Select(c => c.Text)),
                "Rapid multi-char CJK burst must preserve all characters in exact order (never keep only last character)");

            // Built-in default profile must include all 19 tuned keys out-of-the-box
            Assert.Equal(19, GameProfile.CreateDefault(fps: true).Bindings.Count, "Built-in Default profile must include all 19 bindings");

            // Phone clipboard sync event ignores echo of own sent clipboard and forwards external phone copies
            string? syncedFromPhone = null;
            controller.PhoneClipboardReceived += s => syncedFromPhone = s;
            channel.SimulatePhoneClipboard("安世界");
            Assert.Null(syncedFromPhone, "Own pasted clipboard must not echo back");
            channel.SimulatePhoneClipboard("手机端复制的验证码 8848");
            Assert.Equal("手机端复制的验证码 8848", syncedFromPhone);

            // Smooth scroll event
            await controller.SendBrowseScrollAsync(new Point(540, 1200), wheelDelta: -120);
            Assert.Equal(1, channel.SentScrolls.Count);
            Assert.True(channel.SentScrolls[0].VScroll < 0f);

            // Drag & drop: .apk triggers adb install -r, regular file triggers adb push to /sdcard/Download
            string sampleApk = Path.Combine(dir.Path, "demo.apk");
            string sampleDoc = Path.Combine(dir.Path, "photo.png");
            File.WriteAllText(sampleApk, "synthetic-apk");
            File.WriteAllText(sampleDoc, "synthetic-png");

            await controller.HandleDroppedFilesAsync([sampleApk, sampleDoc]);
            var adbCalls = state.SnapshotCalls();
            Assert.True(adbCalls.Any(c => c.Contains("install -r") && c.Contains("demo.apk")), "APK drop must invoke adb install -r");
            Assert.True(adbCalls.Any(c => c.Contains("push") && c.Contains("/sdcard/Download/photo-")), "File drop must push to /sdcard/Download");

            // Verify automatic keybinding persistence when leaving Edit mode (never lose edits on close/F8!)
            await using var realSaveController = new WorkbenchController(
                fakeAdb,
                new FakeVideoProcessFactory(),
                hub,
                new GameProfileStore(paths.DataDirectory),
                paths,
                previewMode: false);
            Assert.Equal("default", realSaveController.ActiveDescriptor.Id);
            realSaveController.TrySetMode(WorkbenchMode.Edit, _ => false);
            realSaveController.ActiveProfile.WheelX = 0.31f;
            realSaveController.MarkProfileDirty();
            realSaveController.TrySetMode(WorkbenchMode.Browse, _ => false); // leaving Edit must auto-save!

            string defaultJsonPath = Path.Combine(paths.DataDirectory, "mapping-default.json");
            Assert.True(File.Exists(defaultJsonPath), "Leaving Edit mode with dirty changes must auto-save mapping-default.json");
            var reloaded = new GameProfileStore(paths.DataDirectory).Load(realSaveController.ActiveDescriptor);
            Assert.True(Math.Abs(reloaded.WheelX - 0.31f) < 0.001f, "Auto-saved WheelX must persist on disk");

            // Verify custom profile naming & built-in profile renaming persistence
            var customDesc = realSaveController.CreateProfile("和平精英专属", copyCurrent: true);
            Assert.Equal("和平精英专属", customDesc.DisplayName);
            Assert.True(File.Exists(customDesc.FilePath), "Custom named profile file must exist on disk");

            var renamedDesc = realSaveController.RenameActiveProfile("暗区突围全键位");
            Assert.Equal("暗区突围全键位", renamedDesc.DisplayName);
            var listedAfterRename = new GameProfileStore(paths.DataDirectory).ListProfiles();
            Assert.True(listedAfterRename.Any(p => p.Id == renamedDesc.Id && p.DisplayName == "暗区突围全键位"),
                "Renamed custom profile name must reload from disk");

            // Verify multi-display screencap warning prefix (e.g. Xiaomi 17 Pro Max front + rear secondary display)
            // AND FLAG_SECURE empty screencap both succeed cleanly without 'Parameter is not valid.'!
            state.ScreencapPrefixText =
                "[Warning] Multiple displays were found, but no display id was specified! Defaulting to the first display found.\n" +
                "See \"screencap -h\" for more information.\n";
            state.WmSizeOutput = "Physical size: 1200x2608\n";
            var toolsSvc = new DeviceToolsService(fakeAdb, paths);
            string cleanShot = await toolsSvc.CaptureScreenshotAsync("review-synthetic");
            using (var decodedShot = Image.FromFile(cleanShot))
            {
                Assert.Equal(new Size(1080, 2400), decodedShot.Size, "Multi-display warning prefix must be stripped cleanly from saved PNG");
            }

            await using var xiaomiController = new WorkbenchController(
                fakeAdb,
                new FakeVideoProcessFactory(),
                hub,
                new GameProfileStore(paths.DataDirectory),
                paths,
                previewMode: false);
            Assert.True(await xiaomiController.RefreshPictureAsync(), "RefreshPictureAsync must succeed when screencap emits multi-display warning");

            state.ScreencapEmpty = true; // Simulate FLAG_SECURE lockscreen returning 0 PNG bytes
            await xiaomiController.EnsureSessionAsync();
            Assert.True(xiaomiController.IsStreaming, "EnsureSessionAsync must still start live stream via wm size even when screencap is blocked");
            Assert.Equal(new Size(1200, 2608), xiaomiController.PhoneScreenSize);

            string hyperOsMsg = ScrcpyControlChannel.FormatControlServerFailure(
                "java.lang.SecurityException: Injecting input events requires INJECT_EVENTS permission",
                "连接失败");
            Assert.True(hyperOsMsg.Contains("USB 调试（安全设置）"), "HyperOS INJECT_EVENTS denial must give clear Chinese guidance");

            // Verify multi-transport mDNS deduplication, hot-plug (open app first -> plug phone -> authorize -> auto-stream), and multi-device switching!
            var hotPlugState = new FakeScenarioState
            {
                MarketName = "Xiaomi 17 Pro Max",
                RawDevicesOutputOverride = "List of devices attached\n\n"
            };
            var hotPlugAdb = new FakeAdbClient(hotPlugState);
            await using var hotPlugController = new WorkbenchController(
                hotPlugAdb,
                new FakeVideoProcessFactory(),
                hub,
                new GameProfileStore(paths.DataDirectory),
                paths,
                previewMode: false);

            // Stage 1: App opened before any phone is plugged in
            string lastHotPlugStatus = "";
            hotPlugController.StatusChanged += s => lastHotPlugStatus = s;
            await hotPlugController.ScanDevicesAndAutoConnectAsync();
            Assert.False(hotPlugController.IsStreaming);
            Assert.True(lastHotPlugStatus.Contains("未扫描到手机"), "0-device startup must show clear cable/USB-debugging hint instead of 'only connect 1 phone'");

            // Stage 2: Phone plugged in, waiting for user to tap 'Allow USB debugging' on phone screen
            hotPlugState.RawDevicesOutputOverride =
                "List of devices attached\n" +
                "xm17-usb               unauthorized transport_id:1\n";
            await hotPlugController.ScanDevicesAndAutoConnectAsync();
            Assert.False(hotPlugController.IsStreaming);
            Assert.Equal(1, hotPlugController.DiscoveredDevices.Count);
            Assert.Equal(AdbDeviceState.Unauthorized, hotPlugController.DiscoveredDevices[0].State);
            Assert.True(lastHotPlugStatus.Contains("允许 USB 调试"), "Unauthorized hot-plugged phone must prompt user to tap Allow on phone");

            // Stage 3: User taps Allow; phone also has Android 11+ Wireless mDNS TLS entry AND local MuMu/Android emulator running!
            hotPlugState.RawDevicesOutputOverride =
                "List of devices attached\n" +
                "127.0.0.1:16384        device product:mumu model:MuMu transport_id:9\n" +
                "adb-xm17-usb-9xYz._adb-tls-connect._tcp device product:popsicle model:2509FPN0BC transport_id:2\n" +
                "xm17-usb               device product:popsicle model:2509FPN0BC transport_id:1\n" +
                "second-usb             device product:husky model:Pixel_8_Pro transport_id:3\n";
            await hotPlugController.ScanDevicesAndAutoConnectAsync();
            Assert.True(hotPlugController.IsStreaming, "Hot-plugged phone must auto-connect even when wireless mDNS, emulator, and a second phone exist!");
            Assert.Equal("xm17-usb", hotPlugController.ConnectedSerial);
            Assert.Equal("Xiaomi 17 Pro Max", hotPlugController.DiscoveredDevices.First(d => d.Serial == "xm17-usb").EffectiveName);

            // Stage 4: User switches to second USB phone from Device Selector dropdown
            await hotPlugController.SelectDeviceAsync("second-usb");
            Assert.True(hotPlugController.IsStreaming);
            Assert.Equal("second-usb", hotPlugController.ConnectedSerial);

            // Verify special keys (Tab, CapsLock, Arrows, Enter) capture via ProcessHostCmdKey & 1-click Play toggle stability
            using var view = new WorkbenchView(controller);
            view.Size = new Size(1200, 720);
            view.CreateControl();

            // Verify native Browse-mode phone IME box positions at clicked phone coordinates and commits multi-char phrases atomically
            channel.SentClipboards.Clear();
            controller.PasteCoalesceIntervalMs = 0;
            Assert.True(view.PhoneImeBox.Enabled && view.PhoneImeBox.Visible, "NativePhoneImeBox must be enabled in Browse mode");
            view.PhoneImeBox.Text = "小米17原生输入";
            view.PhoneImeBox.FlushCommittedTextNow();
            Assert.Equal(1, channel.SentClipboards.Count, "NativePhoneImeBox must commit full Chinese phrase in 1 atomic packet");
            Assert.Equal("小米17原生输入", channel.SentClipboards[0].Text);
            Assert.Equal("", view.PhoneImeBox.Text);

            controller.TrySetMode(WorkbenchMode.Edit, _ => false);
            Assert.False(view.PhoneImeBox.Enabled, "NativePhoneImeBox must disable in Edit mode so key recording never triggers IME");

            // Verify character-by-character typing in ActionNameInput preserves caret at end and keeps ALL characters (never only last char!)
            view.PreviewSelectTarget(MappingTargetKind.Touch, 0);
            var nameEdit = view.EditorPanel.ActionNameInput.InnerTextBox;
            nameEdit.Text = "";
            nameEdit.SelectionStart = 0;
            foreach (char ch in "开火主键")
            {
                int pos = nameEdit.SelectionStart;
                nameEdit.Text = nameEdit.Text.Insert(pos, ch.ToString());
                nameEdit.SelectionStart = pos + 1;
            }
            Assert.Equal("开火主键", nameEdit.Text);
            Assert.Equal("开火主键", controller.ActiveProfile.Bindings[0].Name);

            // Click key capture button and record Tab (previously swallowed by ProcessDialogKey!)
            view.EditorPanel.KeyCaptureButton.PerformClick();
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Tab), "Tab must be intercepted during key recording");
            Assert.Equal(Keys.Tab, controller.ActiveProfile.Bindings[0].Key);
            Assert.Equal("Tab", GameProfile.FormatKeyLabel(controller.ActiveProfile.Bindings[0].Key));

            // Record CapsLock (Keys.Capital) on second binding
            view.PreviewSelectTarget(MappingTargetKind.Touch, 1);
            view.EditorPanel.KeyCaptureButton.PerformClick();
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Capital), "CapsLock must be intercepted during key recording");
            Assert.Equal(Keys.Capital, controller.ActiveProfile.Bindings[1].Key);
            Assert.Equal("CapsLock", GameProfile.FormatKeyLabel(controller.ActiveProfile.Bindings[1].Key));

            // Record Escape (Keys.Escape) on third binding — must bind Esc as hotkey instead of cancelling!
            view.PreviewSelectTarget(MappingTargetKind.Touch, 2);
            view.EditorPanel.KeyCaptureButton.PerformClick();
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Escape), "Esc must be captured and bound during key recording");
            Assert.Equal(Keys.Escape, controller.ActiveProfile.Bindings[2].Key);
            Assert.Equal("Esc", GameProfile.FormatKeyLabel(controller.ActiveProfile.Bindings[2].Key));
            Assert.True(controller.ActiveProfile.UsesKey(Keys.Escape));

            // Single-click CaptureToggleButton ('开始游玩 · F8') enters Play mode immediately and Space/Tab/CapsLock/bound-Esc do NOT kick out of Play mode
            view.CaptureToggleButton.PerformClick();
            Assert.Equal(WorkbenchMode.Play, controller.Mode, "Single click on F8 button must enter Play mode reliably");
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Space), "Space in Play mode must not click focused toolbar button");
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Tab), "Tab in Play mode must not shift toolbar focus");
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Capital), "CapsLock in Play mode must stay in Play mode");
            Assert.True(view.ProcessHostCmdKey(IntPtr.Zero, Keys.Escape), "Bound Esc hotkey in Play mode must stay in Play mode");
            Assert.Equal(WorkbenchMode.Play, controller.Mode, "Bound Esc and special keys in Play mode must never bounce back to Browse");

            // Verify InputMapperEngine triggers touch slots for Tab, CapsLock, and bound Esc in Play mode without exiting Play mode
            var engine = new InputMapperEngine();
            var specialDown = new HashSet<Keys>();
            engine.BeginPlayMode(controller.ActiveProfile, specialDown.Contains);
            engine.Step(true, true, false, false, Point.Empty, new Size(1920, 1080), controller.ActiveProfile, specialDown.Contains, nowMsOverride: 10);
            specialDown.Add(Keys.Escape);
            var escStep = engine.Step(true, true, false, false, Point.Empty, new Size(1920, 1080), controller.ActiveProfile, specialDown.Contains, nowMsOverride: 15);
            Assert.Null(escStep.RequestedMode, "Bound Esc must trigger touch binding instead of requesting Browse mode");
            Assert.True(escStep.Commands.Any(c => c.PointerId >= TouchSlotAllocator.FirstSlotId && c.Action == TouchAction.Down),
                "Bound Esc must emit TouchAction.Down on its touch slot");
            specialDown.Remove(Keys.Escape);
            engine.Step(true, true, false, false, Point.Empty, new Size(1920, 1080), controller.ActiveProfile, specialDown.Contains, nowMsOverride: 20);
            specialDown.Add(Keys.Tab);
            specialDown.Add(Keys.Capital);
            var specialStep = engine.Step(true, true, false, false, Point.Empty, new Size(1920, 1080), controller.ActiveProfile, specialDown.Contains, nowMsOverride: 20);
            Assert.Equal(2, specialStep.Commands.Count(c => c.Action == TouchAction.Down), "Tab and CapsLock must both emit touch Down");
        });

        runner.Add("Workbench/ViewportMath VideoBounds, ZoomAt anchor preservation & off-canvas rejection", () =>
        {
            Assert.Equal(new Rectangle(0, 0, 960, 540), ViewportMath.VideoBounds(new Size(960, 540), new Size(1920, 1080)));
            Assert.Equal(new Rectangle(0, 219, 1000, 562), ViewportMath.VideoBounds(new Size(1000, 1000), new Size(1920, 1080)));

            var canvas = new Size(900, 500);
            var phone = new Size(1920, 1080);
            var fit = ViewportMath.ViewportBounds(canvas, phone, 1f, PointF.Empty);
            var centerCanvas = new Point(fit.Left + fit.Width / 2, fit.Top + fit.Height / 2);
            var phoneCenter = ViewportMath.CanvasToPhone(centerCanvas, new Rectangle(Point.Empty, canvas), fit, phone);
            Assert.True(phoneCenter.HasValue && Math.Abs(phoneCenter.Value.X - 960) <= 2 && Math.Abs(phoneCenter.Value.Y - 540) <= 2,
                "Center coordinate must map to phone center");

            var (zoom, pan) = ViewportMath.ZoomAt(canvas, phone, 1f, PointF.Empty, 2f, centerCanvas);
            var zoomedRect = ViewportMath.ViewportBounds(canvas, phone, zoom, pan);
            Assert.True(Math.Abs(zoomedRect.Width - fit.Width * 2) <= 1, "2x zoom must double width");

            var zoomedPhone = ViewportMath.CanvasToPhone(centerCanvas, new Rectangle(Point.Empty, canvas), zoomedRect, phone);
            Assert.True(zoomedPhone.HasValue && Math.Abs(zoomedPhone.Value.X - 960) <= 2 && Math.Abs(zoomedPhone.Value.Y - 540) <= 2,
                "Zoom must preserve anchor coordinate");

            Assert.Null(ViewportMath.CanvasToPhone(new Point(-1, canvas.Height / 2), new Rectangle(Point.Empty, canvas), zoomedRect, phone),
                "Off-canvas click must be rejected");
        });

        runner.Add("Workbench/Orientation sync updates screen dimensions without mutating saved profile", async () =>
        {
            using var dir = new TempTestDirectory("wb-orient");
            var paths = new AppPaths(dir.Path);
            var state = new FakeScenarioState();
            await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
            await using var controller = new WorkbenchController(
                new FakeAdbClient(state),
                new FakeVideoProcessFactory(),
                hub,
                new GameProfileStore(paths.DataDirectory),
                paths,
                previewMode: true);

            controller.SetPreviewScreenSize(new Size(1080, 2400));
            string before = JsonSerializer.Serialize(controller.ActiveProfile);

            Assert.True(controller.ApplyPendingOrientation(StreamLogParser.ParseOrientation("INFO: Texture (D3D11VA): 2400x1088")),
                "Portrait -> Landscape must apply");
            Assert.Equal(new Size(2400, 1080), controller.PhoneScreenSize);

            Assert.False(controller.ApplyPendingOrientation(1), "Duplicate landscape orientation must be ignored");

            Assert.True(controller.ApplyPendingOrientation(0), "Landscape -> Portrait must apply");
            Assert.Equal(new Size(1080, 2400), controller.PhoneScreenSize);
            Assert.Equal(before, JsonSerializer.Serialize(controller.ActiveProfile), "Orientation change must not alter profile ratios");
        });

        runner.Add("Workbench/Broken touch channel during Move, Up & CaptureLost cleanly clears session", async () =>
        {
            foreach (string action in new[] { "PointerMove", "PointerUp", "CaptureLost" })
            {
                using var dir = new TempTestDirectory("wb-broken");
                var paths = new AppPaths(dir.Path);
                var state = new FakeScenarioState();
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var controller = new WorkbenchController(
                    new FakeAdbClient(state),
                    new FakeVideoProcessFactory(),
                    hub,
                    new GameProfileStore(paths.DataDirectory),
                    paths,
                    previewMode: true);

                using var view = new WorkbenchView(controller);
                view.Size = new Size(900, 600);
                view.PerformLayout();
                view.CanvasControl.Size = new Size(800, 450);

                var brokenChannel = new FakeControlChannel("usb", false, state) { ThrowOnTouch = true };
                controller.AttachChannelForTesting(brokenChannel, new Size(1920, 1080));

                brokenChannel.ThrowOnTouch = false;
                controller.SendDirectTouch(InputMapperEngine.NormalPointerId, new Point(300, 300), down: true);
                brokenChannel.ThrowOnTouch = true;

                using var overlay = new MappingOverlayForm();
                view.WireOverlayEvents(overlay);
                if (action == "PointerMove")
                {
                    brokenChannel.ThrowOnTouch = false;
                    overlay.PointerDown?.Invoke(new MouseEventArgs(MouseButtons.Left, 1, 300, 200, 0));
                    brokenChannel.ThrowOnTouch = true;
                    overlay.PointerMove?.Invoke(new MouseEventArgs(MouseButtons.Left, 1, 320, 210, 0));
                }
                else if (action == "PointerUp")
                {
                    brokenChannel.ThrowOnTouch = false;
                    overlay.PointerDown?.Invoke(new MouseEventArgs(MouseButtons.Left, 1, 300, 200, 0));
                    brokenChannel.ThrowOnTouch = true;
                    overlay.PointerUp?.Invoke(new MouseEventArgs(MouseButtons.Left, 1, 300, 200, 0));
                }
                else
                {
                    brokenChannel.ThrowOnTouch = false;
                    overlay.PointerDown?.Invoke(new MouseEventArgs(MouseButtons.Left, 1, 300, 200, 0));
                    brokenChannel.ThrowOnTouch = true;
                    overlay.Capture = false;
                }

                TestRunner.PumpUntil(() => !controller.IsChannelConnected);
                Assert.Equal(0, controller.InputEngine.ActivePointerCount, $"{action}: active pointers must be cleared");
                Assert.Equal(0, controller.InputEngine.HeldKeyCount, $"{action}: held keys must be cleared");
                Assert.True(view.StatusText.Contains("重试"), $"{action}: retry status must be shown");
            }
        });
    }
}
