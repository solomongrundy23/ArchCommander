using FluentFTP;
using ArchCommander.Models;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

public sealed class FtpConnectionSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 21;
    public string User { get; set; } = "anonymous";
    public string Password { get; set; } = string.Empty;
    public bool Passive { get; set; } = true;
    public bool UseTls { get; set; }
}

public sealed record FtpEntry(string Name, string FullPath, bool IsDirectory, long Size, DateTime Modified)
{
    public string SizeText => IsDirectory ? Localization.T("<ПАПКА>") : Formatting.FormatSize(Size);
    public string DateText => Modified == default ? string.Empty : Modified.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string Glyph => IsDirectory ? "\uE8B7" : "\uE8A5";
    public override string ToString() => Name;
}

/// <summary>Простой асинхронный FTP/FTPS-клиент на базе FluentFTP.</summary>
public sealed class FtpService : IAsyncDisposable
{
    private AsyncFtpClient? _client;

    public string CurrentPath { get; private set; } = "/";
    public bool IsConnected => _client?.IsConnected == true;

    public async Task ConnectAsync(FtpConnectionSettings settings, CancellationToken cancellationToken)
    {
        await DisconnectAsync();

        var client = new AsyncFtpClient(
            settings.Host.Trim(),
            string.IsNullOrWhiteSpace(settings.User) ? "anonymous" : settings.User.Trim(),
            settings.Password,
            settings.Port <= 0 ? 21 : settings.Port);

        client.Config.EncryptionMode = settings.UseTls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None;
        client.Config.ValidateAnyCertificate = settings.UseTls;
        client.Config.DataConnectionType = settings.Passive
            ? FtpDataConnectionType.AutoPassive
            : FtpDataConnectionType.AutoActive;
        client.Config.ConnectTimeout = 15000;
        client.Config.ReadTimeout = 30000;
        client.Config.DataConnectionConnectTimeout = 15000;
        client.Config.DataConnectionReadTimeout = 30000;

        await client.Connect(cancellationToken);
        _client = client;
        CurrentPath = "/";
    }

    public async Task DisconnectAsync()
    {
        var client = _client;
        _client = null;
        if (client is null) return;

        try
        {
            if (client.IsConnected) await client.Disconnect();
        }
        catch
        {
            // соединение уже закрыто
        }

        client.Dispose();
    }

    public async Task<IReadOnlyList<FtpEntry>> ListAsync(string path, CancellationToken cancellationToken)
    {
        var client = Require();
        string target = NormalizePath(path);

        FtpListItem[] items = await client.GetListing(target, cancellationToken);
        var result = new List<FtpEntry>(items.Length);

        foreach (var item in items)
        {
            bool isDirectory = item.Type == FtpObjectType.Directory;

            result.Add(new FtpEntry(
                item.Name,
                string.IsNullOrEmpty(item.FullName) ? Combine(target, item.Name) : item.FullName,
                isDirectory,
                item.Size,
                item.Modified));
        }

        CurrentPath = target;
        return result;
    }

    public async Task DownloadAsync(string remotePath, string localPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var client = Require();
        string? directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        IProgress<FtpProgress>? ftpProgress = progress is null
            ? null
            : new Progress<FtpProgress>(p => progress.Report(Math.Clamp(p.Progress, 0, 100)));

        await client.DownloadFile(localPath, remotePath, FtpLocalExists.Overwrite, FtpVerify.None, ftpProgress, cancellationToken);
    }

    public async Task UploadAsync(string localPath, string remotePath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var client = Require();

        IProgress<FtpProgress>? ftpProgress = progress is null
            ? null
            : new Progress<FtpProgress>(p => progress.Report(Math.Clamp(p.Progress, 0, 100)));

        await client.UploadFile(localPath, remotePath, FtpRemoteExists.Overwrite, false, FtpVerify.None, ftpProgress, cancellationToken);
    }

    public async Task DeleteAsync(FtpEntry entry, CancellationToken cancellationToken)
    {
        var client = Require();

        if (entry.IsDirectory)
        {
            await client.DeleteDirectory(entry.FullPath, cancellationToken);
        }
        else
        {
            await client.DeleteFile(entry.FullPath, cancellationToken);
        }
    }

    public async Task CreateDirectoryAsync(string name, CancellationToken cancellationToken)
    {
        var client = Require();
        await client.CreateDirectory(Combine(CurrentPath, name), cancellationToken);
    }

    public async Task RenameAsync(FtpEntry entry, string newName, CancellationToken cancellationToken)
    {
        var client = Require();
        await client.Rename(entry.FullPath, Combine(CurrentPath, newName), cancellationToken);
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        var client = Require();
        return await client.FileExists(path, cancellationToken) || await client.DirectoryExists(path, cancellationToken);
    }

    public async Task<string> GetParentAsync()
    {
        await Task.CompletedTask;

        string path = CurrentPath.TrimEnd('/');
        if (path.Length == 0) return "/";

        int index = path.LastIndexOf('/');
        return index <= 0 ? "/" : path[..index];
    }

    public static string Combine(string path, string name)
    {
        string basePath = path.TrimEnd('/');
        return string.IsNullOrEmpty(basePath) ? "/" + name : $"{basePath}/{name}";
    }

    public static string NormalizePath(string path)
    {
        string value = (path ?? "/").Replace('\\', '/').Trim();
        if (!value.StartsWith('/')) value = "/" + value;
        while (value.Contains("//", StringComparison.Ordinal)) value = value.Replace("//", "/", StringComparison.Ordinal);
        if (value.Length > 1) value = value.TrimEnd('/');
        return value.Length == 0 ? "/" : value;
    }

    private AsyncFtpClient Require() =>
        _client ?? throw new InvalidOperationException(Localization.T("Нет подключения к FTP-серверу."));

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
