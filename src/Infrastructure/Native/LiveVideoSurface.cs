using System.Runtime.InteropServices;

namespace PhoneNotify.Infrastructure.Native;

internal sealed class LiveVideoSurface : IDisposable
{
    private readonly IntPtr _source;
    private readonly bool _syncSourceToViewport;
    private IntPtr _thumbnail;
    private Size _lastRequestedSourceSize;
    private long _lastResizeRequestMs;

    public Rectangle Destination { get; private set; }
    public Rectangle Source { get; private set; }
    public Size CurrentSourceSurfaceSize { get; private set; }
    public bool Visible { get; private set; }

    public LiveVideoSurface(IntPtr destination, IntPtr source, bool syncSourceToViewport = false)
    {
        _source = source;
        _syncSourceToViewport = syncSourceToViewport;
        Marshal.ThrowExceptionForHR(NativeMethods.DwmRegisterThumbnail(destination, source, out _thumbnail));
    }

    /// <summary>
    /// Updates the DWM thumbnail mapping and (when enabled) dynamically synchronizes the offscreen scrcpy D3D11 DXGI
    /// swapchain size to the full native stream resolution (or viewport physical size, proportionally fitted inside
    /// Windows track limits) so DWM never upscales a low-DPI buffer and downscales with clean supersampling.
    /// </summary>
    public bool Update(
        Rectangle image,
        Rectangle viewport,
        bool visible,
        bool allowSourceResize = true,
        Size nativeStreamSize = default)
    {
        var clip = Rectangle.Intersect(image, viewport);
        visible &= clip.Width > 0 && clip.Height > 0 && image.Width > 0 && image.Height > 0;
        bool scheduledAsyncSourceResize = false;

        Rectangle crop = Rectangle.Empty;
        if (visible)
        {
            Size srcSize = QueryAuthoritativeSourceSize();
            if (srcSize.Width <= 0 || srcSize.Height <= 0)
            {
                throw new IOException("视频窗口已关闭。");
            }

            if (_syncSourceToViewport && allowSourceResize)
            {
                scheduledAsyncSourceResize = TrySyncOffscreenSourceSize(image.Size, nativeStreamSize, srcSize);
                if (scheduledAsyncSourceResize)
                {
                    var refreshed = QueryAuthoritativeSourceSize();
                    if (refreshed.Width > 0 && refreshed.Height > 0)
                    {
                        srcSize = refreshed;
                    }
                }
            }

            CurrentSourceSurfaceSize = srcSize;
            crop = Rectangle.FromLTRB(
                (int)((long)(clip.Left - image.Left) * srcSize.Width / image.Width),
                (int)((long)(clip.Top - image.Top) * srcSize.Height / image.Height),
                (int)((long)(clip.Right - image.Left) * srcSize.Width / image.Width),
                (int)((long)(clip.Bottom - image.Top) * srcSize.Height / image.Height));
        }

        if (clip == Destination && crop == Source && visible == Visible)
        {
            return scheduledAsyncSourceResize;
        }

        var properties = new NativeMethods.DwmThumbnailProperties
        {
            Flags = NativeMethods.DwmTnpAll,
            Destination = new NativeMethods.NativeRect(clip),
            Source = new NativeMethods.NativeRect(crop),
            Opacity = 255,
            Visible = visible,
            SourceClientAreaOnly = true
        };

        Marshal.ThrowExceptionForHR(NativeMethods.DwmUpdateThumbnailProperties(_thumbnail, ref properties));
        Destination = clip;
        Source = crop;
        Visible = visible;
        return scheduledAsyncSourceResize;
    }

    private Size QueryAuthoritativeSourceSize()
    {
        if (_thumbnail != IntPtr.Zero &&
            NativeMethods.DwmQueryThumbnailSourceSize(_thumbnail, out var dwmSize) == 0 &&
            dwmSize.Cx > 0 &&
            dwmSize.Cy > 0)
        {
            return new Size(dwmSize.Cx, dwmSize.Cy);
        }

        if (NativeMethods.GetClientRect(_source, out var client) && client.Right > 0 && client.Bottom > 0)
        {
            return new Size(client.Right, client.Bottom);
        }

        return Size.Empty;
    }

    private bool TrySyncOffscreenSourceSize(Size targetImageSize, Size nativeStreamSize, Size currentSourceSize)
    {
        int maxTrackW = Math.Max(1920, NativeMethods.GetSystemMetrics(NativeMethods.SmCxMaxTrack) - 24);
        int maxTrackH = Math.Max(1080, NativeMethods.GetSystemMetrics(NativeMethods.SmCyMaxTrack) - 24);

        // Supersample at full native phone stream resolution whenever nativeStreamSize has matching orientation,
        // or at targetImageSize when larger (e.g. fullscreen / zoomed), proportionally fitted to maxTrack!
        double targetW = targetImageSize.Width;
        double targetH = targetImageSize.Height;
        if (nativeStreamSize.Width > 0 && nativeStreamSize.Height > 0)
        {
            bool sameOrientation = (nativeStreamSize.Width >= nativeStreamSize.Height) ==
                                   (targetImageSize.Width >= targetImageSize.Height);
            if (sameOrientation &&
                (nativeStreamSize.Width > targetW || nativeStreamSize.Height > targetH))
            {
                targetW = nativeStreamSize.Width;
                targetH = nativeStreamSize.Height;
            }
        }

        if (targetW > maxTrackW || targetH > maxTrackH)
        {
            double fit = Math.Min(maxTrackW / targetW, maxTrackH / targetH);
            targetW *= fit;
            targetH *= fit;
        }

        int desiredW = Math.Max(128, ((int)Math.Round(targetW)) & ~1);
        int desiredH = Math.Max(128, ((int)Math.Round(targetH)) & ~1);

        if (Math.Abs(currentSourceSize.Width - desiredW) <= 4 &&
            Math.Abs(currentSourceSize.Height - desiredH) <= 4)
        {
            _lastRequestedSourceSize = new Size(desiredW, desiredH);
            return false;
        }

        long now = Environment.TickCount64;
        if (_lastRequestedSourceSize == new Size(desiredW, desiredH) && now - _lastResizeRequestMs < 220)
        {
            return false;
        }

        _lastRequestedSourceSize = new Size(desiredW, desiredH);
        _lastResizeRequestMs = now;

        const uint flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow | NativeMethods.SwpAsyncWindowPos;
        _ = NativeMethods.SetWindowPos(_source, IntPtr.Zero, -32000, -32000, desiredW, desiredH, flags);
        return true;
    }

    public void Dispose()
    {
        if (_thumbnail != IntPtr.Zero)
        {
            NativeMethods.DwmUnregisterThumbnail(_thumbnail);
            _thumbnail = IntPtr.Zero;
        }
    }
}
