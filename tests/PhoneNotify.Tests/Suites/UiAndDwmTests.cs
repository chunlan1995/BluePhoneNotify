using System.Runtime.InteropServices;
using System.Text.Json;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Tests.Fakes;
using PhoneNotify.UI;
using PhoneNotify.UI.Messages;
using PhoneNotify.UI.Theme;
using PhoneNotify.UI.Windowing;

namespace PhoneNotify.Tests.Suites;

internal static class UiAndDwmTests
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    internal sealed class OffscreenHostWindow : Form
    {
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle = (p.ExStyle & ~NativeMethods.WsExAppWindow) | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate;
                return p;
            }
        }

        public OffscreenHostWindow()
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(640, 360);
            BackColor = Color.Blue;
        }
    }

    public static void Register(TestRunner runner)
    {
        runner.Add("UI/MessageBubbleCard expand/collapse long message & keep short message unchanged", () =>
        {
            var longMsg = new PhoneMessage(
                "long",
                "usb",
                "短信",
                "长短信",
                string.Join("\n", Enumerable.Repeat("用于验证展开和收起的模拟短信", 20)),
                DateTimeOffset.Now);

            using (var card = new MessageBubbleCard(longMsg))
            {
                card.Width = 420;
                card.PerformLayout();
                int collapsed = card.Height;
                card.Toggle();
                Assert.True(card.Height > collapsed, "Expanded height must exceed collapsed height");
                card.Toggle();
                Assert.Equal(collapsed, card.Height, "Collapsing must restore original height");
            }

            var shortMsg = new PhoneMessage("short", "usb", "短信 / 草稿", "123", "草稿", DateTimeOffset.Now);
            using (var card = new MessageBubbleCard(shortMsg))
            {
                card.Width = 420;
                card.PerformLayout();
                int height = card.Height;
                card.Toggle();
                Assert.Equal(height, card.Height, "Short card must remain unchanged on toggle");
            }
        });

        runner.Add("UI/ModernButton click, ModernComboBox selection & Win11 dark caption", () =>
        {
            using (var button = new ModernButton { Text = "测试操作", Primary = true })
            {
                int clicks = 0;
                button.Click += (_, _) => clicks++;
                button.PerformClick();
                Assert.Equal(1, clicks);
            }

            using (var combo = new ModernComboBox())
            {
                combo.Items.AddRange(["短信", "通知"]);
                combo.SelectedIndex = 1;
                Assert.Equal("通知", combo.Text);
                Assert.Equal(ComboBoxStyle.DropDownList, combo.DropDownStyle);
            }

            if (Environment.OSVersion.Version.Build >= 22000)
            {
                using var dir = new TempTestDirectory("caption");
                using var app = Program.BuildApplication(new AppPaths(dir.Path), previewMode: true);
                Assert.True(ThemeApplier.ApplyCaption(app.MainForm), "Win11 dark caption attributes must succeed on MainForm");
                Assert.True(ThemeApplier.ApplyCaption(app.MainForm.MessagesWindow), "Win11 dark caption must succeed on Messages sub-window");
                Assert.True(ThemeApplier.ApplyCaption(app.MainForm.DeviceToolsWindow), "Win11 dark caption must succeed on DeviceTools sub-window");
            }
        });

        runner.Add("DWM/LiveVideoSurface registration, zoom crop, sub-window pop-out & clean overlay exit", () =>
        {
            using var source = new OffscreenHostWindow();
            using var host = new OffscreenHostWindow
            {
                ClientSize = new Size(900, 600),
                BackColor = Color.Black,
                Location = new Point(-29000, -30000)
            };
            source.Show();
            host.Show();
            System.Windows.Forms.Application.DoEvents();

            using var surface = new LiveVideoSurface(host.Handle, source.Handle);
            surface.Update(new Rectangle(50, 80, 640, 360), new Rectangle(0, 0, 900, 600), true);
            DwmFlush();
            System.Windows.Forms.Application.DoEvents();
            Assert.Equal(new Rectangle(50, 80, 640, 360), surface.Destination, "Destination mismatch");

            surface.Update(new Rectangle(-90, -60, 1280, 720), new Rectangle(0, 0, 900, 600), true);
            Assert.Equal(new Rectangle(45, 30, 450, 300), surface.Source, "Zoom crop mismatch");

            surface.Update(new Rectangle(0, 0, 640, 360), new Rectangle(0, 0, 900, 600), false);
            Assert.False(surface.Visible, "Hidden page must hide DWM thumbnail");

            // Verify 1:1 physical pixel viewport sync resizes offscreen source window dynamically so DWM never upscales a blurry low-DPI buffer
            using (var syncedSurface = new LiveVideoSurface(host.Handle, source.Handle, syncSourceToViewport: true))
            {
                _ = syncedSurface.Update(new Rectangle(0, 0, 860, 484), new Rectangle(0, 0, 900, 600), true);
                System.Windows.Forms.Application.DoEvents();
                DwmFlush();
                _ = syncedSurface.Update(new Rectangle(0, 0, 860, 484), new Rectangle(0, 0, 900, 600), true);
                Assert.True(syncedSurface.CurrentSourceSurfaceSize.Width >= 858 && syncedSurface.CurrentSourceSurfaceSize.Height >= 482,
                    $"Synced DWM source surface must grow to match 860x484 viewport, got {syncedSurface.CurrentSourceSurfaceSize}");
            }

            // Verify Emulator MainForm keeps Workbench visible when opening pop-out sub-windows, and hides overlay cleanly on exit
            using var dir = new TempTestDirectory("overlay-clean");
            using var app = Program.BuildApplication(new AppPaths(dir.Path), previewMode: true);
            var main = app.MainForm;
            main.StartPosition = FormStartPosition.Manual;
            main.Location = new Point(-28000, -28000);
            main.ShowInTaskbar = false;
            main.Show();
            System.Windows.Forms.Application.DoEvents();

            main.Workbench.AttachExternalVideoForTesting(source.Handle);
            main.Workbench.Controller.TrySetMode(WorkbenchMode.Edit, _ => false);
            System.Windows.Forms.Application.DoEvents();
            Assert.NotNull(main.Workbench.OverlayWindow, "Overlay window must attach for live video");
            Assert.True(main.Workbench.OverlayWindow!.Visible, "Overlay must be visible on Emulator MainForm");

            // Popping open Messages sub-window keeps MainForm Workbench visible simultaneously!
            main.MessagesWindow.StartPosition = FormStartPosition.Manual;
            main.MessagesWindow.Location = new Point(-27000, -27000);
            main.MessagesWindow.ShowInTaskbar = false;
            var msgWin = main.OpenMessagesWindow(showWindow: true);
            System.Windows.Forms.Application.DoEvents();
            Assert.True(msgWin.Visible, "Messages sub-window must pop out cleanly");
            Assert.True(main.Workbench.Visible, "Emulator Workbench must stay visible when Messages sub-window pops out");
            msgWin.Close(); // User closing sub-window hides it instead of destroying it
            Assert.False(msgWin.Visible, "Closing Messages sub-window must hide it cleanly");
            Assert.False(msgWin.IsDisposed, "Messages sub-window must remain reusable after hide");

            main.Workbench.PrepareImmediateHideForExit();
            Assert.False(main.Workbench.OverlayWindow.Visible, "PrepareImmediateHideForExit must hide overlay synchronously");
        });

        runner.Add("Windowing/Dedicated Emulator MainForm zero-scaling Edit drawer, visible inputs, drag/resize & aspect-snap", () =>
        {
            using var dir = new TempTestDirectory("drag");
            using var app = Program.BuildApplication(new AppPaths(dir.Path), previewMode: true);
            var main = app.MainForm;
            main.StartPosition = FormStartPosition.Manual;
            main.Location = new Point(-28000, -28000);
            main.ShowInTaskbar = false;
            main.Show();
            System.Windows.Forms.Application.DoEvents();

            Assert.True(main.Workbench.Visible, "Workbench must be visible on startup");

            main.PreviewWorkbench(editing: false);
            var wb = main.Workbench;

            main.Size = new Size(920, 640);
            main.PerformLayout();
            wb.PerformLayout();
            var firstCanvasSize = wb.CanvasControl.Size;
            int widthBeforeEdit = main.Width;

            // Entering Edit mode widens MainForm outward so _canvas.Size stays 100% constant AND exposes visible input boxes!
            wb.Controller.TrySetMode(WorkbenchMode.Edit, _ => false);
            main.PerformLayout();
            wb.PerformLayout();
            Assert.True(wb.EditorPanel.Visible, "Internal KeymapEditorPanel must be visible in Edit mode");
            Assert.True(main.Width > widthBeforeEdit, "MainForm must expand outward to accommodate internal editor drawer");
            Assert.Equal(firstCanvasSize, wb.CanvasControl.Size, "Entering Edit mode MUST NOT shrink or scale phone canvas!");
            Assert.True(wb.EditorPanel.ProfileNameInput.Visible && wb.EditorPanel.ProfileNameInput.Width >= 140,
                "Custom profile name input box must be visible in Edit drawer");
            Assert.True(wb.EditorPanel.ActionNameInput.Visible && wb.EditorPanel.ActionNameInput.Width >= 180 && wb.EditorPanel.ActionNameInput.Height >= 28,
                "Action name input box must be visible with generous dimensions");
            Assert.True(wb.EditorPanel.KeyCaptureButton.Visible && wb.EditorPanel.KeyCaptureButton.Width >= 180 && wb.EditorPanel.KeyCaptureButton.Height >= 28,
                "Key capture button must be visible with generous dimensions");

            // Leaving Edit mode retracts MainForm width cleanly back to original size
            wb.Controller.TrySetMode(WorkbenchMode.Browse, _ => false);
            main.PerformLayout();
            wb.PerformLayout();
            Assert.False(wb.EditorPanel.Visible);
            Assert.Equal(widthBeforeEdit, main.Width, "Leaving Edit mode must retract MainForm width cleanly");
            Assert.Equal(firstCanvasSize, wb.CanvasControl.Size, "Leaving Edit mode must keep phone canvas size constant");

            // Drag & resize verification on Emulator MainForm
            var drag = main.WindowDrag;
            var before = main.Bounds;
            var pointer = new Point(before.Left + 100, before.Top + 10);

            drag.Begin(NativeMethods.HtCaption, pointer);
            drag.Move(new Point(pointer.X + 37, pointer.Y + 29));
            Assert.Equal(new Rectangle(before.Left + 37, before.Top + 29, before.Width, before.Height), main.Bounds,
                "Caption drag must move MainForm before release");

            drag.End(cancel: true);
            Assert.True(main.Bounds == before && !main.Capture, "Cancel must restore bounds and release capture");

            drag.Begin(NativeMethods.HtBottomRight, pointer);
            drag.Move(new Point(pointer.X + 1180 - before.Width, pointer.Y + 780 - before.Height));
            Assert.Equal(new Size(1180, 780), main.Size, "Edge drag must resize MainForm before release");
            drag.End(cancel: false);

            foreach (int edge in Enumerable.Range(NativeMethods.HtLeft, 8))
            {
                var resized = WindowDragController.ComputeBounds(
                    new Rectangle(-300, 50, 1000, 700),
                    edge,
                    2000,
                    2000,
                    new Size(850, 600),
                    new Size(1600, 1200));

                Assert.True(resized.Width >= 850 && resized.Height >= 600 && resized.Width <= 1600 && resized.Height <= 1200,
                    $"Drag violated size bounds on edge {edge}");
                if (edge is NativeMethods.HtLeft or NativeMethods.HtTopLeft or NativeMethods.HtBottomLeft)
                {
                    Assert.Equal(700, resized.Right, "Left resize moved anchored right edge");
                }

                if (edge is NativeMethods.HtTop or NativeMethods.HtTopLeft or NativeMethods.HtTopRight)
                {
                    Assert.Equal(750, resized.Bottom, "Top resize moved anchored bottom edge");
                }
            }

            Assert.True(wb.CanvasControl.Width > firstCanvasSize.Width && wb.CanvasControl.Height > firstCanvasSize.Height,
                "Canvas must grow during MainForm resize");

            wb.PreviewRotate(false); // 1080x1920 portrait
            main.SnapToPhoneAspectRatio(userInitiated: true);
            var portraitImgRect = wb.Controller.GetImageRect(wb.CanvasControl.ClientSize);
            Assert.True(portraitImgRect.Height > portraitImgRect.Width, "Portrait phone snap must fit portrait viewport");

            wb.PreviewRotate(true); // 1920x1080 landscape
            main.SnapToPhoneAspectRatio(userInitiated: true);
            Assert.True(main.Width > main.Height, "Landscape phone snap must adopt landscape-proportioned window");

            string beforeProfile = JsonSerializer.Serialize(wb.Controller.ActiveProfile);
            wb.PreviewZoom(2f);
            wb.PreviewRotate(false);
            wb.PreviewZoom(1f);
            Assert.Equal(beforeProfile, JsonSerializer.Serialize(wb.Controller.ActiveProfile),
                "Zoom and rotation must preserve saved profile coordinates");
        });
    }

    public static void RunOffscreenPreviewChecks(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        void RenderAndValidate(Form form, string name)
        {
            var root = form.Controls[0];
            root.BackColor = form.BackColor;
            root.ForeColor = form.ForeColor;
            root.Font = form.Font;
            form.Controls.Remove(root);
            root.Dock = DockStyle.None;
            root.Size = form.ClientSize;

            void ForceLayout(Control c)
            {
                c.CreateControl();
                c.PerformLayout();
                foreach (Control child in c.Controls)
                {
                    ForceLayout(child);
                }
            }

            ForceLayout(root);
            ForceLayout(root);

            void ValidateLayout(Control c)
            {
                if (c is FlowLayoutPanel flow && !flow.AutoScroll)
                {
                    foreach (Control child in flow.Controls)
                    {
                        if (child.Visible && (child.Right > flow.ClientSize.Width || child.Bottom > flow.ClientSize.Height))
                        {
                            throw new InvalidOperationException(
                                $"[{name}] Clipped control: '{child.Text}' bounds={child.Bounds} parent={flow.ClientSize}");
                        }
                    }
                }

                foreach (Control child in c.Controls)
                {
                    if (child.Visible)
                    {
                        ValidateLayout(child);
                    }
                }
            }

            ValidateLayout(root);

            using var image = new Bitmap(root.Width, root.Height);
            root.DrawToBitmap(image, new Rectangle(Point.Empty, root.Size));
            image.Save(Path.Combine(outputDirectory, name + ".png"));

            root.Dock = DockStyle.Fill;
            form.Controls.Add(root);
        }

        using var dir = new TempTestDirectory("preview");
        var paths = new AppPaths(dir.Path);

        // 1. Primary Startup Emulator MainForm + Internal Keymap Editor Drawer (Zero-Scaling, Custom Profile Name, Special Keys)
        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var form = app.MainForm;
            form.PreviewWorkbench(editing: false);
            var wb = form.Workbench;

            wb.Controller.ActiveProfile.Bindings.Add(new TouchBinding
            {
                Name = "背包地图",
                Key = Keys.Tab,
                Kind = TouchBindingKind.Tap,
                X = 0.14f,
                Y = 0.18f
            });
            wb.Controller.ActiveProfile.Bindings.Add(new TouchBinding
            {
                Name = "战术面板",
                Key = Keys.Capital,
                Kind = TouchBindingKind.Tap,
                X = 0.24f,
                Y = 0.18f
            });
            wb.Controller.ActiveProfile.Bindings.Add(new TouchBinding
            {
                Name = "闪避划屏",
                Key = Keys.Oemtilde,
                Kind = TouchBindingKind.Swipe,
                X = 0.68f,
                Y = 0.72f,
                EndX = 0.80f,
                EndY = 0.56f,
                SwipeDurationMs = 110
            });

            RenderAndValidate(form, "emulator-stream");

            wb.PreviewZoom(2f);
            RenderAndValidate(form, "emulator-stream-zoomed");

            wb.PreviewZoom(1f);
            RenderAndValidate(form, "emulator-stream-fit");
            var canvasSizeBeforeEdit = wb.CanvasControl.Size;

            wb.SetupPreviewFrame(editing: true);
            form.PerformLayout();
            wb.PerformLayout();
            Assert.Equal(canvasSizeBeforeEdit, wb.CanvasControl.Size, "Entering Edit mode MUST NOT shrink or scale the phone canvas!");
            RenderAndValidate(form, "emulator-editor");

            wb.PreviewSelectTarget(MappingTargetKind.Touch, wb.Controller.ActiveProfile.Bindings.Count - 1);
            RenderAndValidate(form, "emulator-swipe-settings");

            wb.PreviewSelectTarget(MappingTargetKind.Aim);
            RenderAndValidate(form, "emulator-aim-settings");

            wb.PreviewSelectTarget(MappingTargetKind.Touch, wb.Controller.ActiveProfile.Bindings.Count - 3);
            wb.PreviewRotate(false);
            RenderAndValidate(form, "emulator-editor-portrait");

            wb.PreviewRotate(true);
            RenderAndValidate(form, "emulator-editor-landscape-return");

            form.Scale(new SizeF(1.25f, 1.25f));
            RenderAndValidate(form, "emulator-editor-scaled-125");

            form.Scale(new SizeF(1.2f, 1.2f));
            RenderAndValidate(form, "emulator-editor-scaled-150");
        }

        // 2. Pop-out Messages Sub-Window across standard, compact, recovery notice, 125% & 150% DPI
        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var msgWin = app.MainForm.PreviewMessages([
                new PhoneMessage("preview1", "USB 测试手机", "短信", "10086", "您的验证码为 482916，5 分钟内有效。请勿向他人透露。", DateTimeOffset.Now),
                new PhoneMessage("preview2", "USB 测试手机", "通知 / 日历", "日程提醒", "下午 3:00 · 项目讨论\n会议将在 15 分钟后开始。", DateTimeOffset.Now.AddMinutes(-8)),
                new PhoneMessage("preview3", "USB 测试手机", "短信 / 已发送", "工作伙伴", "好的，稍后见。", DateTimeOffset.Now.AddMinutes(-12)),
                new PhoneMessage("preview4", "USB 测试手机", "短信", "长消息预览", string.Join("\n", Enumerable.Repeat("每条消息独立显示。点击正文展开，再次点击收起；按住拖动浏览。", 12)), DateTimeOffset.Now.AddMinutes(-20))
            ]);

            RenderAndValidate(msgWin, "messages");
            msgWin.Size = new Size(720, 520);
            RenderAndValidate(msgWin, "messages-compact");

            app.MainForm.Size = new Size(850, 600);
            app.MainForm.PreviewWorkbench(editing: false);
            RenderAndValidate(app.MainForm, "emulator-compact");

            msgWin.Scale(new SizeF(1.25f, 1.25f));
            RenderAndValidate(msgWin, "messages-scaled-125");

            msgWin.Scale(new SizeF(1.2f, 1.2f));
            RenderAndValidate(msgWin, "messages-scaled-150");
        }

        // 3. Pop-out Device & /sdcard Tools Sub-Window across standard, compact & high-DPI
        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var toolsWin = app.MainForm.PreviewTools();
            RenderAndValidate(toolsWin, "device-tools");
            toolsWin.Size = new Size(720, 520);
            RenderAndValidate(toolsWin, "device-tools-compact");
            toolsWin.Scale(new SizeF(1.25f, 1.25f));
            RenderAndValidate(toolsWin, "device-tools-scaled");
        }

        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var msgWin = app.MainForm.PreviewRecoveryNotice();
            msgWin.Size = new Size(760, 540);
            RenderAndValidate(msgWin, "history-recovered");
        }

        File.WriteAllText(
            Path.Combine(outputDirectory, "result.txt"),
            "PASS: offscreen WinForms render (Dedicated Emulator MainForm + Pop-Out Messages & DeviceTools Sub-Windows), synthetic data only");
    }
}
