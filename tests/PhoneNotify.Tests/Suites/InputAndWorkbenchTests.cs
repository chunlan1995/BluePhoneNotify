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
            Assert.True(InputMapperEngine.IsInputFocused((IntPtr)2, (IntPtr)1, (IntPtr)2, true), "Host focused during drag");
            Assert.False(InputMapperEngine.IsInputFocused((IntPtr)3, (IntPtr)1, (IntPtr)2, true), "Unrelated window");
            Assert.False(InputMapperEngine.IsInputFocused((IntPtr)2, (IntPtr)1, (IntPtr)2, false), "Host without drag");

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

            // Tick 1: initial recenter frame
            var first = engine.Step(true, true, false, true, Point.Empty, screen, profile, _ => false);
            Assert.True(first.LockCursor && first.RecenterCursor, "First frame must lock and recenter cursor");

            // Tick 2: first delta lands aim touch down at center (1000, 500)
            var second = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
            Assert.Equal(1, second.Commands.Count);
            Assert.Equal(TouchAction.Down, second.Commands[0].Action);
            Assert.Equal(new Point(1000, 500), second.Commands[0].Point);

            // Ticks 3..5: 3 ticks of +1px at 0.25 sensitivity -> 0.75px accumulated (no move yet)
            for (int i = 0; i < 3; i++)
            {
                var sub = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
                Assert.Equal(0, sub.Commands.Count, "Sub-pixel below 1px should accumulate without jitter");
            }

            // Tick 6: 4th tick reaches 1.0px -> emits Move to (1001, 500)!
            var moved = engine.Step(true, true, false, true, new Point(1, 0), screen, profile, _ => false);
            Assert.Equal(1, moved.Commands.Count);
            Assert.Equal(TouchAction.Move, moved.Commands[0].Action);
            Assert.Equal(new Point(1001, 500), moved.Commands[0].Point);
        });

        runner.Add("Input/F8 toggle, blocked initially-held keys, F1/Alt free cursor, Esc & blur release", () =>
        {
            var engine = new InputMapperEngine();
            var profile = new GameProfile { Fps = false };
            var screen = new Size(1920, 1080);
            var pressed = new HashSet<Keys> { Keys.W }; // W is already held before entering play mode

            engine.BeginPlayMode(profile, pressed.Contains);

            // While W stays held, it must remain blocked (no wheel touch emitted)
            var blockedStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.Equal(0, blockedStep.Commands.Count, "Initially held key must stay blocked until released");

            // Release W then press W again -> now wheel activates!
            pressed.Clear();
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            pressed.Add(Keys.W);
            var activeStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.True(activeStep.Commands.Any(c => c.PointerId == InputMapperEngine.WheelPointerId && c.Action == TouchAction.Down),
                "Wheel must start once unblocked");

            // Alt temporary free cursor must release active touches
            pressed.Add(Keys.Menu);
            var altStep = engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.True(altStep.Commands.Any(c => c.PointerId == InputMapperEngine.WheelPointerId && c.Action == TouchAction.Up),
                "Alt must release active wheel pointer");
            Assert.False(altStep.LockCursor, "Alt must unlock cursor");

            // Re-engage wheel then lose focus -> must release touches and request Browse mode
            pressed.Remove(Keys.Menu);
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            engine.Step(true, true, false, true, Point.Empty, screen, profile, pressed.Contains);
            var blurStep = engine.Step(true, isFocused: false, false, true, Point.Empty, screen, profile, pressed.Contains);
            Assert.Equal(WorkbenchMode.Browse, blurStep.RequestedMode);
            Assert.Equal(0, engine.ActivePointerCount, "Focus loss must clear all active pointers");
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

                // Put pointer 99 active before simulating broken write
                brokenChannel.ThrowOnTouch = false;
                controller.SendDirectTouch(InputMapperEngine.NormalPointerId, new Point(300, 300), down: true);
                brokenChannel.ThrowOnTouch = true;

                using var overlay = new MappingOverlayForm();
                view.WireOverlayEvents(overlay);
                // Start normal drag via a valid touch then break it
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
