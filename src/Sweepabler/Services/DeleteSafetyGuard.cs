namespace ProperAppUpdater.Services;

/// <summary>
/// Enforces hard safety boundaries for Delete deck file scanning and file deletion.
/// Blocks OS/program directories, system root files, Sweepable'r's own executable,
/// out-of-root paths, directories, and reparse points (junctions/symbolic links).
/// </summary>
public static class DeleteSafetyGuard
{
    private static readonly HashSet<string> ProtectedDriveRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "$Recycle.Bin",
        "System Volume Information",
        "Recovery",
        "Boot",
        "PerfLogs",
        "MSOCache"
    };

    private static readonly HashSet<string> ProtectedDriveRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "hiberfil.sys",
        "pagefile.sys",
        "swapfile.sys",
        "bootmgr",
        "BOOTNXT",
        "DumpStack.log.tmp",
        "ntldr"
    };

    private static readonly HashSet<string> SharedVendorDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "WindowsApps",
        "System32",
        "SysWOW64",
        "Common Files",
        "Microsoft",
        "Google",
        "Adobe",
        "Apple",
        "Apple Computer",
        "Intel",
        "AMD",
        "NVIDIA",
        "NVIDIA Corporation",
        "Mozilla",
        "Valve",
        "Steam",
        "SteamLibrary",
        "Epic Games",
        "JetBrains",
        "Python",
        "Java",
        "Oracle",
        "Programs",
        "Packages",
        "Temp",
        "Cache",
        "Roaming",
        "Local",
        "LocalLow",
        "Desktop",
        "Documents",
        "Downloads",
        "Pictures",
        "Videos",
        "Music",
        "Users",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Start Menu",
        "Startup"
    };

    public static bool IsProtectedSystemPath(string path, string? selfExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return true;
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return true;
        }

        // Never allow deleting a drive root itself.
        var trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullPath, trimmedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Block Sweepable'r's own running executable.
        var selfPath = string.IsNullOrWhiteSpace(selfExecutablePath)
            ? Environment.ProcessPath
            : selfExecutablePath;
        if (!string.IsNullOrWhiteSpace(selfPath))
        {
            try
            {
                var fullSelf = Path.GetFullPath(selfPath);
                if (string.Equals(fullPath, fullSelf, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        // Check special OS/program folders.
        foreach (var protectedDir in GetProtectedDirectories())
        {
            if (IsSameOrInside(fullPath, protectedDir))
            {
                return true;
            }
        }

        // Check drive-root system directories and files on any volume (e.g. D:\$Recycle.Bin).
        var relativeToDrive = fullPath.Length > root.Length ? fullPath[root.Length..] : string.Empty;
        if (string.IsNullOrWhiteSpace(relativeToDrive))
        {
            return true;
        }

        var firstSeparator = relativeToDrive.IndexOf(Path.DirectorySeparatorChar);
        var topSegment = firstSeparator >= 0 ? relativeToDrive[..firstSeparator] : relativeToDrive;
        if (ProtectedDriveRootFolders.Contains(topSegment))
        {
            return true;
        }

        if (firstSeparator < 0 && ProtectedDriveRootFiles.Contains(topSegment))
        {
            return true;
        }

        return false;
    }

    public static bool IsProtectedDirectoryForScan(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return true;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return true;
        }

        // A drive root is allowed as a custom scan root (subfolders like Windows/Program Files are skipped below).
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(root) &&
            string.Equals(fullPath, root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsProtectedSystemPath(fullPath);
    }

    public static string ValidateFileForDeletion(
        string filePath,
        string approvedRoot,
        string? selfExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(approvedRoot))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        if (!Path.IsPathFullyQualified(filePath) || !Path.IsPathFullyQualified(approvedRoot))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        var fullRoot = Path.GetFullPath(approvedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullFile = Path.GetFullPath(filePath);

        if (!fullFile.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedOutsideRoot"));
        }

        if (IsProtectedSystemPath(fullFile, selfExecutablePath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        if (Directory.Exists(fullFile))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedNotFile"));
        }

        if (!File.Exists(fullFile))
        {
            throw new FileNotFoundException(LocalizationService.Current.Get("DeleteFileMissing"), fullFile);
        }

        // Never delete a symbolic link or reparse point file.
        if ((File.GetAttributes(fullFile) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedReparsePoint"));
        }

        // Reject if the approved root itself is a junction or symbolic link.
        var rootInfo = new DirectoryInfo(fullRoot);
        if (rootInfo.Exists && rootInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedReparsePoint"));
        }

        // Walk every intermediate directory strictly inside approvedRoot and reject any reparse point.
        var current = Path.GetDirectoryName(fullFile);
        while (!string.IsNullOrEmpty(current) &&
               current.Length > fullRoot.Length &&
               current.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedReparsePoint"));
            }

            current = Path.GetDirectoryName(current);
        }

        return fullFile;
    }

    public static bool IsSharedVendorDirectoryName(string folderName)
    {
        return string.IsNullOrWhiteSpace(folderName) ||
               SharedVendorDirectoryNames.Contains(folderName.Trim());
    }

    /// <summary>
    /// Validates that a directory is a dedicated application folder (such as an app's own
    /// InstallLocation or AppData subfolder) and NEVER a drive root, user profile root,
    /// Windows/OS folder, shared vendor umbrella folder, reparse point, or Sweepable'r's own path.
    /// </summary>
    public static string ValidateDedicatedAppDirectory(
        string directoryPath,
        string? selfExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathFullyQualified(directoryPath))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(fullDir);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        // Must be at least 2 segments below the drive root (e.g. C:\Games\MyGame or C:\Program Files\MyApp).
        var relativeToDrive = fullDir.Length > root.Length ? fullDir[root.Length..] : string.Empty;
        var segments = relativeToDrive.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        // Never touch Windows, System, $Recycle.Bin, Recovery, Boot, or Microsoft AppData.
        var topSegment = segments[0];
        if (topSegment.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
            topSegment.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
            topSegment.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
            topSegment.Equals("Recovery", StringComparison.OrdinalIgnoreCase) ||
            topSegment.Equals("Boot", StringComparison.OrdinalIgnoreCase) ||
            topSegment.Equals("PerfLogs", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir) && IsSameOrInside(fullDir, windowsDir))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        // Reject well-known system/user root containers and Sweepable'r's own data/install folders.
        foreach (var forbidden in GetForbiddenDedicatedDirectories())
        {
            if (string.Equals(fullDir, forbidden, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
            }
        }

        // Reject Microsoft AppData stores and Sweepable'r's own data root.
        foreach (var protectedSubtree in new[]
        {
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft"),
            AppPaths.DataRoot
        })
        {
            if (!string.IsNullOrWhiteSpace(protectedSubtree) && IsSameOrInside(fullDir, protectedSubtree))
            {
                throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
            }
        }

        // Leaf folder name must not be a shared vendor umbrella or generic root name.
        var leaf = Path.GetFileName(fullDir);
        if (IsSharedVendorDirectoryName(leaf))
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
        }

        // Never delete a folder containing Sweepable'r's own running executable.
        var selfPath = string.IsNullOrWhiteSpace(selfExecutablePath)
            ? Environment.ProcessPath
            : selfExecutablePath;
        if (!string.IsNullOrWhiteSpace(selfPath))
        {
            try
            {
                var fullSelf = Path.GetFullPath(selfPath);
                if (string.Equals(fullSelf, fullDir, StringComparison.OrdinalIgnoreCase) ||
                    fullSelf.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedProtected"));
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch
            {
            }
        }

        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException(LocalizationService.Current.Get("DeleteFileMissing"));
        }

        var dirInfo = new DirectoryInfo(fullDir);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0 || dirInfo.LinkTarget is not null)
        {
            throw new InvalidOperationException(LocalizationService.Current.Get("DeleteBlockedReparsePoint"));
        }

        return fullDir;
    }

    private static IEnumerable<string> GetForbiddenDedicatedDirectories()
    {
        var raw = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Path.GetTempPath(),
            AppContext.BaseDirectory
        };

        foreach (var path in raw)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string normalized;
            try
            {
                normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                continue;
            }

            yield return normalized;
        }
    }

    private static IEnumerable<string> GetProtectedDirectories()
    {
        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
            CombineIfPresent(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft")
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                yield return candidate;
            }
        }
    }

    private static string CombineIfPresent(string root, string child)
    {
        return string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, child);
    }

    private static bool IsSameOrInside(string path, string directory)
    {
        string normalizedDir;
        try
        {
            normalizedDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return false;
        }

        return string.Equals(path, normalizedDir, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(normalizedDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
