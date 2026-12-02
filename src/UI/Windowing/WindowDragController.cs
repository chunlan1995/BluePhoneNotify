using PhoneNotify.Infrastructure.Native;

namespace PhoneNotify.UI.Windowing;

/// <summary>
/// Non-modal titlebar drag and 8-edge resize controller that raises WM_ENTERSIZEMOVE/WM_EXITSIZEMOVE
/// without entering DefWindowProc's blocking modal move/size loop, keeping DWM video compositing fluid.
/// </summary>
internal sealed class WindowDragController
{
    private readonly Form _form;
    private Rectangle _originalBounds;
    private Rectangle _originBounds;
    private Point _startPointer;
    private Point _currentPointer;
    private FormWindowState _originalState;
    private int _hitTest;
    private bool _moved;

    public bool Active => _hitTest != 0;

    public WindowDragController(Form form)
    {
        _form = form;
    }

    public bool HandleMessage(ref Message message)
    {
        if (message.Msg == NativeMethods.WmNcLButtonDown &&
            _form.TopLevel &&
            IsDragOrResizeHit((int)message.WParam))
        {
            Begin((int)message.WParam, Cursor.Position);
            return true;
        }

        if (!Active)
        {
            return false;
        }

        switch (message.Msg)
        {
            case NativeMethods.WmMouseMove:
                Move(Cursor.Position);
                return true;
            case NativeMethods.WmLButtonUp:
                Move(Cursor.Position);
                End(cancel: false);
                return true;
            case NativeMethods.WmKeyDown when (int)message.WParam == NativeMethods.VkEscape:
                End(cancel: true);
                return true;
            case NativeMethods.WmCancelMode:
                End(cancel: true);
                return false;
            case NativeMethods.WmCaptureChanged:
                End(cancel: false);
                return false;
            default:
                return false;
        }
    }

    public void Begin(int edge, Point pointer)
    {
        _originalBounds = _originBounds = _form.Bounds;
        _originalState = _form.WindowState;
        _startPointer = _currentPointer = pointer;
        _hitTest = edge;
        _moved = false;

        NativeMethods.SendMessage(_form.Handle, NativeMethods.WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
        _form.Capture = true;
    }

    public void Move(Point pointer)
    {
        if (!Active)
        {
            return;
        }

        _currentPointer = pointer;
        int dx = pointer.X - _startPointer.X;
        int dy = pointer.Y - _startPointer.Y;

        if (!_moved &&
            Math.Abs(dx) < SystemInformation.DragSize.Width / 2 &&
            Math.Abs(dy) < SystemInformation.DragSize.Height / 2)
        {
            return;
        }

        if (!_moved && _hitTest == NativeMethods.HtCaption && _form.WindowState == FormWindowState.Maximized)
        {
            var restore = _form.RestoreBounds;
            float anchor = _originalBounds.Width > 0
                ? (float)(_startPointer.X - _originalBounds.X) / _originalBounds.Width
                : 0.5f;
            _form.WindowState = FormWindowState.Normal;
            _originBounds = new Rectangle(
                pointer.X - (int)(restore.Width * anchor),
                pointer.Y - Math.Min(_startPointer.Y - _originalBounds.Y, SystemInformation.CaptionHeight),
                restore.Width,
                restore.Height);
            _startPointer = pointer;
            dx = 0;
            dy = 0;
        }

        _moved = true;
        _form.Bounds = ComputeBounds(_originBounds, _hitTest, dx, dy, _form.MinimumSize, _form.MaximumSize);
    }

    public static Rectangle ComputeBounds(Rectangle bounds, int hit, int dx, int dy, Size minimum, Size maximum)
    {
        if (hit == NativeMethods.HtCaption)
        {
            bounds.Offset(dx, dy);
            return bounds;
        }

        bool left = hit is NativeMethods.HtLeft or NativeMethods.HtTopLeft or NativeMethods.HtBottomLeft;
        bool right = hit is NativeMethods.HtRight or NativeMethods.HtTopRight or NativeMethods.HtBottomRight;
        bool top = hit is NativeMethods.HtTop or NativeMethods.HtTopLeft or NativeMethods.HtTopRight;
        bool bottom = hit is NativeMethods.HtBottom or NativeMethods.HtBottomLeft or NativeMethods.HtBottomRight;

        int minW = Math.Max(1, minimum.Width);
        int maxW = maximum.Width > 0 ? maximum.Width : int.MaxValue;
        int minH = Math.Max(1, minimum.Height);
        int maxH = maximum.Height > 0 ? maximum.Height : int.MaxValue;

        int width = Math.Clamp(bounds.Width + (left ? -dx : right ? dx : 0), minW, maxW);
        int height = Math.Clamp(bounds.Height + (top ? -dy : bottom ? dy : 0), minH, maxH);

        return new Rectangle(
            left ? bounds.Right - width : bounds.Left,
            top ? bounds.Bottom - height : bounds.Top,
            width,
            height);
    }

    public void End(bool cancel)
    {
        if (!Active)
        {
            return;
        }

        int edge = _hitTest;
        _hitTest = 0;
        _form.Capture = false;

        if (cancel)
        {
            _form.WindowState = FormWindowState.Normal;
            _form.Bounds = _originalBounds;
            _form.WindowState = _originalState;
        }
        else if (_moved && edge == NativeMethods.HtCaption)
        {
            ApplyEdgeSnap(_currentPointer);
        }

        NativeMethods.SendMessage(_form.Handle, NativeMethods.WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
    }

    private void ApplyEdgeSnap(Point pointer)
    {
        var area = Screen.FromPoint(pointer).WorkingArea;
        int margin = 8 * _form.DeviceDpi / 96;
        bool left = pointer.X <= area.Left + margin;
        bool right = pointer.X >= area.Right - margin;
        bool top = pointer.Y <= area.Top + margin;
        bool bottom = pointer.Y >= area.Bottom - margin;

        if (top && !left && !right)
        {
            _form.WindowState = FormWindowState.Maximized;
        }
        else if (left || right)
        {
            _form.Bounds = new Rectangle(
                left ? area.Left : area.Left + area.Width / 2,
                top ? area.Top : bottom ? area.Top + area.Height / 2 : area.Top,
                area.Width / 2,
                top || bottom ? area.Height / 2 : area.Height);
        }
    }

    private static bool IsDragOrResizeHit(int hit) =>
        hit == NativeMethods.HtCaption || (hit >= NativeMethods.HtLeft && hit <= NativeMethods.HtBottomRight);
}
