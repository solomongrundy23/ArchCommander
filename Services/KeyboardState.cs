using System.Runtime.InteropServices;
using Windows.System;

namespace ArchCommander.Services;

/// <summary>
/// Состояние клавиш-модификаторов (глобальное, через GetAsyncKeyState):
/// работает и для реальной клавиатуры, и для синтетического ввода.
/// </summary>
public static class KeyboardState
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    public static bool IsDown(VirtualKey key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    public static bool Shift =>
        IsDown(VirtualKey.Shift) || IsDown(VirtualKey.LeftShift) || IsDown(VirtualKey.RightShift);

    public static bool Control =>
        IsDown(VirtualKey.Control) || IsDown(VirtualKey.LeftControl) || IsDown(VirtualKey.RightControl);

    public static bool Alt =>
        IsDown(VirtualKey.Menu) || IsDown(VirtualKey.LeftMenu) || IsDown(VirtualKey.RightMenu);
}
