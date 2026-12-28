using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.Tests;

internal static class AppIconTests
{
    public static Task ParseAndResolveIconsAsync()
    {
        // 1. ParseIconLocation handles quotes, positive/negative resource indices, env vars, and commas in folder names.
        var p1 = AppIconService.ParseIconLocation("\"C:\\Program Files\\My App\\app.exe\",-101");
        Assert(p1.Path == @"C:\Program Files\My App\app.exe" && p1.IconIndex == -101 && p1.HasExplicitIndex,
            $"negative resource ID failed: {p1}");

        var p2 = AppIconService.ParseIconLocation(@"%SystemRoot%\System32\shell32.dll, 42");
        Assert(p2.Path.EndsWith(@"\System32\shell32.dll", StringComparison.OrdinalIgnoreCase) &&
               !p2.Path.Contains('%') && p2.IconIndex == 42 && p2.HasExplicitIndex,
            $"env-var + positive index failed: {p2}");

        var p3 = AppIconService.ParseIconLocation(@"C:\Apps\Acme, Inc\icon.png");
        Assert(p3.Path == @"C:\Apps\Acme, Inc\icon.png" && !p3.HasExplicitIndex,
            $"comma inside directory path was misparsed as icon index: {p3}");

        var p4 = AppIconService.ParseIconLocation(@"@C:\Windows\System32\imageres.dll,-15");
        Assert(p4.Path == @"C:\Windows\System32\imageres.dll" && p4.IconIndex == -15,
            $"leading @ MUI path failed: {p4}");

        // 2. Missing app returns explicit No Image fallback (NOT the broom logo!).
        var missing = AppIconService.ResolveAppIconSource(
            @"C:\NonExistent\ghost.exe,0",
            string.Empty,
            @"C:\NonExistent",
            "DefinitelyNotInstalledApp_998877");
        Assert(missing == AppIconService.FallbackIconSource,
            $"expected No Image fallback for missing app, got: {missing}");
        Assert(missing.EndsWith("no-image.png", StringComparison.OrdinalIgnoreCase),
            $"fallback icon must be no-image.png, got: {missing}");

        // 3. Real PE negative resource ID (shell32.dll) extracts a valid cached PNG.
        var shellIcon = AppIconService.ResolveIconSource(@"%SystemRoot%\System32\shell32.dll,3");
        Assert(shellIcon != AppIconService.FallbackIconSource && AppIconService.IsValidCachedPng(shellIcon),
            $"shell32.dll,3 failed to produce valid cached PNG: {shellIcon}");

        // 4. Direct PNG DisplayIcon and InstallLocation PNG/ICO discovery work cleanly.
        var testRoot = Path.Combine(Path.GetTempPath(), "SupurucuTests", "icons-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testRoot);
        try
        {
            var samplePng = Path.Combine(testRoot, "logo.png");
            WriteSolidTestPng(samplePng, Color.FromRgb(0x34, 0xA8, 0x53));

            var fromPngDisplayIcon = AppIconService.ResolveAppIconSource(samplePng, string.Empty, string.Empty, "TestPngApp");
            Assert(fromPngDisplayIcon != AppIconService.FallbackIconSource && AppIconService.IsValidCachedPng(fromPngDisplayIcon),
                $"direct PNG DisplayIcon was not cached as valid PNG: {fromPngDisplayIcon}");

            var fromInstallLocation = AppIconService.ResolveAppIconSource(string.Empty, string.Empty, testRoot, "TestPngApp");
            Assert(fromInstallLocation != AppIconService.FallbackIconSource && AppIconService.IsValidCachedPng(fromInstallLocation),
                $"InstallLocation logo.png fallback failed: {fromInstallLocation}");

            // Corrupt 0-byte cached file must be rejected by IsValidCachedPng
            var badPng = Path.Combine(testRoot, "empty.png");
            File.WriteAllBytes(badPng, Array.Empty<byte>());
            Assert(!AppIconService.IsValidCachedPng(badPng), "empty file passed PNG validation");
        }
        finally
        {
            if (Directory.Exists(testRoot))
            {
                Directory.Delete(testRoot, recursive: true);
            }
        }

        return Task.CompletedTask;
    }

    private static void WriteSolidTestPng(string path, Color color)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 32, 32));
        }
        var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
