using System.Globalization;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Models;

public static class Formatting
{
    private static string Unit(int index) => index switch
    {
        0 => T("Б"),
        1 => T("КБ"),
        2 => T("МБ"),
        3 => T("ГБ"),
        4 => T("ТБ"),
        _ => T("ПБ")
    };

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "-";
        if (bytes < 1024) return $"{bytes} {Unit(0)}";

        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < 5)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString("0.#", CultureInfo.CurrentCulture) + " " + Unit(unit);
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
        string formOne = T(one);
        string formMany = T(many);

        // В русском — три формы (1 / 2–4 / 5+), в остальных языках — одна/множественная.
        if (CurrentLanguage != "ru")
        {
            return $"{count} {(count == 1 ? formOne : formMany)}";
        }

        string formFew = T(few);
        int mod10 = count % 10;
        int mod100 = count % 100;
        if (mod10 == 1 && mod100 != 11) return $"{count} {formOne}";
        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return $"{count} {formFew}";
        return $"{count} {formMany}";
    }
}
