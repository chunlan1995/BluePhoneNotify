using System.Drawing.Drawing2D;
using System.Drawing.Text;
using PhoneNotify.Domain;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

internal readonly record struct OverlayHitResult(bool IsHit, MappingTargetKind Target, int BindingIndex, bool IsWheelResizeHandle);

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

        float scale = dpi / 96f;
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

        void DrawCircle(PointF center, float radius, string label, bool selected, bool softFill = false)
        {
            if (selected)
            {
                using var glowPen = new Pen(Color.FromArgb(95, ThemePalette.Accent), 6f * scale);
                g.DrawEllipse(glowPen, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            }

            Color fillColor = selected
                ? Color.FromArgb(softFill ? 140 : 225, 36, 52, 82)
                : Color.FromArgb(softFill ? 115 : 210, 22, 25, 33);
            Color borderColor = selected ? ThemePalette.Accent : Color.FromArgb(210, 152, 162, 184);

            using var fill = new SolidBrush(fillColor);
            using var pen = new Pen(borderColor, (selected ? 2.4f : 1.75f) * scale);
            g.FillEllipse(fill, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            g.DrawEllipse(pen, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);

            if (label.Length > 0)
            {
                var labelRect = new RectangleF(center.X - radius, center.Y - 12f * scale, radius * 2f, 24f * scale);
                g.DrawString(label, Typography.BodyBold, whiteBrush, labelRect, centerFormat);
            }
        }

        void DrawCaptionPill(PointF center, float yOffset, string caption, bool selected)
        {
            if (string.IsNullOrWhiteSpace(caption))
            {
                return;
            }

            var measured = g.MeasureString(caption, Typography.Caption);
            float pillW = Math.Clamp(measured.Width + 12f * scale, 36f * scale, 124f * scale);
            float pillH = Math.Max(18f * scale, measured.Height + 4f * scale);
            var rect = new RectangleF(center.X - pillW / 2f, center.Y + yOffset, pillW, pillH);

            using var path = ThemeApplier.CreateRoundedRect(rect, pillH / 2f);
            using var bg = new SolidBrush(Color.FromArgb(205, 18, 20, 26));
            using var border = new Pen(selected ? ThemePalette.Accent : Color.FromArgb(130, 88, 96, 114), 1f);
            g.FillPath(bg, path);
            g.DrawPath(border, path);
            g.DrawString(caption, Typography.Caption, whiteBrush, rect, centerFormat);
        }

        // 1. WASD movement wheel
        var wheelCenter = ViewportMath.NormalizedToCanvas(profile.WheelX, profile.WheelY, imageRect);
        float wheelRadius = profile.Radius * imageRect.Height;
        bool wheelSelected = selectedTarget == MappingTargetKind.Wheel;

        DrawCircle(wheelCenter, wheelRadius, "", wheelSelected, softFill: true);
        DrawCircle(wheelCenter, 12f * scale, "", false);

        foreach (var (text, ox, oy) in new[] { ("W", 0f, -0.64f), ("A", -0.64f, 0f), ("S", 0f, 0.64f), ("D", 0.64f, 0f) })
        {
            float box = 22f * scale;
            var rect = new RectangleF(
                wheelCenter.X + ox * wheelRadius - box / 2f,
                wheelCenter.Y + oy * wheelRadius - box / 2f,
                box,
                box);
            g.DrawString(text, Typography.SmallBold, mutedBrush, rect, centerFormat);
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

        // 2. FPS aim marker
        if (profile.Fps)
        {
            var aimCenter = ViewportMath.NormalizedToCanvas(profile.AimX, profile.AimY, imageRect);
            bool aimSelected = selectedTarget == MappingTargetKind.Aim;
            DrawCircle(aimCenter, 23f * scale, "⊕", aimSelected);
            DrawCaptionPill(aimCenter, 27f * scale, "视角", aimSelected);
        }

        // 3. Discrete touch bindings
        float touchRadius = 24f * scale;
        for (int i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            var center = ViewportMath.NormalizedToCanvas(binding.X, binding.Y, imageRect);
            bool selected = selectedTarget == MappingTargetKind.Touch && selectedBindingIndex == i;
            DrawCircle(center, touchRadius, GameProfile.FormatKeyLabel(binding.Key), selected);
            DrawCaptionPill(center, touchRadius + 4f * scale, binding.Name, selected);
        }
    }

    public static OverlayHitResult HitTest(Point point, Rectangle imageRect, GameProfile profile, int dpi)
    {
        if (imageRect.IsEmpty || !imageRect.Contains(point))
        {
            return new OverlayHitResult(false, MappingTargetKind.Wheel, -1, false);
        }

        float scale = dpi / 96f;
        float touchHit = 26f * scale;
        float aimHit = 26f * scale;
        float handleHit = 14f * scale;

        for (int i = profile.Bindings.Count - 1; i >= 0; i--)
        {
            var center = ViewportMath.NormalizedToCanvas(profile.Bindings[i].X, profile.Bindings[i].Y, imageRect);
            if (Math.Abs(point.X - center.X) < touchHit && Math.Abs(point.Y - center.Y) < touchHit)
            {
                return new OverlayHitResult(true, MappingTargetKind.Touch, i, false);
            }
        }

        if (profile.Fps)
        {
            var aim = ViewportMath.NormalizedToCanvas(profile.AimX, profile.AimY, imageRect);
            if (Math.Abs(point.X - aim.X) < aimHit && Math.Abs(point.Y - aim.Y) < aimHit)
            {
                return new OverlayHitResult(true, MappingTargetKind.Aim, -1, false);
            }
        }

        var wheel = ViewportMath.NormalizedToCanvas(profile.WheelX, profile.WheelY, imageRect);
        float wheelRadius = profile.Radius * imageRect.Height;
        bool nearHandle = Math.Abs(point.X - (wheel.X + wheelRadius)) < handleHit &&
                          Math.Abs(point.Y - wheel.Y) < handleHit;

        float wheelHitRadius = wheelRadius + 12f * scale;
        double dx = point.X - wheel.X;
        double dy = point.Y - wheel.Y;
        if (nearHandle || dx * dx + dy * dy < wheelHitRadius * wheelHitRadius)
        {
            return new OverlayHitResult(true, MappingTargetKind.Wheel, -1, nearHandle);
        }

        return new OverlayHitResult(false, MappingTargetKind.Wheel, -1, false);
    }
}
