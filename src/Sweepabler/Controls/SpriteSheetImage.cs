using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ProperAppUpdater.Controls;

/// <summary>
/// Lightweight horizontal PNG spritesheet player backed by pre-sliced frozen frames
/// (zero per-frame allocation, zero atlas edge bleed, auto-pauses when hidden/minimized).
/// </summary>
public sealed class SpriteSheetImage : System.Windows.Controls.Image
{
    private static readonly Dictionary<(string Path, int Frames), BitmapSource[]> FrameCache = new();

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private BitmapSource[] _frames = Array.Empty<BitmapSource>();
    private int _frameIndex;
    private int _staticFallbackFrame;
    private bool _paused;
    private Window? _hostWindow;
    private string _loadedKey = string.Empty;

    public SpriteSheetImage()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        _timer.Tick += Timer_Tick;
        Loaded += SpriteSheetImage_Loaded;
        Unloaded += SpriteSheetImage_Unloaded;
        IsVisibleChanged += SpriteSheetImage_IsVisibleChanged;
    }

    public event Action<int>? FrameChanged;

    public int CurrentFrame => _frameIndex;

    public int FrameCount => _frames.Length;

    public void LoadSheet(string relativeResourcePath, int frameCount, double fps, int startFrame = 0, int staticFallbackFrame = 0)
    {
        if (string.IsNullOrWhiteSpace(relativeResourcePath) || frameCount <= 0)
        {
            return;
        }

        var key = $"{relativeResourcePath}|{frameCount}";
        if (!string.Equals(_loadedKey, key, StringComparison.OrdinalIgnoreCase))
        {
            _frames = GetOrSliceFrames(relativeResourcePath, frameCount);
            _loadedKey = key;
        }

        _staticFallbackFrame = Math.Clamp(staticFallbackFrame, 0, Math.Max(0, _frames.Length - 1));
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(30, 1000.0 / Math.Max(1.0, fps)));

        if (_frames.Length == 0)
        {
            Source = null;
            _timer.Stop();
            return;
        }

        _frameIndex = SystemParameters.ClientAreaAnimation
            ? Math.Clamp(startFrame, 0, _frames.Length - 1)
            : _staticFallbackFrame;

        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
        SyncTimerState();
    }

    public void JumpToFrame(int frameIndex)
    {
        if (_frames.Length == 0)
        {
            return;
        }

        _frameIndex = ((frameIndex % _frames.Length) + _frames.Length) % _frames.Length;
        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
    }

    public void Pause()
    {
        _paused = true;
        _timer.Stop();
    }

    public void Resume()
    {
        _paused = false;
        SyncTimerState();
    }

    private void SpriteSheetImage_Loaded(object sender, RoutedEventArgs e)
    {
        AttachHostWindow();
        SyncTimerState();
    }

    private void SpriteSheetImage_Unloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        DetachHostWindow();
    }

    private void SpriteSheetImage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SyncTimerState();
    }

    private void HostWindow_StateChanged(object? sender, EventArgs e)
    {
        SyncTimerState();
    }

    private void AttachHostWindow()
    {
        DetachHostWindow();
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged += HostWindow_StateChanged;
        }
    }

    private void DetachHostWindow()
    {
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged -= HostWindow_StateChanged;
            _hostWindow = null;
        }
    }

    private void SyncTimerState()
    {
        var shouldRun = !_paused
            && IsLoaded
            && IsVisible
            && _frames.Length > 1
            && SystemParameters.ClientAreaAnimation
            && (_hostWindow is null || _hostWindow.WindowState != WindowState.Minimized);

        if (shouldRun)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_frames.Length <= 1)
        {
            _timer.Stop();
            return;
        }

        _frameIndex = (_frameIndex + 1) % _frames.Length;
        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
    }

    private static BitmapSource[] GetOrSliceFrames(string relativeResourcePath, int frameCount)
    {
        var normalized = relativeResourcePath.TrimStart('/').Replace('\\', '/');
        var cacheKey = (normalized, frameCount);
        if (FrameCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var assemblyName = typeof(SpriteSheetImage).Assembly.GetName().Name ?? "Süpürücü";
        var uri = new Uri(
            $"pack://application:,,,/{Uri.EscapeDataString(assemblyName)};component/{normalized}",
            UriKind.Absolute);
        var sheet = new BitmapImage();
        sheet.BeginInit();
        sheet.UriSource = uri;
        sheet.CacheOption = BitmapCacheOption.OnLoad;
        sheet.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        sheet.EndInit();
        sheet.Freeze();

        var frameWidth = sheet.PixelWidth / frameCount;
        var frameHeight = sheet.PixelHeight;
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            return Array.Empty<BitmapSource>();
        }

        var frames = new BitmapSource[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var crop = new CroppedBitmap(sheet, new Int32Rect(i * frameWidth, 0, frameWidth, frameHeight));
            crop.Freeze();
            frames[i] = crop;
        }

        FrameCache[cacheKey] = frames;
        return frames;
    }
}
