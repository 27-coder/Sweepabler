using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProperAppUpdater.Services;

namespace ProperAppUpdater.Controls;

/// <summary>
/// Loads cached app PNG icons eagerly with BitmapCacheOption.OnLoad (so disk files are never locked)
/// and guarantees a visible "No Image" graphic whenever an icon file is missing or unreadable.
/// </summary>
public sealed class SafeIconSourceConverter : IValueConverter
{
    private static BitmapImage? _fallbackImage;

    private static BitmapImage FallbackImage => _fallbackImage ??= CreateFallbackImage();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var source = value as string;
        if (string.IsNullOrWhiteSpace(source) ||
            string.Equals(source, AppIconService.FallbackIconSource, StringComparison.OrdinalIgnoreCase))
        {
            return FallbackImage;
        }

        try
        {
            if (source.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
            {
                var packBmp = new BitmapImage();
                packBmp.BeginInit();
                packBmp.UriSource = new Uri(source, UriKind.Absolute);
                packBmp.CacheOption = BitmapCacheOption.OnLoad;
                packBmp.EndInit();
                packBmp.Freeze();
                return packBmp;
            }

            if (!File.Exists(source))
            {
                return FallbackImage;
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(Path.GetFullPath(source), UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return FallbackImage;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }

    private static BitmapImage CreateFallbackImage()
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(AppIconService.FallbackIconSource, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
