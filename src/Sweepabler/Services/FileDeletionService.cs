using System.ComponentModel;
using System.Runtime.InteropServices;
using ProperAppUpdater.Models;

namespace ProperAppUpdater.Services;

public enum FileDeleteFailureKind
{
    None,
    SafetyBlocked,
    LockedByProcess,
    TooLargeForRecycleBin,
    AccessDeniedOrStubborn,
    Other
}

public sealed record FileDeleteOutcome(
    bool Succeeded,
    long FreedBytes,
    DeleteRecord Record,
    FileDeleteFailureKind FailureKind = FileDeleteFailureKind.None,
    IReadOnlyList<LockingProcessInfo>? LockingProcesses = null);

/// <summary>
/// Safely deletes user-selected files and dedicated leftover directories after enforcing
/// <see cref="DeleteSafetyGuard"/>. Defaults to Windows Recycle Bin via IFileOperation
/// (FOFX_RECYCLEONDELETE + FOF_WANTNUKEWARNING) so files that cannot fit in the Recycle Bin
/// fail cleanly instead of silently nuking bytes. Classifies lock/size/permission failures
/// using Windows Restart Manager and supports elevated Delete-on-Next-Reboot scheduling.
/// </summary>
public sealed class FileDeletionService
{
    private static readonly Guid FileOperationClsid = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid ShellItemIid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private const uint FofSilent = 0x00000004;
    private const uint FofNoConfirmation = 0x00000010;
    private const uint FofAllowUndo = 0x00000040;
    private const uint FofNoErrorUi = 0x00000400;
    private const uint FofWantNukeWarning = 0x00004000;
    private const uint FofxRecycleOnDelete = 0x00080000;
    private const uint FofxEarlyFailure = 0x00100000;
    private const uint FofxAddUndoRecord = 0x20000000;

    private const int CopyEngineRecycleSizeTooBig = unchecked((int)0x80270035);
    private const int CopyEngineRecyclePathTooLong = unchecked((int)0x80270036);
    private const int CopyEngineRecycleBinNotFound = unchecked((int)0x80270037);
    private const uint MoveFileDelayUntilReboot = 0x00000004;

    private readonly DeleteHistoryService _historyService;
    private readonly Action<string> _recycleBackend;
    private readonly Action<string> _permanentFileBackend;
    private readonly Action<string> _permanentDirectoryBackend;
    private readonly Func<string, bool> _scheduleRebootDeleteBackend;
    private readonly Func<string, IReadOnlyList<LockingProcessInfo>> _lockInspector;
    private readonly string? _selfExecutablePath;

    public FileDeletionService(
        DeleteHistoryService? historyService = null,
        Action<string>? recycleBackend = null,
        Action<string>? permanentBackend = null,
        Action<string>? permanentDirectoryBackend = null,
        Func<string, bool>? scheduleRebootDeleteBackend = null,
        Func<string, IReadOnlyList<LockingProcessInfo>>? lockInspector = null,
        string? selfExecutablePath = null)
    {
        _historyService = historyService ?? new DeleteHistoryService();
        _recycleBackend = recycleBackend ?? SendToRecycleBinSta;
        _permanentFileBackend = permanentBackend ?? DeleteRegularFilePermanent;
        _permanentDirectoryBackend = permanentDirectoryBackend ?? DeleteDirectoryTreePermanent;
        _scheduleRebootDeleteBackend = scheduleRebootDeleteBackend ?? ScheduleSinglePathOnRebootNative;
        _lockInspector = lockInspector ?? FileLockInspector.FindLockingProcesses;
        _selfExecutablePath = selfExecutablePath;
    }

    public async Task<FileDeleteOutcome> DeleteFileAsync(
        LargeFileEntry file,
        bool permanentDelete,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var method = permanentDelete ? "PermanentDelete" : "RecycleBin";
        var record = new DeleteRecord
        {
            Kind = "File",
            TargetName = file.FileName,
            TargetPath = file.FullPath,
            SizeBytes = file.SizeBytes,
            Method = method
        };

        string validatedPath;
        try
        {
            validatedPath = DeleteSafetyGuard.ValidateFileForDeletion(
                file.FullPath,
                file.RootPath,
                _selfExecutablePath);
        }
        catch (Exception safetyException)
        {
            record.Outcome = "Blocked";
            record.Error = safetyException.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, FileDeleteFailureKind.SafetyBlocked);
        }

        try
        {
            var actualSize = new FileInfo(validatedPath).Length;

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ClearReadOnlyIfRegularFile(validatedPath);
                if (permanentDelete)
                {
                    _permanentFileBackend(validatedPath);
                }
                else
                {
                    _recycleBackend(validatedPath);
                }

                DeleteSafetyGuard.TryRemoveEmptyStartMenuSubfolder(validatedPath, file.RootPath);
            }, cancellationToken);

            record.Outcome = permanentDelete ? "Deleted permanently" : "Moved to Recycle Bin";
            await _historyService.AppendAsync(record, cancellationToken);
            return new FileDeleteOutcome(true, actualSize, record, FileDeleteFailureKind.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var (kind, locks) = ClassifyFailure(validatedPath, permanentDelete, exception);
            record.Outcome = "Failed";
            record.Error = exception.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, kind, locks);
        }
    }

    public async Task<FileDeleteOutcome> DeleteDedicatedDirectoryAsync(
        string directoryPath,
        long estimatedBytes,
        bool permanentDelete,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var leafName = Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var method = permanentDelete ? "PermanentDelete" : "RecycleBin";
        var record = new DeleteRecord
        {
            Kind = "Folder",
            TargetName = string.IsNullOrWhiteSpace(leafName) ? directoryPath : leafName,
            TargetPath = directoryPath,
            SizeBytes = estimatedBytes,
            Method = method
        };

        string validatedDir;
        try
        {
            validatedDir = DeleteSafetyGuard.ValidateDedicatedAppDirectory(directoryPath, _selfExecutablePath);
        }
        catch (Exception safetyException)
        {
            record.Outcome = "Blocked";
            record.Error = safetyException.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, FileDeleteFailureKind.SafetyBlocked);
        }

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ClearReadOnlyRecursiveSafe(validatedDir, cancellationToken);
                if (permanentDelete)
                {
                    _permanentDirectoryBackend(validatedDir);
                }
                else
                {
                    _recycleBackend(validatedDir);
                }
            }, cancellationToken);

            record.Outcome = permanentDelete ? "Deleted permanently" : "Moved to Recycle Bin";
            await _historyService.AppendAsync(record, cancellationToken);
            return new FileDeleteOutcome(true, estimatedBytes, record, FileDeleteFailureKind.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var (kind, locks) = ClassifyFailure(validatedDir, permanentDelete, exception);
            record.Outcome = "Failed";
            record.Error = exception.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, kind, locks);
        }
    }

    public async Task<FileDeleteOutcome> ScheduleDeleteOnRebootAsync(
        string targetPath,
        string? approvedFileRoot,
        bool isDirectory,
        long? sizeBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var leafName = Path.GetFileName(targetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var record = new DeleteRecord
        {
            Kind = isDirectory ? "Folder" : "File",
            TargetName = string.IsNullOrWhiteSpace(leafName) ? targetPath : leafName,
            TargetPath = targetPath,
            SizeBytes = sizeBytes,
            Method = "DeleteOnReboot"
        };

        string validated;
        try
        {
            validated = isDirectory
                ? DeleteSafetyGuard.ValidateDedicatedAppDirectory(targetPath, _selfExecutablePath)
                : DeleteSafetyGuard.ValidateFileForDeletion(targetPath, approvedFileRoot ?? string.Empty, _selfExecutablePath);
        }
        catch (Exception safetyException)
        {
            record.Outcome = "Blocked";
            record.Error = safetyException.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, FileDeleteFailureKind.SafetyBlocked);
        }

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!isDirectory)
                {
                    if (!_scheduleRebootDeleteBackend(validated))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }

                    return;
                }

                // Windows processes PendingFileRenameOperations in order and can only remove
                // directories once empty: schedule regular files first, then deepest folders.
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var file in Directory.EnumerateFiles(validated, "*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    _scheduleRebootDeleteBackend(file);
                }

                foreach (var dir in Directory.EnumerateDirectories(validated, "*", options)
                             .OrderByDescending(path => path.Length))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    _scheduleRebootDeleteBackend(dir);
                }

                if (!_scheduleRebootDeleteBackend(validated))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }, cancellationToken);

            record.Outcome = "Scheduled for next restart";
            await _historyService.AppendAsync(record, cancellationToken);
            return new FileDeleteOutcome(true, 0, record, FileDeleteFailureKind.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            record.Outcome = "Failed";
            record.Error = exception.Message;
            await TryAppendHistoryAsync(record);
            return new FileDeleteOutcome(false, 0, record, FileDeleteFailureKind.Other);
        }
    }

    private (FileDeleteFailureKind Kind, IReadOnlyList<LockingProcessInfo> Locks) ClassifyFailure(
        string validatedPath,
        bool permanentDelete,
        Exception exception)
    {
        if (!permanentDelete && IsRecycleBinCapacityError(exception))
        {
            return (FileDeleteFailureKind.TooLargeForRecycleBin, Array.Empty<LockingProcessInfo>());
        }

        var locks = _lockInspector(validatedPath);
        if (locks.Count > 0)
        {
            return (FileDeleteFailureKind.LockedByProcess, locks);
        }

        if (exception is UnauthorizedAccessException or IOException or COMException)
        {
            return (FileDeleteFailureKind.AccessDeniedOrStubborn, Array.Empty<LockingProcessInfo>());
        }

        return (FileDeleteFailureKind.Other, Array.Empty<LockingProcessInfo>());
    }

    internal static bool IsRecycleBinCapacityError(Exception exception)
    {
        if (exception is RecycleBinRejectedException)
        {
            return true;
        }

        if (exception.HResult is CopyEngineRecycleSizeTooBig or CopyEngineRecyclePathTooLong or CopyEngineRecycleBinNotFound)
        {
            return true;
        }

        var message = exception.Message ?? string.Empty;
        return message.Contains("too large", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("too big", StringComparison.OrdinalIgnoreCase);
    }

    private async Task TryAppendHistoryAsync(DeleteRecord record)
    {
        try
        {
            await _historyService.AppendAsync(record, CancellationToken.None);
        }
        catch
        {
        }
    }

    private static void ClearReadOnlyIfRegularFile(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0 && (attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch
        {
        }
    }

    private static void ClearReadOnlyRecursiveSafe(string rootDirectory, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDirectory, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ClearReadOnlyIfRegularFile(file);
            }
        }
        catch
        {
        }
    }

    private static void DeleteRegularFilePermanent(string path)
    {
        ClearReadOnlyIfRegularFile(path);
        File.Delete(path);
    }

    private static void DeleteDirectoryTreePermanent(string rootDirectory)
    {
        // Delete manually without traversing junctions/reparse points.
        var stack = new Stack<string>();
        var dirsBottomUp = new List<string>();
        stack.Push(rootDirectory);

        var topOnly = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            ReturnSpecialDirectories = false,
            AttributesToSkip = 0
        };

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            {
                // Unlink a nested junction/symlink without recursing into its target.
                Directory.Delete(dir, recursive: false);
                continue;
            }

            dirsBottomUp.Add(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "*", topOnly))
            {
                ClearReadOnlyIfRegularFile(file);
                File.Delete(file);
            }

            foreach (var subDir in Directory.EnumerateDirectories(dir, "*", topOnly))
            {
                stack.Push(subDir);
            }
        }

        for (var index = dirsBottomUp.Count - 1; index >= 0; index--)
        {
            Directory.Delete(dirsBottomUp[index], recursive: false);
        }
    }

    private static bool ScheduleSinglePathOnRebootNative(string fullPath)
    {
        return MoveFileExW(fullPath, null, MoveFileDelayUntilReboot);
    }

    private static void SendToRecycleBinSta(string fullPath)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            SendToRecycleBinCore(fullPath);
            return;
        }

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                SendToRecycleBinCore(fullPath);
            }
            catch (Exception exception)
            {
                captured = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            throw captured;
        }
    }

    private static void SendToRecycleBinCore(string fullPath)
    {
        var operationType = Type.GetTypeFromCLSID(FileOperationClsid)
            ?? throw new InvalidOperationException("Windows Shell file operation service is unavailable.");

        object? rawOperation = null;
        IShellItem? shellItem = null;
        try
        {
            rawOperation = Activator.CreateInstance(operationType)
                ?? throw new InvalidOperationException("Could not initialize Windows Shell file operation.");
            var fileOperation = (IFileOperation)rawOperation;

            // FOFX_RECYCLEONDELETE + FOF_WANTNUKEWARNING + FOF_NOERRORUI ensures an item
            // too large for the Recycle Bin aborts safely instead of silently nuking it.
            var flags = FofSilent | FofNoConfirmation | FofNoErrorUi | FofAllowUndo |
                        FofWantNukeWarning | FofxRecycleOnDelete | FofxEarlyFailure | FofxAddUndoRecord;
            fileOperation.SetOperationFlags(flags);

            var hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ShellItemIid, out shellItem);
            if (hr != 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            if (shellItem is null)
            {
                throw new InvalidOperationException("Windows Shell did not return a shell item.");
            }

            fileOperation.DeleteItem(shellItem, null);
            fileOperation.PerformOperations();

            var stillExists = File.Exists(fullPath) || Directory.Exists(fullPath);
            if (fileOperation.GetAnyOperationsAborted() || stillExists)
            {
                throw new IOException(LocalizationService.Current.Get("DeleteRecycleFailed"));
            }
        }
        catch (COMException comException) when (comException.HResult is CopyEngineRecycleSizeTooBig or CopyEngineRecyclePathTooLong or CopyEngineRecycleBinNotFound)
        {
            throw new RecycleBinRejectedException(LocalizationService.Current.Get("DeleteRecycleFailed"), comException);
        }
        finally
        {
            if (shellItem is not null)
            {
                Marshal.FinalReleaseComObject(shellItem);
            }

            if (rawOperation is not null)
            {
                Marshal.FinalReleaseComObject(rawOperation);
            }
        }
    }

    internal sealed class RecycleBinRejectedException(string message, Exception? inner = null)
        : IOException(message, inner);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(
        string lpExistingFileName,
        string? lpNewFileName,
        uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise([MarshalAs(UnmanagedType.Interface)] object? pfops);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        void SetProgressDialog([MarshalAs(UnmanagedType.Interface)] object? popd);
        void SetProperties([MarshalAs(UnmanagedType.Interface)] object? pproparray);
        void SetOwnerWindow(IntPtr hwndParent);
        void ApplyPropertiesToItem(IShellItem psiItem);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.Interface)] object punkItems);
        void RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.Interface)] object? pfopsItem);
        void RenameItems([MarshalAs(UnmanagedType.Interface)] object pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.Interface)] object? pfopsItem);
        void MoveItems([MarshalAs(UnmanagedType.Interface)] object punkItems, IShellItem psiDestinationFolder);
        void CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, [MarshalAs(UnmanagedType.Interface)] object? pfopsItem);
        void CopyItems([MarshalAs(UnmanagedType.Interface)] object punkItems, IShellItem psiDestinationFolder);
        void DeleteItem(IShellItem psiItem, [MarshalAs(UnmanagedType.Interface)] object? pfopsItem);
        void DeleteItems([MarshalAs(UnmanagedType.Interface)] object punkItems);
        void NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, [MarshalAs(UnmanagedType.Interface)] object? pfopsItem);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }
}
