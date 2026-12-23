using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ArchCommander.Models;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

public static partial class FileSystemService
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            try
            {
                return StrCmpLogicalW(x, y);
            }
            catch
            {
                return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        path = path.Trim().Trim('"');
        if (path.Length == 0) return string.Empty;

        path = Environment.ExpandEnvironmentVariables(path);
        try
        {
            path = Path.GetFullPath(path);
        }
        catch
        {
            return string.Empty;
        }

        if (path.Length > 3 && (path.EndsWith('\\') || path.EndsWith('/')))
        {
            path = path.TrimEnd('\\', '/');
        }

        return path;
    }

    public static bool PathsEqual(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>true, если <paramref name="path"/> находится внутри каталога <paramref name="parent"/>.</summary>
    public static bool IsSubPath(string path, string parent)
    {
        string p = Normalize(path);
        string root = Normalize(parent);
        if (root.Length == 0) return false;
        if (p.Length <= root.Length) return false;
        string prefix = root.EndsWith('\\') ? root : root + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetParent(string path)
    {
        string normalized = Normalize(path);
        if (string.IsNullOrEmpty(normalized)) return null;
        if (normalized.Length <= 3) return null;
        var parent = Directory.GetParent(normalized);
        return parent?.FullName;
    }

    public static string GetUniquePath(string desired)
    {
        if (!File.Exists(desired) && !Directory.Exists(desired)) return desired;

        string dir = Path.GetDirectoryName(desired) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(desired);
        string ext = Path.GetExtension(desired);

        for (int i = 1; i < 10_000; i++)
        {
            string suffix = i == 1 ? T(" — копия") : F(" — копия ({0})", i);
            string candidate = Path.Combine(dir, name + suffix + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }

        return Path.Combine(dir, name + Guid.NewGuid().ToString("N") + ext);
    }

    public static Regex[]? BuildMask(string? mask)
    {
        if (string.IsNullOrWhiteSpace(mask)) return null;

        var parts = mask.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        if (parts.Any(p => p is "*" or "*.*")) return null;

        var regexes = new List<Regex>(parts.Length);
        foreach (var part in parts)
        {
            string pattern = "^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            regexes.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        return regexes.ToArray();
    }

    public static List<FileEntry> Enumerate(string path, string? mask, bool showHidden)
    {
        var result = new List<FileEntry>(256);
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return result;

        Regex[]? masks = BuildMask(mask);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false
        };

        FileSystemInfo[] items;
        try
        {
            items = dir.EnumerateFileSystemInfos("*", options).ToArray();
        }
        catch
        {
            return result;
        }

        foreach (var info in items)
        {
            try
            {
                FileAttributes attributes = info.Attributes;
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                bool hidden = (attributes & FileAttributes.Hidden) != 0;
                bool system = (attributes & FileAttributes.System) != 0;

                if (!showHidden && (hidden || system)) continue;
                if (!isDirectory && masks is { Length: > 0 } && !Matches(info.Name, masks)) continue;

                long size = 0;
                if (!isDirectory && info is FileInfo fileInfo)
                {
                    size = fileInfo.Length;
                }

                result.Add(new FileEntry
                {
                    Name = info.Name,
                    FullPath = info.FullName,
                    IsDirectory = isDirectory,
                    Size = size,
                    Modified = info.LastWriteTime,
                    AttributesText = Formatting.FormatAttributes(attributes, isDirectory),
                    IsHidden = hidden,
                    IsSystem = system,
                    IsReadOnly = (attributes & FileAttributes.ReadOnly) != 0,
                    IsLink = (attributes & FileAttributes.ReparsePoint) != 0,
                    Extension = isDirectory ? string.Empty : info.Extension
                });
            }
            catch
            {
                // недоступные элементы просто пропускаем
            }
        }

        return result;
    }

    private static bool Matches(string name, Regex[] masks)
    {
        foreach (var regex in masks)
        {
            if (regex.IsMatch(name)) return true;
        }

        return false;
    }

    public static void Sort(List<FileEntry> entries, SortColumn column, bool descending)
    {
        Comparison<FileEntry> comparison = (a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;

            int result = column switch
            {
                SortColumn.Size => a.Size.CompareTo(b.Size),
                SortColumn.Modified => a.Modified.CompareTo(b.Modified),
                SortColumn.Attributes => string.Compare(a.AttributesText, b.AttributesText, StringComparison.OrdinalIgnoreCase),
                _ => NaturalComparer.Instance.Compare(a.Name, b.Name)
            };

            if (result == 0) result = NaturalComparer.Instance.Compare(a.Name, b.Name);
            return descending ? -result : result;
        };

        entries.Sort(comparison);
    }

    public sealed record DriveItem(string RootPath, string Display, bool IsPortable = false, string ShellPath = "");

    public static List<DriveItem> GetDrives()
    {
        var list = new List<DriveItem>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch
        {
            return list;
        }

        foreach (var drive in drives)
        {
            try
            {
                string root = drive.RootDirectory.FullName;
                if (!drive.IsReady)
                {
                    list.Add(new DriveItem(root, F("{0} (не готов)", drive.Name)));
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.DriveFormat : drive.VolumeLabel;
                list.Add(new DriveItem(root, $"{drive.Name} {label} · {Formatting.FormatSize(drive.AvailableFreeSpace)}"));
            }
            catch
            {
                // игнорируем недоступный диск
            }
        }

        // портативные устройства (MTP): телефоны, камеры, Nintendo Switch и т. п.
        foreach (var device in PortableDevices.GetDevices())
        {
            list.Add(new DriveItem(
                device.ShellPath,
                F("{0} — портативное устройство", device.Name),
                IsPortable: true,
                ShellPath: device.ShellPath));
        }

        return list;
    }

    public static string GetFreeSpaceText(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Normalize(path));
            if (string.IsNullOrEmpty(root)) return string.Empty;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return string.Empty;
            return F("Свободно {0} из {1}", Formatting.FormatSize(drive.AvailableFreeSpace), Formatting.FormatSize(drive.TotalSize));
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Только объём свободного места: «41,6 ГБ».</summary>
    public static string GetFreeSpaceShort(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Normalize(path));
            if (string.IsNullOrEmpty(root)) return string.Empty;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return string.Empty;
            return Formatting.FormatSize(drive.AvailableFreeSpace);
        }
        catch
        {
            return string.Empty;
        }
    }
}
