using System.Runtime.InteropServices;

namespace ArchCommander.Services;

/// <summary>
/// Портативные устройства (MTP: телефоны, камеры, Nintendo Switch и т. п.).
/// Они не являются дисками и недоступны по обычному пути, но видны в оболочке
/// Windows («Этот компьютер»), поэтому перечисляем их через Shell.Application
/// и открываем в Проводнике.
/// </summary>
public static class PortableDevices
{
    public sealed record Device(string Name, string ShellPath);

    public static IReadOnlyList<Device> GetDevices()
    {
        var result = new List<Device>();

        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return result;

        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return result;

            dynamic app = shell;
            dynamic thisPc = app.NameSpace(17);       // ssfDRIVES — «Этот компьютер»
            dynamic items = thisPc.Items();
            int count = items.Count;

            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);

                    // диски с буквой обрабатываются отдельно
                    if ((bool)item.IsFileSystem) continue;
                    if (!(bool)item.IsFolder) continue;

                    string? name = item.Name as string;
                    string? path = item.Path as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;

                    result.Add(new Device(name, path));
                }
                catch
                {
                    // отдельные элементы оболочки могут быть недоступны
                }
            }
        }
        catch
        {
            // оболочка недоступна — просто нет портативных устройств
        }
        finally
        {
            if (shell is not null)
            {
                try { Marshal.ReleaseComObject(shell); } catch { }
            }
        }

        return result;
    }

    /// <summary>Открывает устройство в Проводнике (у MTP нет обычного пути).</summary>
    public static bool Open(string shellPath)
    {
        if (string.IsNullOrWhiteSpace(shellPath)) return false;

        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return false;

        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return false;

            dynamic app = shell;
            dynamic thisPc = app.NameSpace(17);
            dynamic items = thisPc.Items();
            int count = items.Count;

            for (int i = 0; i < count; i++)
            {
                dynamic item = items.Item(i);
                string? path = item.Path as string;
                if (!string.Equals(path, shellPath, StringComparison.OrdinalIgnoreCase)) continue;

                item.InvokeVerb("open");
                return true;
            }
        }
        catch
        {
            // не удалось открыть — сообщим вызывающему
        }
        finally
        {
            if (shell is not null)
            {
                try { Marshal.ReleaseComObject(shell); } catch { }
            }
        }

        return false;
    }
}
