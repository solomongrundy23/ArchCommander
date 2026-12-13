using System.Runtime.InteropServices;

namespace ArchCommander.Services;

/// <summary>
/// Системные «маячки» о завершении операции: мигание кнопки на панели задач
/// и короткий системный звук.
/// </summary>
public static class SystemNotification
{
    private const uint FLASHW_ALL = 0x00000003;
    private const uint FLASHW_TIMERNOFG = 0x0000000C;
    private const uint MB_ICONASTERISK = 0x00000040;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    public static bool IsWindowActive(nint windowHandle) => GetForegroundWindow() == windowHandle;

    public static void FlashTaskbar(nint windowHandle, uint count = 3)
    {
        try
        {
            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = windowHandle,
                dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
                uCount = count,
                dwTimeout = 0
            };

            FlashWindowEx(ref info);
        }
        catch
        {
            // мигание — необязательный эффект
        }
    }

    public static void Beep()
    {
        try
        {
            MessageBeep(MB_ICONASTERISK);
        }
        catch
        {
            // звук может быть отключён в системе
        }
    }
}
