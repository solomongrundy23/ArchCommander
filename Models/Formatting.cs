using System.Globalization;

namespace ArchCommander.Models;

public static class Formatting
{
    private static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return $"{bytes} Б";

        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString("0.#", CultureInfo.CurrentCulture) + " " + Units[unit];
    }

    public static string FormatAttributes(FileAttributes attributes, bool isDirectory)
    {
        Span<char> buffer = stackalloc char[6];
        int i = 0;
        if (isDirectory) buffer[i++] = 'D';
        if ((attributes & FileAttributes.ReadOnly) != 0) buffer[i++] = 'R';
        if ((attributes & FileAttributes.Hidden) != 0) buffer[i++] = 'H';
        if ((attributes & FileAttributes.System) != 0) buffer[i++] = 'S';
        if ((attributes & FileAttributes.Archive) != 0) buffer[i++] = 'A';
        if ((attributes & FileAttributes.ReparsePoint) != 0) buffer[i++] = 'L';
        return new string(buffer[..i]);
    }

    public static string FormatCount(int count, string one, string few, string many)
    {
        int mod10 = count % 10;
        int mod100 = count % 100;
        if (mod10 == 1 && mod100 != 11) return $"{count} {one}";
        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return $"{count} {few}";
        return $"{count} {many}";
    }
}
