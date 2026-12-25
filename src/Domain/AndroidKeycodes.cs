namespace PhoneNotify.Domain;

internal static class AndroidKeycodes
{
    public const int Home = 3;
    public const int Back = 4;

    public const int Num0 = 7;
    public const int DPadUp = 19;
    public const int DPadDown = 20;
    public const int DPadLeft = 21;
    public const int DPadRight = 22;

    public const int VolumeUp = 24;
    public const int VolumeDown = 25;
    public const int Power = 26;

    public const int KeyA = 29;
    public const int KeyC = 31;
    public const int KeyV = 50;
    public const int KeyX = 52;
    public const int KeyY = 53;
    public const int KeyZ = 54;

    public const int Tab = 61;
    public const int Space = 62;
    public const int Enter = 66;
    public const int Del = 67; // Backspace

    public const int Menu = 82;
    public const int PageUp = 92;
    public const int PageDown = 93;

    public const int Escape = 111;
    public const int ForwardDel = 112; // Delete
    public const int MoveHome = 122;
    public const int MoveEnd = 123;

    public const int VolumeMute = 164;
    public const int AppSwitch = 187;

    public const int Sleep = 223;
    public const int Wakeup = 224;

    public const int Cut = 277;
    public const int Copy = 278;
    public const int Paste = 279;

    public const int MetaShiftOn = 0x00000001;
    public const int MetaAltOn = 0x00000002;
    public const int MetaCtrlOn = 0x00001000;

    public static int BuildMetaState(Keys modifiers)
    {
        int meta = 0;
        if ((modifiers & Keys.Shift) != 0)
        {
            meta |= MetaShiftOn;
        }

        if ((modifiers & Keys.Alt) != 0)
        {
            meta |= MetaAltOn;
        }

        if ((modifiers & Keys.Control) != 0)
        {
            meta |= MetaCtrlOn;
        }

        return meta;
    }

    /// <summary>
    /// Maps non-character editing, navigation, and Ctrl shortcuts in Browse mode to Android KeyEvents.
    /// Printable characters are handled via KeyPress / text injection so shifted symbols match the PC layout.
    /// </summary>
    public static bool TryMapBrowseSpecialKey(Keys keyCode, Keys modifiers, out int androidKeycode, out int metaState)
    {
        metaState = BuildMetaState(modifiers);

        if ((modifiers & Keys.Control) != 0 && (modifiers & Keys.Alt) == 0)
        {
            androidKeycode = keyCode switch
            {
                Keys.A => KeyA,
                Keys.X => KeyX,
                Keys.Z => KeyZ,
                Keys.Y => KeyY,
                _ => 0
            };
            if (androidKeycode != 0)
            {
                return true;
            }
        }

        androidKeycode = keyCode switch
        {
            Keys.Back => Del,
            Keys.Delete => ForwardDel,
            Keys.Return => Enter,
            Keys.Tab => Tab,
            Keys.Escape => Back,
            Keys.Up => DPadUp,
            Keys.Down => DPadDown,
            Keys.Left => DPadLeft,
            Keys.Right => DPadRight,
            Keys.Home => MoveHome,
            Keys.End => MoveEnd,
            Keys.PageUp => PageUp,
            Keys.PageDown => PageDown,
            _ => 0
        };

        return androidKeycode != 0;
    }
}
