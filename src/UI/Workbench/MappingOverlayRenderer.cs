using System.Drawing.Drawing2D;
using System.Drawing.Text;
using PhoneNotify.Domain;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

internal readonly record struct OverlayHitResult(
    bool IsHit,
    MappingTargetKind Target,
    int BindingIndex,
    bool IsWheelResizeHandle,
    bool IsSwipeEndHandle = false);

internal static class MappingOverlayRenderer
{
    public static void Draw(
        Graphics g,
        Rectangle imageRect,
        GameProfile profile,
        MappingTargetKind selectedTarget,
        int selectedBindingIndex,
        int dpi)
    {
        if (imageRect.IsEmpty)
        {
            return;
        }

        float dpiScale = dpi / 96f;
        float canvasFactor = Math.Clamp(Math.Min(imageRect.Width, imageRect.Height) / (360f * dpiScale), 0.72f, 1.0f);
        float scale = dpiScale * canvasFactor;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using var centerFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var whiteBrush = new SolidBrush(Color.White);
        using var mutedBrush = new SolidBrush(Color.FromArgb(225, ThemePalette.TextSecondary));

        void DrawCircle(PointF center, float radius, string label, bool selected, Color? customBorder = null, bool softFill = false, bool dashed = false)
        {
            // Outer dark contrast halo so markers stay legible over bright game menus
            using (var shadowPen = new Pen(Color.FromArgb(softFill ? 60 : 130, 0, 0, 0), 3.2f * scale))
            {
                g.DrawEllipse(shadowPen, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            }

            if (selected)
            {
                using var glowPen = new Pen(Color.FromArgb(105, customBorder ?? ThemePalette.AccentGlow), 6.5f * scale);
                g.DrawEllipse(glowPen, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            }

            var bounds = new RectangleF(center.X - radius, center.Y - radius, Math.Max(2f, radius * 2f), Math.Max(2f, radius * 2f));
            Color topFill = selected
                ? Color.FromArgb(softFill ? 150 : 235, 44, 68, 114)
                : Color.FromArgb(softFill ? 115 : 220, 28, 34, 46);
            Color botFill = selected
                ? Color.FromArgb(softFill ? 130 : 225, 26, 42, 74)
                : Color.FromArgb(softFill ? 95 : 210, 16, 19, 26);
            Color borderColor = selected
                ? (customBorder ?? ThemePalette.AccentHover)
                : (customBorder.HasValue ? Color.FromArgb(230, customBorder.Value) : Color.FromArgb(215, 164, 176, 200));

            using var fill = new LinearGradientBrush(bounds, topFill, botFill, LinearGradientMode.Vertical);
            using var pen = new Pen(borderColor, (selected ? 2.4f : 1.8f) * scale);
            if (dashed)
            {
                pen.DashStyle = DashStyle.Dash;
            }

            g.FillEllipse(fill, bounds);
            g.DrawEllipse(pen, bounds);

            if (label.Length > 0)
            {
                var font = label.Length >= 5 ? Typography.Caption : Typography.BodyBold;
                var labelRect = new RectangleF(center.X - radius + 1f, center.Y - 12f * scale, radius * 2f - 2f, 24f * scale);
                g.DrawString(label, font, whiteBrush, labelRect, centerFormat);
            }
        }

        void DrawCaptionPill(PointF center, float yOffset, string caption, bool selected, Color? accentOverride = null)
        {
            if (string.IsNullOrWhiteSpace(caption))
            {
                return;
            }

            var measured = g.MeasureString(caption, Typography.Caption);
            float pillW = Math.Clamp(measured.Width + 12f * scale, 36f * scale, 146f * scale);
            float pillH = Math.Max(18f * scale, measured.Height + 4f * scale);
            var rect = new RectangleF(center.X - pillW / 2f, center.Y + yOffset, pillW, pillH);

            using var path = ThemeApplier.CreateRoundedRect(rect, pillH / 2f);
            using var bg = new SolidBrush(Color.FromArgb(210, 18, 20, 26));
            Color borderCol = selected ? (accentOverride ?? ThemePalette.Accent) : Color.FromArgb(140, 88, 96, 114);
            using var border = new Pen(borderCol, 1f);
            g.FillPath(bg, path);
            g.DrawPath(border, path);
            g.DrawString(caption, Typography.Caption, whiteBrush, rect, centerFormat);
        }

        // 1. Movement joystick wheel
        bool wheelSelected = selectedTarget == MappingTargetKind.Wheel;
        if (profile.WheelEnabled || wheelSelected)
        {
            var wheelCenter = ViewportMath.NormalizedToCanvas(profile.WheelX, profile.WheelY, imageRect);
            float wheelRadius = profile.Radius * Math.Min(imageRect.Width, imageRect.Height);
            Color? wheelTint = profile.WheelEnabled ? null : ThemePalette.Muted;

            DrawCircle(wheelCenter, wheelRadius, "", wheelSelected, wheelTint, softFill: true, dashed: !profile.WheelEnabled);
            DrawCircle(wheelCenter, 11f * scale, "", false, wheelTint);

            if (profile.WheelEnabled)
            {
                var dirs = new[]
                {
                    (GameProfile.FormatKeyLabel(profile.WheelUpKey), 0f, -0.64f),
                    (GameProfile.FormatKeyLabel(profile.WheelLeftKey), -0.64f, 0f),
                    (GameProfile.FormatKeyLabel(profile.WheelDownKey), 0f, 0.64f),
                    (GameProfile.FormatKeyLabel(profile.WheelRightKey), 0.64f, 0f)
                };

                foreach (var (text, ox, oy) in dirs)
                {
                    float boxW = 36f * scale;
                    float boxH = 22f * scale;
                    var rect = new RectangleF(
                        wheelCenter.X + ox * wheelRadius - boxW / 2f,
                        wheelCenter.Y + oy * wheelRadius - boxH / 2f,
                        boxW,
                        boxH);
                    g.DrawString(text, Typography.SmallBold, mutedBrush, rect, centerFormat);
                }
            }
            else
            {
                DrawCaptionPill(wheelCenter, wheelRadius + 5f * scale, "摇杆已停用", wheelSelected);
            }

            if (wheelSelected)
            {
                float handle = 11f * scale;
                var handleRect = new RectangleF(wheelCenter.X + wheelRadius - handle / 2f, wheelCenter.Y - handle / 2f, handle, handle);
                using var handlePath = ThemeApplier.CreateRoundedRect(handleRect, 3f * scale);
                using var handleBrush = new SolidBrush(ThemePalette.Accent);
                using var handlePen = new Pen(Color.White, 1.2f);
                g.FillPath(handleBrush, handlePath);
                g.DrawPath(handlePen, handlePath);
            }
        }

        // 2. Camera look marker (FPS locked or RPG HoldKey)
        var camMode = profile.EffectiveCameraMode;
        bool aimSelected = selectedTarget == MappingTargetKind.Aim;
        if (camMode != CameraControlMode.Disabled || aimSelected)
        {
            var aimCenter = ViewportMath.NormalizedToCanvas(profile.AimX, profile.AimY, imageRect);
            string caption = camMode switch
            {
                CameraControlMode.FpsLocked => "FPS视角",
                CameraControlMode.HoldKey => $"{GameProfile.FormatKeyLabel(profile.CameraHoldKey)}视角",
                _ => "视角已关"
            };
            DrawCircle(aimCenter, 23f * scale, "⊕", aimSelected, camMode == CameraControlMode.Disabled ? ThemePalette.Muted : ThemePalette.Success);
            DrawCaptionPill(aimCenter, 27f * scale, caption, aimSelected, ThemePalette.Success);
        }

        // 3. Touch bindings (Tap, TurboTap, Swipe, FreeLook, FollowAimTap)
        float touchRadius = 23f * scale;
        for (int i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            var center = ViewportMath.NormalizedToCanvas(binding.X, binding.Y, imageRect);
            bool selected = selectedTarget == MappingTargetKind.Touch && selectedBindingIndex == i;

            Color? kindColor = binding.Kind switch
            {
                TouchBindingKind.TurboTap => ThemePalette.Warning,
                TouchBindingKind.Swipe => Color.FromArgb(56, 189, 248),
                TouchBindingKind.FreeLook => Color.FromArgb(168, 85, 247),
                TouchBindingKind.FollowAimTap => ThemePalette.Danger,
                _ => null
            };

            if (binding.Kind == TouchBindingKind.Swipe)
            {
                var end = ViewportMath.NormalizedToCanvas(binding.EndX, binding.EndY, imageRect);
                DrawSwipeVector(g, center, end, kindColor!.Value, selected, scale);
            }

            string keyText = GameProfile.FormatKeyLabel(binding.Key);
            DrawCircle(
                center,
                touchRadius,
                keyText,
                selected,
                kindColor,
                dashed: binding.Kind == TouchBindingKind.TurboTap);

            string caption = binding.Kind switch
            {
                TouchBindingKind.TurboTap => $"⚡{binding.Name} ({binding.TurboCps}/s)",
                TouchBindingKind.Swipe => $"↗ {binding.Name}",
                TouchBindingKind.FreeLook => $"◉ {binding.Name}",
                TouchBindingKind.FollowAimTap => $"⊕ {binding.Name}",
                _ => binding.Name
            };
            DrawCaptionPill(center, touchRadius + 4f * scale, caption, selected, kindColor);
        }
    }

    /// <summary>
    /// Renders lightweight, non-intrusive translucent key pills during Play mode (toggled via F12).
    /// </summary>
    public static void DrawPlayHud(
        Graphics g,
        Rectangle imageRect,
        GameProfile profile,
        int opacityPercent,
        bool isFreeCursor,
        int dpi)
    {
        if (imageRect.IsEmpty)
        {
            return;
        }

        float scale = dpi / 96f;
        int alpha = Math.Clamp((int)Math.Round(opacityPercent / 100.0 * 235), 28, 225);
        int textAlpha = Math.Clamp(alpha + 35, 60, 250);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using var centerFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var textBrush = new SolidBrush(Color.FromArgb(textAlpha, 248, 250, 252));
        using var fillBrush = new SolidBrush(Color.FromArgb(alpha, 16, 20, 28));
        using var borderPen = new Pen(Color.FromArgb(alpha, 110, 145, 215), 1.15f * scale);

        void DrawHudPill(PointF center, string label)
        {
            if (string.IsNullOrEmpty(label))
            {
                return;
            }

            var measured = g.MeasureString(label, Typography.Caption);
            float w = Math.Clamp(measured.Width + 10f * scale, 24f * scale, 88f * scale);
            float h = Math.Max(18f * scale, measured.Height + 3f * scale);
            var rect = new RectangleF(center.X - w / 2f, center.Y - h / 2f, w, h);

            using var path = ThemeApplier.CreateRoundedRect(rect, h / 2f);
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);
            g.DrawString(label, Typography.Caption, textBrush, rect, centerFormat);
        }

        if (profile.WheelEnabled)
        {
            var wheelCenter = ViewportMath.NormalizedToCanvas(profile.WheelX, profile.WheelY, imageRect);
            float r = profile.Radius * Math.Min(imageRect.Width, imageRect.Height);
            using var ringPen = new Pen(Color.FromArgb(Math.Max(20, alpha / 2), 120, 140, 175), 1f * scale)
            {
                DashStyle = DashStyle.Dot
            };
            g.DrawEllipse(ringPen, wheelCenter.X - r, wheelCenter.Y - r, r * 2f, r * 2f);

            DrawHudPill(new PointF(wheelCenter.X, wheelCenter.Y - r * 0.68f), GameProfile.FormatKeyLabel(profile.WheelUpKey));
            DrawHudPill(new PointF(wheelCenter.X - r * 0.68f, wheelCenter.Y), GameProfile.FormatKeyLabel(profile.WheelLeftKey));
            DrawHudPill(new PointF(wheelCenter.X, wheelCenter.Y + r * 0.68f), GameProfile.FormatKeyLabel(profile.WheelDownKey));
            DrawHudPill(new PointF(wheelCenter.X + r * 0.68f, wheelCenter.Y), GameProfile.FormatKeyLabel(profile.WheelRightKey));
        }

        foreach (var binding in profile.Bindings)
        {
            var center = ViewportMath.NormalizedToCanvas(binding.X, binding.Y, imageRect);
            string badge = binding.Kind switch
            {
                TouchBindingKind.FreeLook => "◉ " + GameProfile.FormatKeyLabel(binding.Key),
                TouchBindingKind.TurboTap => "⚡" + GameProfile.FormatKeyLabel(binding.Key),
                TouchBindingKind.Swipe => "↗" + GameProfile.FormatKeyLabel(binding.Key),
                _ => GameProfile.FormatKeyLabel(binding.Key)
            };
            DrawHudPill(center, badge);
        }

        if (isFreeCursor)
        {
            string tip = $"鼠标交互中 · 按 {GameProfile.FormatKeyLabel(profile.FreeCursorKey)} 锁回视角";
            var measured = g.MeasureString(tip, Typography.SmallBold);
            float bannerW = measured.Width + 22f * scale;
            float bannerH = Math.Max(24f * scale, measured.Height + 6f * scale);
            var bannerRect = new RectangleF(
                imageRect.X + (imageRect.Width - bannerW) / 2f,
                imageRect.Y + 10f * scale,
                bannerW,
                bannerH);
            using var bannerPath = ThemeApplier.CreateRoundedRect(bannerRect, bannerH / 2f);
            using var bannerFill = new SolidBrush(Color.FromArgb(205, 24, 36, 62));
            using var bannerBorder = new Pen(ThemePalette.Accent, 1.2f * scale);
            using var bannerText = new SolidBrush(Color.White);
            g.FillPath(bannerFill, bannerPath);
            g.DrawPath(bannerBorder, bannerPath);
            g.DrawString(tip, Typography.SmallBold, bannerText, bannerRect, centerFormat);
        }
    }

    private static void DrawSwipeVector(Graphics g, PointF start, PointF end, Color color, bool selected, float scale)
    {
        using var linePen = new Pen(Color.FromArgb(selected ? 235 : 185, color), (selected ? 2.8f : 2.0f) * scale)
        {
            EndCap = LineCap.Round,
            StartCap = LineCap.Round
        };
        g.DrawLine(linePen, start, end);

        float dx = end.X - start.X;
        float dy = end.Y - start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len > 8f)
        {
            float ux = dx / len;
            float uy = dy / len;
            float arrowLen = 11f * scale;
            float arrowHalf = 5.5f * scale;
            var p1 = new PointF(end.X - ux * arrowLen - uy * arrowHalf, end.Y - uy * arrowLen + ux * arrowHalf);
            var p2 = new PointF(end.X - ux * arrowLen + uy * arrowHalf, end.Y - uy * arrowLen - ux * arrowHalf);
            using var arrowBrush = new SolidBrush(Color.FromArgb(230, color));
            g.FillPolygon(arrowBrush, [end, p1, p2]);
        }

        float endRadius = 8.5f * scale;
        using var endFill = new SolidBrush(selected ? color : Color.FromArgb(200, 24, 32, 46));
        using var endBorder = new Pen(Color.White, 1.4f * scale);
        g.FillEllipse(endFill, end.X - endRadius, end.Y - endRadius, endRadius * 2f, endRadius * 2f);
        g.DrawEllipse(endBorder, end.X - endRadius, end.Y - endRadius, endRadius * 2f, endRadius * 2f);
    }

    public static OverlayHitResult HitTest(Point point, Rectangle imageRect, GameProfile profile, int dpi)
    {
        if (imageRect.IsEmpty || !imageRect.Contains(point))
        {
            return new OverlayHitResult(false, MappingTargetKind.Wheel, -1, false);
        }

        float scale = dpi / 96f;
        float touchHit = 25f * scale;
        float swipeEndHit = 14f * scale;
        float aimHit = 25f * scale;
        float handleHit = 14f * scale;

        // Check swipe end-handles first so arrow tips can be dragged even when near another marker
        for (int i = profile.Bindings.Count - 1; i >= 0; i--)
        {
            if (profile.Bindings[i].Kind != TouchBindingKind.Swipe)
            {
                continue;
            }

            var end = ViewportMath.NormalizedToCanvas(profile.Bindings[i].EndX, profile.Bindings[i].EndY, imageRect);
            if (Math.Abs(point.X - end.X) < swipeEndHit && Math.Abs(point.Y - end.Y) < swipeEndHit)
            {
                return new OverlayHitResult(true, MappingTargetKind.Touch, i, IsWheelResizeHandle: false, IsSwipeEndHandle: true);
            }
        }

        for (int i = profile.Bindings.Count - 1; i >= 0; i--)
        {
            var center = ViewportMath.NormalizedToCanvas(profile.Bindings[i].X, profile.Bindings[i].Y, imageRect);
            if (Math.Abs(point.X - center.X) < touchHit && Math.Abs(point.Y - center.Y) < touchHit)
            {
                return new OverlayHitResult(true, MappingTargetKind.Touch, i, false);
            }
        }

        if (profile.EffectiveCameraMode != CameraControlMode.Disabled)
        {
            var aim = ViewportMath.NormalizedToCanvas(profile.AimX, profile.AimY, imageRect);
            if (Math.Abs(point.X - aim.X) < aimHit && Math.Abs(point.Y - aim.Y) < aimHit)
            {
                return new OverlayHitResult(true, MappingTargetKind.Aim, -1, false);
            }
        }

        if (profile.WheelEnabled)
        {
            var wheel = ViewportMath.NormalizedToCanvas(profile.WheelX, profile.WheelY, imageRect);
            float wheelRadius = profile.Radius * Math.Min(imageRect.Width, imageRect.Height);
            bool nearHandle = Math.Abs(point.X - (wheel.X + wheelRadius)) < handleHit &&
                              Math.Abs(point.Y - wheel.Y) < handleHit;

            float wheelHitRadius = wheelRadius + 12f * scale;
            double dx = point.X - wheel.X;
            double dy = point.Y - wheel.Y;
            if (nearHandle || dx * dx + dy * dy < wheelHitRadius * wheelHitRadius)
            {
                return new OverlayHitResult(true, MappingTargetKind.Wheel, -1, nearHandle);
            }
        }

        return new OverlayHitResult(false, MappingTargetKind.Wheel, -1, false);
    }
}
