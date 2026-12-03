using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ProperAppUpdater.Services;

public static class AppIconService
{
    private const string FallbackIconSource = "pack://application:,,,/Süpürücü;component/Assets/supurucu-polished.png";
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeNormal = 0x00000080;

    public static string ResolveFileIconSource(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return FallbackIconSource;
            }

            var extension = Path.GetExtension(filePath);
            if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".ico", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return ResolveIconSource(filePath);
            }

            AppPaths.EnsureCreated();
            var key = string.IsNullOrWhiteSpace(extension) ? ".file" : extension.ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"ext|{key}")));
            var cachePath = Path.Combine(AppPaths.IconCacheRoot, $"ext-{hash[..16]}.png");
            SafePath.RequireInside(AppPaths.IconCacheRoot, cachePath);
            if (File.Exists(cachePath))
            {
                return cachePath;
            }

            return TryWriteShellIcon(key, cachePath, FileAttributeNormal, ShgfiIcon | ShgfiLargeIcon | ShgfiUseFileAttributes)
                ? cachePath
                : FallbackIconSource;
        }
        catch
        {
            return FallbackIconSource;
        }
    }

    public static string ResolveAppIconSource(string displayIcon, string uninstallString)
    {
        var primary = ResolveIconSource(displayIcon);
        if (!string.Equals(primary, FallbackIconSource, StringComparison.Ordinal))
        {
            return primary;
        }

        var uninstallExe = AppPathResolver.ExtractExecutablePath(uninstallString);
        if (!string.IsNullOrWhiteSpace(uninstallExe) &&
            !Path.GetFileName(uninstallExe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveIconSource(uninstallExe);
        }

        return FallbackIconSource;
    }

    public static string ResolveIconSource(string displayIcon)
    {
        try
        {
            var iconPath = AppPathResolver.ExtractExecutablePath(displayIcon);
            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            {
                return FallbackIconSource;
            }

            AppPaths.EnsureCreated();
            var cachePath = BuildCachePath(iconPath);
            SafePath.RequireInside(AppPaths.IconCacheRoot, cachePath);
            if (File.Exists(cachePath))
            {
                return cachePath;
            }

            if (!TryWriteShellIcon(iconPath, cachePath))
            {
                return FallbackIconSource;
            }

            return cachePath;
        }
        catch
        {
            return FallbackIconSource;
        }
    }

    private static string BuildCachePath(string iconPath)
    {
        var fileInfo = new FileInfo(iconPath);
        var fingerprint = $"{iconPath}|{fileInfo.Length}|{fileInfo.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fingerprint)));
        return Path.Combine(AppPaths.IconCacheRoot, $"{hash[..20]}.png");
    }

    private static bool TryWriteShellIcon(
        string iconPath,
        string cachePath,
        uint fileAttributes = 0,
        uint flags = ShgfiIcon | ShgfiLargeIcon)
    {
        var info = new ShellFileInfo();
        var result = SHGetFileInfo(
            iconPath,
            fileAttributes,
            ref info,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            flags);

        if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.IconHandle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));

            using var stream = File.Create(cachePath);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            DestroyIcon(info.IconHandle);
        }
    }

    [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShellFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr iconHandle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }
}
