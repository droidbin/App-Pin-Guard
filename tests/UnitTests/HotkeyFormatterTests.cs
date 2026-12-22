using Avalonia.Input;
using WindowsAppProtector.Services;
using Xunit;

namespace UnitTests;

// HotkeyFormatter reads the real modifier state through GetAsyncKeyState, so these tests assume no
// modifier key is physically held while they run (true on CI and on an idle machine).
public class HotkeyFormatterTests
{
    [Theory]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.RightCtrl)]
    [InlineData(Key.LeftAlt)]
    [InlineData(Key.RightAlt)]
    [InlineData(Key.LeftShift)]
    [InlineData(Key.RightShift)]
    [InlineData(Key.LWin)]
    [InlineData(Key.RWin)]
    public void FromKey_ModifierOnly_ReturnsNull(Key modifierKey)
    {
        Assert.Null(HotkeyFormatter.FromKey(modifierKey));
        Assert.Null(HotkeyFormatter.FromKey(modifierKey, KeyModifiers.Control));
    }

    [Theory]
    [InlineData(Key.A, "A")]
    [InlineData(Key.M, "M")]
    [InlineData(Key.Z, "Z")]
    [InlineData(Key.D0, "0")]
    [InlineData(Key.D9, "9")]
    [InlineData(Key.NumPad0, "Num0")]
    [InlineData(Key.NumPad9, "Num9")]
    [InlineData(Key.F1, "F1")]
    [InlineData(Key.F12, "F12")]
    [InlineData(Key.F24, "F24")]
    public void FromKey_AlphanumericAndFunctionKeys_FormatsExpectedText(Key key, string expected)
    {
        Assert.Equal(expected, HotkeyFormatter.FromKey(key));
    }

    [Theory]
    [InlineData(Key.Back, "Backspace")]
    [InlineData(Key.Tab, "Tab")]
    [InlineData(Key.Enter, "Enter")]
    [InlineData(Key.Escape, "Esc")]
    [InlineData(Key.Space, "Space")]
    [InlineData(Key.PageUp, "PageUp")]
    [InlineData(Key.PageDown, "PageDown")]
    [InlineData(Key.End, "End")]
    [InlineData(Key.Home, "Home")]
    [InlineData(Key.Left, "Left")]
    [InlineData(Key.Up, "Up")]
    [InlineData(Key.Right, "Right")]
    [InlineData(Key.Down, "Down")]
    [InlineData(Key.Insert, "Insert")]
    [InlineData(Key.Delete, "Delete")]
    [InlineData(Key.Add, "Num+")]
    [InlineData(Key.Subtract, "Num-")]
    [InlineData(Key.Multiply, "Num*")]
    [InlineData(Key.Divide, "Num/")]
    [InlineData(Key.Decimal, "Num.")]
    public void FromKey_SpecialAndNumpadOperatorKeys_FormatsExpectedText(Key key, string expected)
    {
        Assert.Equal(expected, HotkeyFormatter.FromKey(key));
    }

    [Fact]
    public void FromKey_Modifiers_AreJoinedInCanonicalOrder()
    {
        const KeyModifiers all =
            KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Control;

        Assert.Equal("Ctrl+Alt+Shift+Win+K", HotkeyFormatter.FromKey(Key.K, all));
        Assert.Equal("Ctrl+Shift+L", HotkeyFormatter.FromKey(Key.L, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal("Alt+F4", HotkeyFormatter.FromKey(Key.F4, KeyModifiers.Alt));
    }

    [Theory]
    [InlineData(Key.None)]
    [InlineData(Key.CapsLock)]
    [InlineData(Key.OemSemicolon)]
    public void FromKey_UnsupportedKey_ReturnsNull(Key key)
    {
        Assert.Null(HotkeyFormatter.FromKey(key));
        Assert.Null(HotkeyFormatter.FromKey(key, KeyModifiers.Control));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x11)]
    [InlineData(0x12)]
    [InlineData(0x5B)]
    [InlineData(0x5C)]
    [InlineData(0xA0)]
    [InlineData(0xA1)]
    [InlineData(0xA2)]
    [InlineData(0xA3)]
    [InlineData(0xA4)]
    [InlineData(0xA5)]
    public void FromVirtualKey_ModifierOnly_ReturnsNull(int virtualKey)
    {
        Assert.Null(HotkeyFormatter.FromVirtualKey(virtualKey));
    }

    [Theory]
    [InlineData(0x41, "A")]
    [InlineData(0x5A, "Z")]
    [InlineData(0x30, "0")]
    [InlineData(0x39, "9")]
    [InlineData(0x60, "Num0")]
    [InlineData(0x69, "Num9")]
    [InlineData(0x70, "F1")]
    [InlineData(0x87, "F24")]
    [InlineData(0x08, "Backspace")]
    [InlineData(0x0D, "Enter")]
    [InlineData(0x1B, "Esc")]
    [InlineData(0x20, "Space")]
    [InlineData(0x6A, "Num*")]
    [InlineData(0x6B, "Num+")]
    [InlineData(0x6D, "Num-")]
    [InlineData(0x6E, "Num.")]
    [InlineData(0x6F, "Num/")]
    public void FromVirtualKey_ValidKey_FormatsExpectedText(int virtualKey, string expected)
    {
        Assert.Equal(expected, HotkeyFormatter.FromVirtualKey(virtualKey));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x14)]
    [InlineData(0xBA)]
    public void FromVirtualKey_UnsupportedKey_ReturnsNull(int virtualKey)
    {
        Assert.Null(HotkeyFormatter.FromVirtualKey(virtualKey));
    }
}
