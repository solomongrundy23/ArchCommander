using System.Text;
using ArchCommander.Models;
using SharpCompress.Archives;
using SharpCompress.Readers;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

/// <summary>
/// Просмотр архивов «как папок» и извлечение файлов из них.
/// Поддерживаются zip, rar, 7z, tar, gz, bz2, xz (через SharpCompress).
/// </summary>
public static class ArchiveService
{
    private static readonly string[] Extensions =
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".tbz", ".xz", ".txz", ".cab"
    };

    public static bool IsArchiveFile(string path) =>
        File.Exists(path) && Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// Разбирает путь вида «C:\dir\file.zip\sub» на файл архива и внутренний путь.
    /// </summary>
    public static bool TrySplit(string path, out string archiveFile, out string innerPath)
    {
        archiveFile = string.Empty;
        innerPath = string.Empty;

        if (string.IsNullOrWhiteSpace(path)) return false;

        string? current = path.TrimEnd('\\', '/');
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(current) && Extensions.Contains(Path.GetExtension(current).ToLowerInvariant()))
            {
                archiveFile = current;
                string rest = path.Length > current.Length ? path[current.Length..] : string.Empty;
                innerPath = NormalizeInner(rest);
                return true;
            }

            string? parent = Path.GetDirectoryName(current);
            if (parent is null || parent == current) break;
            current = parent;
        }

        return false;
    }

    public static string BuildPath(string archiveFile, string innerPath) =>
        string.IsNullOrEmpty(innerPath) ? archiveFile : $"{archiveFile}\\{innerPath.Replace('/', '\\')}";

    public static string NormalizeInner(string path) =>
        (path ?? string.Empty).Replace('\\', '/').Trim('/');

    private static string NormalizeKey(string? rawKey)
    {
        string key = (rawKey ?? string.Empty).Replace('\\', '/').TrimStart('/');

        while (key.StartsWith("./", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        return key;
    }

    /// <summary>Содержимое каталога внутри архива (папки + файлы).</summary>
    public static List<FileEntry> Enumerate(string archiveFile, string innerPath)
    {
        string prefix = NormalizeInner(innerPath);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<FileEntry>();

        using var archive = ArchiveFactory.OpenArchive(archiveFile, new ReaderOptions());

        foreach (var entry in archive.Entries)
        {
            string key = NormalizeKey(entry.Key);
            if (key.Length == 0 || key == ".") continue;

            if (prefix.Length > 0)
            {
                if (!key.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) continue;
                key = key[(prefix.Length + 1)..];
            }

            if (key.Length == 0) continue;

            int slash = key.IndexOf('/');
            if (slash > 0)
            {
                directories.Add(key[..slash]);
                continue;
            }

            if (entry.IsDirectory) continue;
            if (key.EndsWith('/')) continue;

            files.Add(new FileEntry
            {
                Name = key,
                FullPath = BuildPath(archiveFile, Combine(prefix, key)),
                IsDirectory = false,
                Size = entry.Size,
                Modified = entry.LastModifiedTime?.ToLocalTime() ?? default,
                AttributesText = "A",
                Extension = Path.GetExtension(key)
            });
        }

        var result = new List<FileEntry>(directories.Count + files.Count);

        foreach (string directory in directories.OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
        {
            result.Add(new FileEntry
            {
                Name = directory,
                FullPath = BuildPath(archiveFile, Combine(prefix, directory)),
                IsDirectory = true,
                AttributesText = "D"
            });
        }

        result.AddRange(files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>Читает файл из архива в память (для просмотрщика и свойств).</summary>
    public static byte[] ReadEntry(string archiveFile, string innerPath)
    {
        string key = NormalizeInner(innerPath);

        using var archive = ArchiveFactory.OpenArchive(archiveFile, new ReaderOptions());

        foreach (var entry in archive.Entries)
        {
            string entryKey = (entry.Key ?? string.Empty).Replace('\\', '/').TrimStart('/');
            if (entry.IsDirectory) continue;
            if (!string.Equals(entryKey, key, StringComparison.OrdinalIgnoreCase)) continue;

            using var stream = entry.OpenEntryStream();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        throw new FileNotFoundException(F("В архиве нет файла «{0}».", innerPath));
    }

    /// <summary>Извлекает выбранные элементы (и папки рекурсивно) в каталог назначения.</summary>
    public static async Task<OperationResult> ExtractAsync(
        string archiveFile,
        IReadOnlyList<string> innerPaths,
        string targetDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken,
        PauseTokenSource? pause = null)
    {
        var result = new OperationResult();
        string target = Path.GetFullPath(targetDirectory);

        var keys = innerPaths
            .Select(NormalizeInner)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (keys.Count == 0) return result;

        // первый проход: суммарный размер
        long totalBytes = 0;
        int totalItems = 0;

        await Task.Run(() =>
        {
            using var archive = ArchiveFactory.OpenArchive(archiveFile, new ReaderOptions());
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string key = NormalizeKey(entry.Key);
                if (key.Length == 0 || entry.IsDirectory) continue;
                if (!Matches(key, keys)) continue;

                totalBytes += entry.Size;
                totalItems++;
            }
        }, cancellationToken).ConfigureAwait(false);

        // второй проход: запись на диск
        long doneBytes = 0;
        int doneItems = 0;

        await Task.Run(() =>
        {
            using var archive = ArchiveFactory.OpenArchive(archiveFile, new ReaderOptions());

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pause is not null) pause.WaitIfPausedAsync(cancellationToken).GetAwaiter().GetResult();

                string key = NormalizeKey(entry.Key);
                if (key.Length == 0) continue;

                if (entry.IsDirectory)
                {
                    if (!Matches(key, keys)) continue;

                    string? directory = SafeJoin(target, key);
                    if (directory is not null)
                    {
                        try { Directory.CreateDirectory(directory); } catch { }
                    }

                    continue;
                }

                if (!Matches(key, keys)) continue;

                string? destination = SafeJoin(target, key);
                if (destination is null) continue;

                try
                {
                    string? parent = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    using (var input = entry.OpenEntryStream())
                    using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                    {
                        byte[] buffer = new byte[1024 * 1024];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);

                            doneBytes += read;
                            progress?.Report(new OperationProgress(
                                Path.GetFileName(destination), doneBytes, totalBytes, doneItems, totalItems));
                        }
                    }

                    try
                    {
                        if (entry.LastModifiedTime is { } modified)
                        {
                            File.SetLastWriteTime(destination, modified.ToLocalTime());
                        }
                    }
                    catch { }

                    doneItems++;
                    progress?.Report(new OperationProgress(
                        Path.GetFileName(destination), doneBytes, totalBytes, doneItems, totalItems));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{key}: {ex.Message}");
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        result.ItemsDone = doneItems;
        result.Summary = F("Извлечено объектов: {0} из {1}", doneItems, totalItems);
        return result;
    }

    private static bool Matches(string key, IReadOnlyList<string> keys)
    {
        foreach (string wanted in keys)
        {
            if (string.Equals(key, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            if (key.StartsWith(wanted + "/", StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static string? SafeJoin(string targetRoot, string key)
    {
        string relative = key.Replace('/', Path.DirectorySeparatorChar);
        string combined = Path.GetFullPath(Path.Combine(targetRoot, relative));

        return combined.StartsWith(targetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || string.Equals(combined, targetRoot, StringComparison.OrdinalIgnoreCase)
            ? combined
            : null;
    }

    private static string Combine(string prefix, string name) =>
        string.IsNullOrEmpty(prefix) ? name : $"{prefix}/{name}";

    public static string EncodeText(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
}
