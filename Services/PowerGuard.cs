using System.Runtime.InteropServices;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

/// <summary>
/// Не даёт компьютеру уйти в сон, пока идёт копирование/перемещение.
/// Использует Power Request API (тот же механизм, что у Проводника Windows),
/// поэтому запрос виден в <c>powercfg /requests</c>.
/// </summary>
public static class PowerGuard
{
    private const uint POWER_REQUEST_CONTEXT_VERSION = 0;
    private const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

    private const int PowerRequestDisplayRequired = 0;
    private const int PowerRequestSystemRequired = 1;
    private const int PowerRequestExecutionRequired = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr powerRequest, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr powerRequest, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static readonly object Sync = new();
    private static IntPtr _request;
    private static int _active;

    /// <summary>Активна ли сейчас блокировка сна.</summary>
    public static bool IsActive => Volatile.Read(ref _active) > 0;

    public static void Acquire()
    {
        lock (Sync)
        {
            if (_active > 0)
            {
                _active++;
                return;
            }

            try
            {
                var context = new REASON_CONTEXT
                {
                    Version = POWER_REQUEST_CONTEXT_VERSION,
                    Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
                    SimpleReasonString = Localization.T("Идёт копирование или перемещение файлов")
                };

                _request = PowerCreateRequest(ref context);
                if (_request == IntPtr.Zero)
                {
                    return;
                }

                PowerSetRequest(_request, PowerRequestSystemRequired);
                PowerSetRequest(_request, PowerRequestExecutionRequired);
                _active = 1;
            }
            catch
            {
                // не критично: операция продолжится, даже если сон не заблокирован
                _active = 0;
            }
        }
    }

    public static void Release()
    {
        lock (Sync)
        {
            if (_active <= 0) return;

            _active--;
            if (_active > 0) return;

            if (_request != IntPtr.Zero)
            {
                try
                {
                    PowerClearRequest(_request, PowerRequestSystemRequired);
                    PowerClearRequest(_request, PowerRequestExecutionRequired);
                    CloseHandle(_request);
                }
                catch
                {
                    // не критично
                }

                _request = IntPtr.Zero;
            }
        }
    }
}
