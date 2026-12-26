using PhoneNotify.Infrastructure.Native;
using PhoneNotify.UI.Theme;

namespace PhoneNotify.UI.Workbench;

/// <summary>
/// Native zero-chrome Win32 EDIT (TextBox) IME bridge positioned at the user's clicked phone coordinates in Browse mode.
/// Provides 100% native Windows 11 TSF / IMM32 Chinese, English, and Emoji input directly on the phone screen
/// (with candidate window anchored at the clicked phone input box) and atomically flushes complete multi-character
/// phrases so rapid IME commits never split into character-by-character clipboard overwrites.
/// </summary>
internal sealed class NativePhoneImeBox : TextBox
{
    private readonly System.Windows.Forms.Timer _flushTimer = new() { Interval = 14 };
    private bool _imeComposing;
    private bool _clearingText;

    public bool IsImeComposing => _imeComposing || (IsHandleCreated && NativeMethods.HasActiveImmComposition(Handle));

    public event Action<string>? TextCommitted;

    public NativePhoneImeBox()
    {
        BorderStyle = BorderStyle.None;
        Multiline = false;
        AcceptsReturn = true;
        AcceptsTab = true;
        ShortcutsEnabled = false;
        ImeMode = ImeMode.NoControl;
        BackColor = ThemePalette.ViewportBackdrop;
        ForeColor = ThemePalette.ViewportBackdrop;
        Size = new Size(2, 16);
        Location = new Point(8, 8);
        TabStop = false;

        _flushTimer.Tick += (_, _) =>
        {
            if (IsImeComposing)
            {
                return;
            }

            _flushTimer.Stop();
            FlushCommittedTextNow();
        };
    }

    public void FocusAtCanvasPoint(Point canvasPoint, Size canvasSize)
    {
        if (!Enabled || !Visible)
        {
            return;
        }

        int targetX = Math.Clamp(canvasPoint.X, 2, Math.Max(2, canvasSize.Width - 6));
        int targetY = Math.Clamp(canvasPoint.Y, 2, Math.Max(2, canvasSize.Height - 20));
        var nextLoc = new Point(targetX, targetY);
        if (Location != nextLoc)
        {
            Location = nextLoc;
        }

        if (!Focused)
        {
            Focus();
        }

        if (IsHandleCreated)
        {
            _ = NativeMethods.HideCaret(Handle);
            NativeMethods.SetImeWindowPosition(Handle, 0, Height);
        }
    }

    public void EnableForBrowse()
    {
        if (!Visible)
        {
            Visible = true;
        }

        if (!Enabled)
        {
            Enabled = true;
        }
    }

    public void ResetAndDisable()
    {
        _flushTimer.Stop();
        _imeComposing = false;
        ClearBufferSilently();
        Enabled = false;
        Visible = false;
    }

    public void FlushCommittedTextNow()
    {
        _flushTimer.Stop();
        if (_clearingText || IsImeComposing || TextLength == 0)
        {
            return;
        }

        string committed = Text;
        ClearBufferSilently();
        if (!string.IsNullOrEmpty(committed))
        {
            TextCommitted?.Invoke(committed);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        if (code is Keys.Tab or Keys.Return or Keys.Escape or Keys.Up or Keys.Down or Keys.Left or Keys.Right)
        {
            return true;
        }

        return base.IsInputKey(keyData);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        if (IsHandleCreated)
        {
            _ = NativeMethods.HideCaret(Handle);
            NativeMethods.SetImeWindowPosition(Handle, 0, Height);
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (_clearingText)
        {
            return;
        }

        if (IsHandleCreated)
        {
            _ = NativeMethods.HideCaret(Handle);
        }

        if (IsImeComposing)
        {
            // Never disturb the Win32 EDIT buffer while TSF / Microsoft Pinyin / Sogou Pinyin is actively composing!
            return;
        }

        if (TextLength > 0)
        {
            _flushTimer.Stop();
            _flushTimer.Start();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Prevent single-line Win32 EDIT error beep on Enter / Escape / Tab / Backspace when buffer is empty
        if (!IsImeComposing && e.KeyCode is Keys.Return or Keys.Escape or Keys.Tab or Keys.Back)
        {
            e.SuppressKeyPress = true;
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeMethods.WmImeStartComposition:
                _imeComposing = true;
                _flushTimer.Stop();
                NativeMethods.SetImeWindowPosition(Handle, 0, Height);
                base.WndProc(ref m);
                return;

            case NativeMethods.WmImeComposition:
                _imeComposing = true;
                NativeMethods.SetImeWindowPosition(Handle, 0, Height);
                base.WndProc(ref m);
                if (((int)m.LParam & NativeMethods.GcsResultStr) != 0 && !NativeMethods.HasActiveImmComposition(Handle))
                {
                    _imeComposing = false;
                    if (TextLength > 0)
                    {
                        _flushTimer.Stop();
                        _flushTimer.Start();
                    }
                }

                return;

            case NativeMethods.WmImeEndComposition:
                base.WndProc(ref m);
                _imeComposing = false;
                if (TextLength > 0 && !NativeMethods.HasActiveImmComposition(Handle))
                {
                    _flushTimer.Stop();
                    _flushTimer.Start();
                }

                return;
        }

        base.WndProc(ref m);
    }

    private void ClearBufferSilently()
    {
        if (TextLength == 0)
        {
            return;
        }

        _clearingText = true;
        try
        {
            Clear();
        }
        finally
        {
            _clearingText = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _flushTimer.Stop();
            _flushTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}
