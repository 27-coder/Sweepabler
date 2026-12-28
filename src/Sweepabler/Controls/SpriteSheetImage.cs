using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProperAppUpdater.Controls;

/// <summary>
/// High-FPS PNG spritesheet player supporting both 1D horizontal strips and GPU-friendly
/// 2D grid atlases (columns x rows). Uses wall-clock Stopwatch timing via CompositionTarget.Rendering
/// for smooth, jitter-free 24-30 fps playback with zero per-frame allocations.
/// </summary>
public sealed class SpriteSheetImage : System.Windows.Controls.Image
{
    private static readonly Dictionary<(string Path, int Frames, int Columns), BitmapSource[]> FrameCache = new();

    private readonly Stopwatch _clock = new();
    private BitmapSource[] _frames = Array.Empty<BitmapSource>();
    private int _frameIndex;
    private int _loopStartFrame;
    private int _staticFallbackFrame;
    private double _fps = 24.0;
    private int _anchorFrame;
    private bool _paused;
    private bool _renderingHooked;
    private Window? _hostWindow;
    private string _loadedKey = string.Empty;

    public SpriteSheetImage()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += SpriteSheetImage_Loaded;
        Unloaded += SpriteSheetImage_Unloaded;
        IsVisibleChanged += SpriteSheetImage_IsVisibleChanged;
    }

    public event Action<int>? FrameChanged;

    public int CurrentFrame => _frameIndex;

    public int FrameCount => _frames.Length;

    public bool IsPlaying => !_paused && _renderingHooked;

    public void LoadSheet(
        string relativeResourcePath,
        int frameCount,
        double fps,
        int startFrame = 0,
        int staticFallbackFrame = 0,
        int columns = 0,
        bool autoPlay = true,
        int loopStartFrame = 0)
    {
        if (string.IsNullOrWhiteSpace(relativeResourcePath) || frameCount <= 0)
        {
            return;
        }

        var normalizedCols = columns > 0 ? columns : frameCount;
        var key = $"{relativeResourcePath}|{frameCount}|{normalizedCols}";
        if (!string.Equals(_loadedKey, key, StringComparison.OrdinalIgnoreCase))
        {
            _frames = GetOrSliceFrames(relativeResourcePath, frameCount, normalizedCols);
            _loadedKey = key;
        }

        _fps = Math.Max(1.0, fps);
        _staticFallbackFrame = Math.Clamp(staticFallbackFrame, 0, Math.Max(0, _frames.Length - 1));
        _loopStartFrame = Math.Clamp(loopStartFrame, 0, Math.Max(0, _frames.Length - 1));

        if (_frames.Length == 0)
        {
            Source = null;
            StopRendering();
            return;
        }

        _paused = !autoPlay;
        _frameIndex = (!autoPlay || !SystemParameters.ClientAreaAnimation)
            ? _staticFallbackFrame
            : Math.Clamp(startFrame, 0, _frames.Length - 1);
        _anchorFrame = _frameIndex;
        _clock.Restart();

        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
        SyncPlaybackState();
    }

    public void JumpToFrame(int frameIndex)
    {
        if (_frames.Length == 0)
        {
            return;
        }

        _frameIndex = ((frameIndex % _frames.Length) + _frames.Length) % _frames.Length;
        _anchorFrame = _frameIndex;
        _clock.Restart();
        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
    }

    public void Pause()
    {
        _paused = true;
        StopRendering();
    }

    public void PauseAt(int frameIndex)
    {
        _paused = true;
        StopRendering();
        JumpToFrame(frameIndex);
    }

    public void Resume()
    {
        _paused = false;
        _anchorFrame = _frameIndex;
        _clock.Restart();
        SyncPlaybackState();
    }

    public void PlayFromLoopStart()
    {
        if (_frames.Length == 0)
        {
            return;
        }

        _paused = false;
        _frameIndex = _loopStartFrame;
        _anchorFrame = _loopStartFrame;
        _clock.Restart();
        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
        SyncPlaybackState();
    }

    private void SpriteSheetImage_Loaded(object sender, RoutedEventArgs e)
    {
        AttachHostWindow();
        SyncPlaybackState();
    }

    private void SpriteSheetImage_Unloaded(object sender, RoutedEventArgs e)
    {
        StopRendering();
        DetachHostWindow();
    }

    private void SpriteSheetImage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SyncPlaybackState();
    }

    private void HostWindow_StateChanged(object? sender, EventArgs e)
    {
        SyncPlaybackState();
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

    private void SyncPlaybackState()
    {
        var shouldRun = !_paused
            && IsLoaded
            && IsVisible
            && _frames.Length > 1
            && SystemParameters.ClientAreaAnimation
            && (_hostWindow is null || _hostWindow.WindowState != WindowState.Minimized);

        if (shouldRun)
        {
            if (!_renderingHooked)
            {
                _anchorFrame = _frameIndex;
                _clock.Restart();
                CompositionTarget.Rendering += CompositionTarget_Rendering;
                _renderingHooked = true;
            }
        }
        else
        {
            StopRendering();
        }
    }

    private void StopRendering()
    {
        if (_renderingHooked)
        {
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            _renderingHooked = false;
        }

        _clock.Stop();
    }

    private void CompositionTarget_Rendering(object? sender, EventArgs e)
    {
        if (_frames.Length <= 1 || _paused)
        {
            StopRendering();
            return;
        }

        var loopLen = Math.Max(1, _frames.Length - _loopStartFrame);
        var elapsedFrames = (long)Math.Floor(_clock.Elapsed.TotalSeconds * _fps);
        var startOffset = Math.Max(0, _anchorFrame - _loopStartFrame);
        var nextIndex = _loopStartFrame + (int)((startOffset + elapsedFrames) % loopLen);

        if (nextIndex == _frameIndex)
        {
            return;
        }

        _frameIndex = nextIndex;
        Source = _frames[_frameIndex];
        FrameChanged?.Invoke(_frameIndex);
    }

    private static BitmapSource[] GetOrSliceFrames(string relativeResourcePath, int frameCount, int columns)
    {
        var normalized = relativeResourcePath.TrimStart('/').Replace('\\', '/');
        var cacheKey = (normalized, frameCount, columns);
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

        var rows = (frameCount + columns - 1) / columns;
        var frameWidth = sheet.PixelWidth / columns;
        var frameHeight = sheet.PixelHeight / rows;
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            return Array.Empty<BitmapSource>();
        }

        var frames = new BitmapSource[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var col = i % columns;
            var row = i / columns;
            var crop = new CroppedBitmap(sheet, new Int32Rect(col * frameWidth, row * frameHeight, frameWidth, frameHeight));
            crop.Freeze();
            frames[i] = crop;
        }

        FrameCache[cacheKey] = frames;
        return frames;
    }
}
