using System.Runtime.InteropServices;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

/// <summary>
/// Подключение к SMB-ресурсам (сетевые папки Windows) с логином и паролем.
/// Используется WNetAddConnection2 из mpr.dll — тот же механизм, что у Проводника.
/// </summary>
public static class NetworkShares
{
    private const int RESOURCETYPE_DISK = 0x00000001;
    private const uint CONNECT_TEMPORARY = 0x00000004;
    private const uint CONNECT_UPDATE_PROFILE = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NETRESOURCE
    {
        public uint dwScope;
        public uint dwType;
        public uint dwDisplayType;
        public uint dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NETRESOURCE netResource, string? password, string? username, uint flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string name, uint flags, bool force);

    public sealed record Result(bool Success, string Message);

    /// <summary>Подключается к \\server\share. Пустые логин/пароль — текущие учётные данные Windows.</summary>
    public static Result Connect(string uncPath, string? userName, string? password, bool persistent = false)
    {
        string path = NormalizeUnc(uncPath);
        if (string.IsNullOrEmpty(path)) return new Result(false, T("Укажите путь вида \\\\сервер\\ресурс"));

        var resource = new NETRESOURCE
        {
            dwType = RESOURCETYPE_DISK,
            lpRemoteName = path,
            lpLocalName = null,
            lpProvider = null
        };

        try
        {
            int code = WNetAddConnection2(
                ref resource,
                string.IsNullOrWhiteSpace(password) ? null : password,
                string.IsNullOrWhiteSpace(userName) ? null : userName,
                persistent ? CONNECT_UPDATE_PROFILE : CONNECT_TEMPORARY);

            return code == 0
                ? new Result(true, F("Подключено: {0}", path))
                : new Result(false, Describe(code));
        }
        catch (Exception ex)
        {
            return new Result(false, ex.Message);
        }
    }

    public static Result Disconnect(string uncPath)
    {
        string path = NormalizeUnc(uncPath);
        if (string.IsNullOrEmpty(path)) return new Result(false, T("Не указан путь"));

        try
        {
            int code = WNetCancelConnection2(path, 0, true);
            return code == 0 ? new Result(true, F("Отключено: {0}", path)) : new Result(false, Describe(code));
        }
        catch (Exception ex)
        {
            return new Result(false, ex.Message);
        }
    }

    private static string NormalizeUnc(string path)
    {
        string value = (path ?? string.Empty).Trim().TrimEnd('\\');
        if (value.StartsWith(@"\\", StringComparison.Ordinal)) return value;
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) return value;
        return value.Length > 0 ? @"\\" + value.TrimStart('\\') : string.Empty;
    }

    private static string Describe(int code) => code switch
    {
        5 => T("Доступ запрещён (проверьте права и учётные данные)."),
        53 => T("Сервер не найден (проверьте имя или доступность сети)."),
        67 => T("Сетевой ресурс не найден (проверьте имя папки)."),
        86 => T("Неверный пароль."),
        1326 => T("Неверное имя пользователя или пароль."),
        1219 => T("Для этого сервера уже используются другие учётные данные — отключитесь и подключитесь заново."),
        1203 => T("Нет доступного сетевого провайдера."),
        1222 => T("Сеть недоступна."),
        _ => F("Не удалось подключиться (код {0}).", code)
    };
}
