using System.Runtime.InteropServices;

namespace PhoneNotify.Infrastructure.Native;

internal sealed class LiveVideoSurface : IDisposable
{
    private readonly IntPtr _source;
    private IntPtr _thumbnail;

    public Rectangle Destination { get; private set; }
    public Rectangle Source { get; private set; }
    public bool Visible { get; private set; }

    public LiveVideoSurface(IntPtr destination, IntPtr source)
    {
        _source = source;
        Marshal.ThrowExceptionForHR(NativeMethods.DwmRegisterThumbnail(destination, source, out _thumbnail));
    }

    public void Update(Rectangle image, Rectangle viewport, bool visible)
    {
        var clip = Rectangle.Intersect(image, viewport);
        visible &= clip.Width > 0 && clip.Height > 0 && image.Width > 0 && image.Height > 0;

        Rectangle crop = Rectangle.Empty;
        if (visible)
        {
            if (!NativeMethods.GetClientRect(_source, out var size) || size.Right <= 0 || size.Bottom <= 0)
            {
                throw new IOException("视频窗口已关闭。");
            }

            crop = Rectangle.FromLTRB(
                (int)((long)(clip.Left - image.Left) * size.Right / image.Width),
                (int)((long)(clip.Top - image.Top) * size.Bottom / image.Height),
                (int)((long)(clip.Right - image.Left) * size.Right / image.Width),
                (int)((long)(clip.Bottom - image.Top) * size.Bottom / image.Height));
        }

        if (clip == Destination && crop == Source && visible == Visible)
        {
            return;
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
