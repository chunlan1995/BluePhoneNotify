namespace PhoneNotify.Domain;

internal static class ViewportMath
{
    public const float MinZoom = 0.5f;
    public const float MaxZoom = 4.0f;

    public static Rectangle VideoBounds(Size canvas, Size screen)
    {
        if (canvas.Width <= 0 || canvas.Height <= 0 || screen.Width <= 0 || screen.Height <= 0)
        {
            return Rectangle.Empty;
        }

        double scale = Math.Min((double)canvas.Width / screen.Width, (double)canvas.Height / screen.Height);
        var fitted = new Size((int)(screen.Width * scale), (int)(screen.Height * scale));
        return new Rectangle(
            (canvas.Width - fitted.Width) / 2,
            (canvas.Height - fitted.Height) / 2,
            fitted.Width,
            fitted.Height);
    }

    public static Rectangle ViewportBounds(Size canvas, Size screen, float zoom, PointF pan)
    {
        var fit = VideoBounds(canvas, screen);
        if (fit.IsEmpty)
        {
            return Rectangle.Empty;
        }

        int width = Math.Max(1, (int)Math.Round(fit.Width * zoom));
        int height = Math.Max(1, (int)Math.Round(fit.Height * zoom));

        float maxPanX = Math.Max(0f, (width - canvas.Width) / 2f);
        float maxPanY = Math.Max(0f, (height - canvas.Height) / 2f);

        int x = (canvas.Width - width) / 2 + (int)Math.Clamp(pan.X, -maxPanX, maxPanX);
        int y = (canvas.Height - height) / 2 + (int)Math.Clamp(pan.Y, -maxPanY, maxPanY);
        return new Rectangle(x, y, width, height);
    }

    public static (float Zoom, PointF Pan) ZoomAt(
        Size canvas,
        Size screen,
        float currentZoom,
        PointF currentPan,
        float targetZoom,
        Point anchor)
    {
        var oldRect = ViewportBounds(canvas, screen, currentZoom, currentPan);
        if (oldRect.IsEmpty)
        {
            return (currentZoom, currentPan);
        }

        float normX = (float)(anchor.X - oldRect.X) / oldRect.Width;
        float normY = (float)(anchor.Y - oldRect.Y) / oldRect.Height;

        float nextZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
        var unpanned = ViewportBounds(canvas, screen, nextZoom, PointF.Empty);
        var rawPan = new PointF(
            anchor.X - unpanned.X - normX * unpanned.Width,
            anchor.Y - unpanned.Y - normY * unpanned.Height);

        var clampedRect = ViewportBounds(canvas, screen, nextZoom, rawPan);
        var clampedPan = new PointF(
            clampedRect.X - (canvas.Width - clampedRect.Width) / 2f,
            clampedRect.Y - (canvas.Height - clampedRect.Height) / 2f);

        return (nextZoom, clampedPan);
    }

    public static PointF ClampPan(Size canvas, Size screen, float zoom, PointF pan)
    {
        var rect = ViewportBounds(canvas, screen, zoom, pan);
        if (rect.IsEmpty)
        {
            return PointF.Empty;
        }

        return new PointF(
            rect.X - (canvas.Width - rect.Width) / 2f,
            rect.Y - (canvas.Height - rect.Height) / 2f);
    }

    public static Point? CanvasToPhone(Point canvasPoint, Rectangle canvasClient, Rectangle imageRect, Size phoneScreen)
    {
        if (phoneScreen.Width <= 0 || phoneScreen.Height <= 0 || imageRect.IsEmpty)
        {
            return null;
        }

        if (!canvasClient.Contains(canvasPoint) || !imageRect.Contains(canvasPoint))
        {
            return null;
        }

        int phoneX = Math.Clamp((canvasPoint.X - imageRect.X) * phoneScreen.Width / imageRect.Width, 0, phoneScreen.Width - 1);
        int phoneY = Math.Clamp((canvasPoint.Y - imageRect.Y) * phoneScreen.Height / imageRect.Height, 0, phoneScreen.Height - 1);
        return new Point(phoneX, phoneY);
    }

    public static PointF NormalizedToCanvas(float normX, float normY, Rectangle imageRect) =>
        new(imageRect.X + normX * imageRect.Width, imageRect.Y + normY * imageRect.Height);

    public static (float X, float Y)? CanvasToNormalized(Point canvasPoint, Rectangle canvasClient, Rectangle imageRect)
    {
        if (imageRect.IsEmpty || !canvasClient.Contains(canvasPoint) || !imageRect.Contains(canvasPoint))
        {
            return null;
        }

        return (
            Math.Clamp((float)(canvasPoint.X - imageRect.X) / imageRect.Width, 0f, 1f),
            Math.Clamp((float)(canvasPoint.Y - imageRect.Y) / imageRect.Height, 0f, 1f));
    }

    public static (Point First, Point Second) TwoFingerSwipePoints(Size screen, int step, int totalSteps)
    {
        float progress = Math.Clamp((float)step / Math.Max(1, totalSteps), 0f, 1f);
        float y = 0.78f - 0.48f * progress;
        return (
            new Point((int)(screen.Width * 0.42f), (int)(screen.Height * y)),
            new Point((int)(screen.Width * 0.58f), (int)(screen.Height * y)));
    }
}
