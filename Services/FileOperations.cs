using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using ArchCommander.Models;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

public enum ConflictPolicy
{
    Ask,
    Overwrite,
    Skip,
    Rename
}

public enum ConflictAction
{
    Replace,
    ReplaceAll,
    Skip,
    SkipAll,
    Cancel
}

public sealed record ConflictInfo(string SourcePath, string TargetPath, bool IsDirectory);

public sealed record OperationProgress(string CurrentItem, long BytesDone, long BytesTotal, int ItemsDone, int ItemsTotal)
{
    public double Percent => BytesTotal > 0
        ? Math.Min(100, BytesDone * 100.0 / BytesTotal)
        : ItemsTotal > 0 ? Math.Min(100, ItemsDone * 100.0 / ItemsTotal) : 0;
}

public sealed class OperationResult
{
    public List<string> Errors { get; } = new();
    public bool Cancelled { get; set; }
    public int ItemsDone { get; set; }
    public string? Summary { get; set; }
}

public static class FileOperations
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_NOCONFIRMMKDIR = 0x0200;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private sealed record PlanItem(string Source, string Destination, long Size, bool IsDirectory);

    // ---------------------------------------------------------------- copy

    public static async Task<OperationResult> CopyAsync(
        IReadOnlyList<string> sources,
        string targetDirectory,
        ConflictPolicy policy,
        IProgress<OperationProgress>? progress,
        Func<ConflictInfo, Task<ConflictAction>>? conflict,
        CancellationToken cancellationToken,
        PauseTokenSource? pause = null)
    {
        var result = new OperationResult();
        targetDirectory = FileSystemService.Normalize(targetDirectory);

        List<PlanItem> plan = await Task.Run(() => BuildCopyPlan(sources, targetDirectory), cancellationToken)
            .ConfigureAwait(false);

        long totalBytes = plan.Sum(p => p.Size);
        int totalItems = plan.Count;
        long doneBytes = 0;
        int doneItems = 0;

        bool replaceAll = policy == ConflictPolicy.Overwrite;
        bool skipAll = policy == ConflictPolicy.Skip;
        bool renameAll = policy == ConflictPolicy.Rename;

        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pause is not null) await pause.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (item.IsDirectory)
                {
                    string directory = item.Destination;
                    if (renameAll) directory = FileSystemService.GetUniquePath(directory);
                    Directory.CreateDirectory(directory);
                    doneItems++;
                    progress?.Report(new OperationProgress(item.Source, doneBytes, totalBytes, doneItems, totalItems));
                    continue;
                }

                string destination = item.Destination;
                if (renameAll && (File.Exists(destination) || Directory.Exists(destination)))
                {
                    destination = FileSystemService.GetUniquePath(destination);
                }

                if (File.Exists(destination) && !replaceAll)
                {
                    if (skipAll)
                    {
                        doneItems++;
                        doneBytes += item.Size;
                        progress?.Report(new OperationProgress(item.Source, doneBytes, totalBytes, doneItems, totalItems));
                        continue;
                    }

                    ConflictAction action = ConflictAction.Replace;
                    if (conflict is not null)
                    {
                        action = await conflict(new ConflictInfo(item.Source, destination, false)).ConfigureAwait(false);
                    }

                    switch (action)
                    {
                        case ConflictAction.Cancel:
                            throw new OperationCanceledException(cancellationToken);
                        case ConflictAction.ReplaceAll:
                            replaceAll = true;
                            break;
                        case ConflictAction.SkipAll:
                            skipAll = true;
                            doneItems++;
                            continue;
                        case ConflictAction.Skip:
                            doneItems++;
                            continue;
                    }
                }

                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                if (File.Exists(destination))
                {
                    try { File.SetAttributes(destination, FileAttributes.Normal); } catch { }
                }

                await CopyFileAsync(item.Source, destination, null, chunk =>
                {
                    doneBytes += chunk;
                    progress?.Report(new OperationProgress(item.Source, doneBytes, totalBytes, doneItems, totalItems));
                }, cancellationToken, pause).ConfigureAwait(false);

                doneItems++;
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                throw;
            }
            catch (Exception ex)
            {
                result.Errors.Add($"{item.Source}: {ex.Message}");
            }

            progress?.Report(new OperationProgress(item.Source, doneBytes, totalBytes, doneItems, totalItems));
        }

        result.ItemsDone = doneItems;
        result.Summary = F("Обработано объектов: {0} из {1}", doneItems, totalItems);
        return result;
    }

    private static List<PlanItem> BuildCopyPlan(IReadOnlyList<string> sources, string targetDirectory)
    {
        var plan = new List<PlanItem>();

        foreach (string source in sources)
        {
            bool isDirectory = Directory.Exists(source);
            bool isFile = File.Exists(source);
            if (!isDirectory && !isFile) continue;

            string name = Path.GetFileName(source.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) continue;

            string destination = Path.Combine(targetDirectory, name);

            if (FileSystemService.PathsEqual(destination, source))
            {
                destination = FileSystemService.GetUniquePath(destination);
            }

            if (isDirectory)
            {
                if (FileSystemService.IsSubPath(targetDirectory, source))
                {
                    throw new InvalidOperationException(F("Нельзя копировать каталог «{0}» внутрь самого себя.", source));
                }

                plan.Add(new PlanItem(source, destination, 0, true));
                AddDirectoryContents(source, destination, plan);
            }
            else
            {
                long size = 0;
                try { size = new FileInfo(source).Length; } catch { }
                plan.Add(new PlanItem(source, destination, size, false));
            }
        }

        return plan;
    }

    private static void AddDirectoryContents(string sourceRoot, string destinationRoot, List<PlanItem> plan)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            RecurseSubdirectories = false
        };

        var stack = new Stack<(string Source, string Destination)>();
        stack.Push((sourceRoot, destinationRoot));

        while (stack.Count > 0)
        {
            var (source, destination) = stack.Pop();

            FileSystemInfo[] items;
            try
            {
                items = new DirectoryInfo(source).EnumerateFileSystemInfos("*", options).ToArray();
            }
            catch
            {
                continue;
            }

            foreach (var info in items)
            {
                try
                {
                    FileAttributes attributes = info.Attributes;
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;

                    string itemDestination = Path.Combine(destination, info.Name);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        plan.Add(new PlanItem(info.FullName, itemDestination, 0, true));
                        stack.Push((info.FullName, itemDestination));
                    }
                    else if (info is FileInfo fileInfo)
                    {
                        plan.Add(new PlanItem(fileInfo.FullName, itemDestination, fileInfo.Length, false));
                    }
                }
                catch
                {
                    // пропускаем недоступное
                }
            }
        }
    }

    private static async Task CopyFileAsync(
        string source,
        string destination,
        IProgress<long>? ignored,
        Action<long>? onChunk,
        CancellationToken cancellationToken,
        PauseTokenSource? pause = null)
    {
        const int BufferSize = 1024 * 1024;

        var attributes = FileAttributes.Normal;
        DateTime lastWrite = DateTime.Now;
        try
        {
            attributes = File.GetAttributes(source);
            lastWrite = File.GetLastWriteTime(source);
        }
        catch { }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, BufferSize,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize,
                             FileOptions.Asynchronous))
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (pause is not null) await pause.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    onChunk?.Invoke(read);
                }
            }

            try
            {
                File.SetLastWriteTime(destination, lastWrite);
                File.SetAttributes(destination, attributes & ~FileAttributes.ReparsePoint);
            }
            catch { }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // ---------------------------------------------------------------- move

    public static async Task<OperationResult> MoveAsync(
        IReadOnlyList<string> sources,
        string targetDirectory,
        ConflictPolicy policy,
        IProgress<OperationProgress>? progress,
        Func<ConflictInfo, Task<ConflictAction>>? conflict,
        CancellationToken cancellationToken,
        PauseTokenSource? pause = null)
    {
        var result = new OperationResult();
        targetDirectory = FileSystemService.Normalize(targetDirectory);

        bool replaceAll = policy == ConflictPolicy.Overwrite;
        bool skipAll = policy == ConflictPolicy.Skip;
        bool renameAll = policy == ConflictPolicy.Rename;

        int total = sources.Count;
        int done = 0;

        foreach (string source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pause is not null) await pause.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                bool isDirectory = Directory.Exists(source);
                if (!isDirectory && !File.Exists(source)) continue;

                string name = Path.GetFileName(source.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(name)) continue;

                string destination = Path.Combine(targetDirectory, name);

                if (FileSystemService.PathsEqual(destination, source))
                {
                    result.Errors.Add(F("{0}: источник и назначение совпадают.", source));
                    continue;
                }

                if (isDirectory && FileSystemService.IsSubPath(targetDirectory, source))
                {
                    result.Errors.Add(F("{0}: нельзя переместить каталог внутрь самого себя.", source));
                    continue;
                }

                if (renameAll)
                {
                    destination = FileSystemService.GetUniquePath(destination);
                }

                bool destinationExists = isDirectory ? Directory.Exists(destination) : File.Exists(destination);
                if (destinationExists && !replaceAll)
                {
                    if (skipAll) { done++; continue; }

                    ConflictAction action = ConflictAction.Replace;
                    if (conflict is not null)
                    {
                        action = await conflict(new ConflictInfo(source, destination, isDirectory)).ConfigureAwait(false);
                    }

                    switch (action)
                    {
                        case ConflictAction.Cancel:
                            throw new OperationCanceledException(cancellationToken);
                        case ConflictAction.ReplaceAll:
                            replaceAll = true;
                            break;
                        case ConflictAction.SkipAll:
                            skipAll = true;
                            done++;
                            continue;
                        case ConflictAction.Skip:
                            done++;
                            continue;
                    }
                }

                if (destinationExists && replaceAll)
                {
                    if (isDirectory) Directory.Delete(destination, true);
                    else
                    {
                        try { File.SetAttributes(destination, FileAttributes.Normal); } catch { }
                        File.Delete(destination);
                    }
                }

                bool sameVolume = string.Equals(
                    Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);

                if (sameVolume)
                {
                    if (isDirectory) Directory.Move(source, destination);
                    else File.Move(source, destination, true);
                }
                else
                {
                    var copyResult = await CopyAsync(new[] { source }, targetDirectory, ConflictPolicy.Overwrite,
                        progress, null, cancellationToken, pause).ConfigureAwait(false);
                    result.Errors.AddRange(copyResult.Errors);

                    if (copyResult.Errors.Count == 0)
                    {
                        if (isDirectory) Directory.Delete(source, true);
                        else File.Delete(source);
                    }
                }

                done++;
                progress?.Report(new OperationProgress(source, done, total, done, total));
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                throw;
            }
            catch (Exception ex)
            {
                result.Errors.Add($"{source}: {ex.Message}");
            }
        }

        result.ItemsDone = done;
        result.Summary = F("Перемещено объектов: {0} из {1}", done, total);
        return result;
    }

    // ---------------------------------------------------------------- delete

    public static async Task<OperationResult> DeleteAsync(
        IReadOnlyList<string> paths,
        bool permanent,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken,
        PauseTokenSource? pause = null)
    {
        var result = new OperationResult();

        await Task.Run(() =>
        {
            if (!permanent)
            {
                int code = Recycle(paths);
                if (code == 0)
                {
                    result.ItemsDone = paths.Count;
                    result.Summary = F("Удалено в корзину: {0}", paths.Count);
                    return;
                }

                result.Errors.Add(F("Не удалось переместить объекты в корзину (код 0x{0:X8}). Выполнено безвозвратное удаление.", code));
            }

            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, true);
                    }
                    else if (File.Exists(path))
                    {
                        try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
                        File.Delete(path);
                    }

                    result.ItemsDone++;
                    progress?.Report(new OperationProgress(path, result.ItemsDone, paths.Count, result.ItemsDone, paths.Count));
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{path}: {ex.Message}");
                }
            }

            result.Summary = F("Удалено объектов: {0} из {1}", result.ItemsDone, paths.Count);
        }, cancellationToken).ConfigureAwait(false);

        return result;
    }

    private static int Recycle(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return 0;

        string from = string.Join('\0', paths.Select(FileSystemService.Normalize)) + "\0\0";
        var operation = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = from,
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR
        };

        int result = -1;
        var thread = new Thread(() =>
        {
            try
            {
                result = SHFileOperation(ref operation);
            }
            catch
            {
                result = -1;
            }
        })
        {
            IsBackground = true,
            Name = "RecycleBinWorker"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }
}
