using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProperAppUpdater.Services;

public sealed record LockingProcessInfo(
    int ProcessId,
    string ProcessName,
    string AppName,
    bool IsCriticalSystemProcess);

/// <summary>
/// Queries the Windows Restart Manager API (rstrtmgr.dll) to identify which live
/// processes currently hold open handles on a file (or files inside a directory).
/// Marks critical OS processes so the UI never offers to terminate Windows core hosts.
/// </summary>
public static class FileLockInspector
{
    private const int ErrorMoreData = 234;
    private const uint RmCriticalAppType = 1000;
    private const int MaxFilesToProbePerDirectory = 64;

    private static readonly HashSet<string> ProtectedSystemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Idle",
        "Registry",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "explorer",
        "SearchIndexer",
        "MsMpEng",
        "SecurityHealthService",
        "audiodg",
        "fontdrvhost",
        "sihost",
        "RuntimeBroker"
    };

    public static IReadOnlyList<LockingProcessInfo> FindLockingProcesses(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return Array.Empty<LockingProcessInfo>();
        }

        var filesToInspect = CollectFilesToProbe(targetPath);
        if (filesToInspect.Count == 0)
        {
            return Array.Empty<LockingProcessInfo>();
        }

        return QueryRestartManager(filesToInspect);
    }

    public static bool IsCriticalOrSelfProcess(int processId, string processName, uint applicationType = 0)
    {
        if (processId <= 4 || processId == Environment.ProcessId)
        {
            return true;
        }

        if (applicationType == RmCriticalAppType)
        {
            return true;
        }

        var stem = Path.GetFileNameWithoutExtension(processName ?? string.Empty);
        return string.IsNullOrWhiteSpace(stem) || ProtectedSystemProcessNames.Contains(stem);
    }

    public static IReadOnlyList<Process> ResolveClosableProcesses(IReadOnlyList<LockingProcessInfo> locks)
    {
        var list = new List<Process>();
        var seen = new HashSet<int>();

        foreach (var info in locks)
        {
            if (info.IsCriticalSystemProcess ||
                info.ProcessId == Environment.ProcessId ||
                !seen.Add(info.ProcessId))
            {
                continue;
            }

            try
            {
                var process = Process.GetProcessById(info.ProcessId);
                if (process.HasExited || IsCriticalOrSelfProcess(process.Id, process.ProcessName))
                {
                    process.Dispose();
                    continue;
                }

                list.Add(process);
            }
            catch
            {
                // Process already exited or access denied.
            }
        }

        return list;
    }

    private static IReadOnlyList<string> CollectFilesToProbe(string targetPath)
    {
        try
        {
            var full = Path.GetFullPath(targetPath);
            if (File.Exists(full))
            {
                return new[] { full };
            }

            if (Directory.Exists(full))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                return Directory.EnumerateFiles(full, "*", options)
                    .Take(MaxFilesToProbePerDirectory)
                    .ToList();
            }
        }
        catch
        {
        }

        return Array.Empty<string>();
    }

    private static IReadOnlyList<LockingProcessInfo> QueryRestartManager(IReadOnlyList<string> filePaths)
    {
        var sessionKey = Guid.NewGuid().ToString("N");
        var startResult = RmStartSession(out var sessionHandle, 0, sessionKey);
        if (startResult != 0)
        {
            return Array.Empty<LockingProcessInfo>();
        }

        try
        {
            var resources = filePaths.ToArray();
            var registerResult = RmRegisterResources(
                sessionHandle,
                (uint)resources.Length,
                resources,
                0,
                IntPtr.Zero,
                0,
                null);
            if (registerResult != 0)
            {
                return Array.Empty<LockingProcessInfo>();
            }

            uint needed = 0;
            uint count = 0;
            uint rebootReasons = 0;
            var listResult = RmGetList(sessionHandle, out needed, ref count, null, ref rebootReasons);
            if (listResult == 0 || needed == 0)
            {
                return Array.Empty<LockingProcessInfo>();
            }

            if (listResult != ErrorMoreData)
            {
                return Array.Empty<LockingProcessInfo>();
            }

            var processInfos = new RmProcessInfo[needed];
            count = needed;
            listResult = RmGetList(sessionHandle, out needed, ref count, processInfos, ref rebootReasons);
            if (listResult != 0)
            {
                return Array.Empty<LockingProcessInfo>();
            }

            var results = new List<LockingProcessInfo>();
            var seenPids = new HashSet<int>();
            for (var index = 0; index < count; index++)
            {
                var info = processInfos[index];
                var pid = info.Process.ProcessId;
                if (pid == Environment.ProcessId || !seenPids.Add(pid))
                {
                    continue;
                }

                var procName = TryGetProcessName(pid);
                var appName = !string.IsNullOrWhiteSpace(info.AppName) ? info.AppName.Trim() : procName;
                var critical = IsCriticalOrSelfProcess(pid, procName, info.ApplicationType);
                results.Add(new LockingProcessInfo(pid, procName, appName, critical));
            }

            return results;
        }
        catch
        {
            return Array.Empty<LockingProcessInfo>();
        }
        finally
        {
            _ = RmEndSession(sessionHandle);
        }
    }

    private static string TryGetProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch
        {
            return $"PID {processId}";
        }
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[]? rgsFileNames,
        uint nApplications,
        IntPtr rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RmProcessInfo[]? rgAffectedApps,
        ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string AppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ServiceShortName;

        public uint ApplicationType;
        public uint AppStatus;
        public uint TsSessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool Restartable;
    }
}
