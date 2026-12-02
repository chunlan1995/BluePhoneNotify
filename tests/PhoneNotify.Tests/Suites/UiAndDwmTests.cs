using System.Runtime.InteropServices;
using System.Text.Json;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Native;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Tests.Fakes;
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
                Assert.True(ThemeApplier.ApplyCaption(app.MainForm), "Win11 dark caption attributes must succeed");
            }
        });

        runner.Add("DWM/LiveVideoSurface registration, zoom crop & hidden-page visibility", () =>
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
        });

        runner.Add("Windowing/Non-modal WindowDragController, 8 resize edges, cancel & live viewport sync", () =>
        {
            using var dir = new TempTestDirectory("drag");
            using var app = Program.BuildApplication(new AppPaths(dir.Path), previewMode: true);
            var monitor = app.MainForm;
            monitor.CreateControl();
            var originalSize = monitor.Size;

            monitor.SwitchPage(1);
            Assert.Equal(originalSize, monitor.Size, "Entering workbench must not force window resize");

            var wb = monitor.Workbench!;
            wb.SetupPreviewFrame(editing: false);

            monitor.Size = new Size(850, 600);
            monitor.PerformLayout();
            wb.PerformLayout();
            var firstCanvasSize = wb.CanvasControl.Size;

            var drag = monitor.WindowDrag;
            var before = monitor.Bounds;
            var pointer = new Point(before.Left + 100, before.Top + 10);

            drag.Begin(NativeMethods.HtCaption, pointer);
            drag.Move(new Point(pointer.X + 37, pointer.Y + 29));
            Assert.Equal(new Rectangle(before.Left + 37, before.Top + 29, before.Width, before.Height), monitor.Bounds,
                "Caption drag must move window before release");

            drag.End(cancel: true);
            Assert.True(monitor.Bounds == before && !monitor.Capture, "Cancel must restore bounds and release capture");

            drag.Begin(NativeMethods.HtBottomRight, pointer);
            drag.Move(new Point(pointer.X + 1100 - before.Width, pointer.Y + 750 - before.Height));
            Assert.Equal(new Size(1100, 750), monitor.Size, "Edge drag must resize before release");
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
                "Canvas must grow during resize");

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
                if (c.Name == "SidebarNavigation")
                {
                    var buttons = c.Controls.Cast<Control>().ToArray();
                    if (buttons.Length != 3 ||
                        buttons.Any(b => b.Left != buttons[0].Left || b.Size != buttons[0].Size) ||
                        buttons[1].Top - buttons[0].Bottom != buttons[2].Top - buttons[1].Bottom)
                    {
                        throw new InvalidOperationException($"[{name}] Sidebar button alignment/spacing differs");
                    }
                }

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

        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var form = app.MainForm;
            form.PreviewMessages([
                new PhoneMessage("preview1", "USB 测试手机", "短信", "10086", "您的验证码为 482916，5 分钟内有效。请勿向他人透露。", DateTimeOffset.Now),
                new PhoneMessage("preview2", "USB 测试手机", "通知 / 日历", "日程提醒", "下午 3:00 · 项目讨论\n会议将在 15 分钟后开始。", DateTimeOffset.Now.AddMinutes(-8)),
                new PhoneMessage("preview3", "USB 测试手机", "短信 / 已发送", "工作伙伴", "好的，稍后见。", DateTimeOffset.Now.AddMinutes(-12)),
                new PhoneMessage("preview4", "USB 测试手机", "短信", "长消息预览", string.Join("\n", Enumerable.Repeat("每条消息独立显示。点击正文展开，再次点击收起；按住拖动浏览。", 12)), DateTimeOffset.Now.AddMinutes(-20))
            ]);

            RenderAndValidate(form, "messages");
            form.Size = new Size(850, 600);
            RenderAndValidate(form, "messages-compact");

            form.PreviewWorkbench(editing: false);
            RenderAndValidate(form, "workspace-page");

            form.SwitchPage(0);
            RenderAndValidate(form, "messages-return");

            form.Scale(new SizeF(1.25f, 1.25f));
            RenderAndValidate(form, "messages-scaled-125");

            form.PreviewWorkbench(editing: false);
            RenderAndValidate(form, "workspace-scaled-125");

            form.Scale(new SizeF(1.2f, 1.2f));
            RenderAndValidate(form, "workspace-scaled-150");

            form.SwitchPage(0);
            RenderAndValidate(form, "messages-scaled-150");

            form.PreviewTools();
            RenderAndValidate(form, "device-tools-scaled");
        }

        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var form = app.MainForm;
            form.PreviewTools();
            RenderAndValidate(form, "device-tools");
            form.Size = new Size(850, 600);
            RenderAndValidate(form, "device-tools-compact");
        }

        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var form = app.MainForm;
            form.Size = new Size(850, 600);
            form.PreviewRecoveryNotice();
            RenderAndValidate(form, "history-recovered");
        }

        // Standalone workbench preview host for stream/editor/inspector/rotation layouts
        using (var app = Program.BuildApplication(paths, previewMode: true))
        {
            var form = app.MainForm;
            form.Size = new Size(1280, 820);
            form.PreviewWorkbench(editing: false);
            var wb = form.Workbench!;
            RenderAndValidate(form, "stream");

            wb.PreviewZoom(2f);
            RenderAndValidate(form, "stream-zoomed");

            wb.PreviewZoom(1f);
            wb.SetupPreviewFrame(editing: true);
            RenderAndValidate(form, "editor");

            form.Size = new Size(1000, 640);
            RenderAndValidate(form, "editor-compact");

            wb.PreviewSelectTarget(MappingTargetKind.Aim);
            RenderAndValidate(form, "aim-settings");

            wb.PreviewSelectTarget(MappingTargetKind.Touch, 0);
            RenderAndValidate(form, "tap-settings");

            wb.PreviewRotate(false);
            RenderAndValidate(form, "editor-portrait");

            wb.PreviewRotate(true);
            RenderAndValidate(form, "editor-landscape-return");
        }

        File.WriteAllText(
            Path.Combine(outputDirectory, "result.txt"),
            "PASS: offscreen WinForms render, synthetic data only; no ADB, no input automation");
    }
}
