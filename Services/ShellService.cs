using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace ArchCommander.Services;

public static class ShellService
{
    private const uint SHOP_FILEPATH = 0x2;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SHObjectProperties(IntPtr hwnd, uint objectType, string objectName, string? propertyPage);

    public static void Open(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static void OpenWithNotepad(string path)
    {
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>
    /// Показывает стандартный диалог свойств оболочки Windows. Вызов выполняется
    /// в отдельном STA-потоке, чтобы диалог не блокировал интерфейс приложения.
    /// </summary>
    public static void ShowProperties(string path, IntPtr owner)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            fullPath = path;
        }

        var thread = new Thread(() =>
        {
            try
            {
                if (!SHObjectProperties(owner, SHOP_FILEPATH, fullPath, null))
                {
                    Process.Start(new ProcessStartInfo(fullPath)
                    {
                        UseShellExecute = true,
                        Verb = "properties"
                    });
                }
            }
            catch
            {
                // диалог свойств недоступен — молча выходим
            }
        })
        {
            IsBackground = true,
            Name = "PropertiesWorker"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static void ShowInExplorer(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        else
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
    }

    public static void OpenConsole(string directory)
    {
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = directory,
            UseShellExecute = true
        });
    }
}
