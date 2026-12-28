using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using ProperAppUpdater.Services;

namespace ProperAppUpdater;

public enum AssistantSceneMode
{
    Sweep,
    KickApps,
    FightWindow,
    Backup
}

/// <summary>
/// Borderless transparent companion window docked pixel-flush onto the Windows taskbar
/// (exact DPI-aware MonitorFromWindow rcWork.Bottom). Sits calmly in an idle standby pose
/// while browsing or scanning, and starts high-FPS (24-26 fps) animations strictly when
/// a real Sweep / Delete / Patch action runs.
/// </summary>
public partial class SweepAssistantWindow : Window
{
    private const double MinWidthDip = 188.0;
    private const double MaxWidthDip = 368.0;
    private const double SmallWidthDip = 204.0;
    private const double MediumWidthDip = 264.0;
    private const double LargeWidthDip = 340.0;
    private const double FrameAspect = 400.0 / 220.0;
    private const double ActiveBadgeExtraHeight = 26.0;
    // Slight 1-DIP sink merges the bristle/sill bottom edge cleanly onto the 1px taskbar border line
    private const double TaskbarContactOverlapDip = 1.0;

    private static readonly string ScalePath = Path.Combine(AppPaths.DataRoot, "assistant-width.txt");

    private bool _closedByUser;
    private bool _failedState;
    private bool _isActionRunning;
    private bool _dockedToTaskbar = true;
    private double _sceneWidthDip = MediumWidthDip;
    private AssistantSceneMode? _loadedSceneMode;

    public SweepAssistantWindow(AssistantSceneMode mode = AssistantSceneMode.Sweep)
    {
        InitializeComponent();
        RefreshLocalization();
        _sceneWidthDip = LoadSavedWidth();
        ApplyWidth(_sceneWidthDip, save: false, preserveAnchor: false);
        SetIdleMode(mode);
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
    }

    public bool IsClosedByUser => _closedByUser;

    public void RefreshLocalization()
    {
        SmallSizeMenuItem.Header = LocalizationService.Current.Get("AssistantSizeSmall");
        MediumSizeMenuItem.Header = LocalizationService.Current.Get("AssistantSizeMedium");
        LargeSizeMenuItem.Header = LocalizationService.Current.Get("AssistantSizeLarge");
        CloseMenuItem.Header = LocalizationService.Current.Get("Close");
        UpdateSceneTooltip();
    }

    public void SetSceneMode(AssistantSceneMode mode, bool playAnimation)
    {
        var (sheet, frames, cols, fps, idleFrame, loopStart) = GetSceneSpec(mode);
        var modeChanged = _loadedSceneMode != mode;
        _loadedSceneMode = mode;

        if (modeChanged || SceneSprite.FrameCount != frames)
        {
            SceneSprite.LoadSheet(
                sheet,
                frameCount: frames,
                fps: fps,
                startFrame: playAnimation ? loopStart : idleFrame,
                staticFallbackFrame: idleFrame,
                columns: cols,
                autoPlay: playAnimation,
                loopStartFrame: loopStart);
        }
        else if (playAnimation)
        {
            SceneSprite.PlayFromLoopStart();
        }
        else
        {
            SceneSprite.PauseAt(idleFrame);
        }

        UpdateSceneTooltip();
    }

    /// <summary>
    /// Calm ready/idle pose sitting directly on the taskbar — zero animation loop while idle or scanning!
    /// </summary>
    public void SetIdleMode(AssistantSceneMode mode)
    {
        _isActionRunning = false;
        TargetBadge.Visibility = Visibility.Collapsed;
        ClearFailureVisuals(resumeAnimation: false);
        SetSceneMode(mode, playAnimation: false);
        ApplyWidth(_sceneWidthDip, save: false, preserveAnchor: IsLoaded);
    }

    /// <summary>
    /// Starts the high-FPS action animation when a real Sweep, Delete, or Patch operation executes.
    /// </summary>
    public void SetBusyMode(AssistantSceneMode mode, string? targetName = null)
    {
        _isActionRunning = true;
        TargetBadge.Visibility = Visibility.Visible;
        ClearFailureVisuals(resumeAnimation: false);
        SetSceneMode(mode, playAnimation: true);
        SetTarget(targetName ?? LocalizationService.Current.Get("AssistantWorking"));
        ApplyWidth(_sceneWidthDip, save: false, preserveAnchor: IsLoaded);
    }

    public void SetTarget(string targetName)
    {
        var cleaned = string.IsNullOrWhiteSpace(targetName)
            ? LocalizationService.Current.Get("AssistantWorking")
            : targetName.Trim();
        TargetNameText.Text = cleaned;
        TargetNameText.ToolTip = cleaned;
        TargetBadge.Visibility = _isActionRunning ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetMessage(string message)
    {
        Title = string.IsNullOrWhiteSpace(message)
            ? LocalizationService.Current.Get("AssistantWorking")
            : message;
    }

    public void SetWorkingState()
    {
        ClearFailureVisuals(resumeAnimation: _isActionRunning);
        if (_isActionRunning && !SceneSprite.IsPlaying)
        {
            SceneSprite.Resume();
        }
    }

    public void SetFailureState()
    {
        _failedState = true;
        _isActionRunning = true;
        TargetBadge.Visibility = Visibility.Visible;
        SceneSprite.Pause();
        SceneSprite.Visibility = Visibility.Collapsed;
        PetRigHost.Visibility = Visibility.Visible;
        ApplyFailurePose();
        StartCryMotionAnimations(hardCry: true);
        CryLayer.Opacity = 1;
        FailureLayer.Opacity = 1;
        ApplyWidth(_sceneWidthDip, save: false, preserveAnchor: IsLoaded);
    }

    public void PausePlayback() => SceneSprite.Pause();

    public void ResumePlayback()
    {
        if (!_failedState && _isActionRunning)
        {
            SceneSprite.Resume();
        }
    }

    public void DockOnTaskbar()
    {
        _dockedToTaskbar = true;
        var workArea = GetCurrentWorkAreaDip();
        Left = Math.Max(workArea.Left + 12.0, Math.Round(workArea.Right - Width - 26.0));
        Top = Math.Round(workArea.Bottom - Height + TaskbarContactOverlapDip);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_dockedToTaskbar && IsLoaded)
        {
            DockOnTaskbar();
        }
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_closedByUser && IsLoaded && _dockedToTaskbar)
            {
                DockOnTaskbar();
            }
        });
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        DockOnTaskbar();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        DragMove();
        var workArea = GetCurrentWorkAreaDip();
        var taskbarTargetTop = Math.Round(workArea.Bottom - Height + TaskbarContactOverlapDip);
        // Snap crisply onto the taskbar rim when released near the bottom edge
        if (Math.Abs(Top - taskbarTargetTop) <= 44.0)
        {
            Top = taskbarTargetTop;
            _dockedToTaskbar = true;
        }
        else
        {
            _dockedToTaskbar = false;
        }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ApplyWidth(_sceneWidthDip + (e.Delta > 0 ? 18.0 : -18.0), save: true, preserveAnchor: true);
        e.Handled = true;
    }

    private void SmallSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyWidth(SmallWidthDip, save: true, preserveAnchor: true);
    }

    private void MediumSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyWidth(MediumWidthDip, save: true, preserveAnchor: true);
    }

    private void LargeSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyWidth(LargeWidthDip, save: true, preserveAnchor: true);
    }

    private void CloseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _closedByUser = true;
        Close();
    }

    private static (string Sheet, int Frames, int Columns, double Fps, int IdleFrame, int LoopStart) GetSceneSpec(AssistantSceneMode mode) => mode switch
    {
        AssistantSceneMode.KickApps => ("Assets/animations/page2_kick.png", 96, 12, 26.0, 0, 1),
        AssistantSceneMode.FightWindow => ("Assets/animations/page3_fight.png", 112, 14, 26.0, 0, 0),
        AssistantSceneMode.Backup => ("Assets/animations/page4_backup.png", 72, 9, 24.0, 0, 0),
        _ => ("Assets/animations/page1_sweep.png", 40, 8, 24.0, 0, 1)
    };

    private void ClearFailureVisuals(bool resumeAnimation)
    {
        if (!_failedState)
        {
            return;
        }

        _failedState = false;
        StopCryMotionAnimations();
        ResetPetRigPose();
        CryLayer.Opacity = 0;
        FailureLayer.Opacity = 0;
        PetRigHost.Visibility = Visibility.Collapsed;
        SceneSprite.Visibility = Visibility.Visible;
        if (resumeAnimation)
        {
            SceneSprite.Resume();
        }
    }

    private void UpdateSceneTooltip()
    {
        var key = _loadedSceneMode switch
        {
            AssistantSceneMode.KickApps => "DioramaDeleteTip",
            AssistantSceneMode.FightWindow => "DioramaPatchTip",
            AssistantSceneMode.Backup => "DioramaBackupTip",
            _ => "DioramaUpdateTip"
        };
        SceneSprite.ToolTip = LocalizationService.Current.Get(key);
    }

    private void ApplyWidth(double widthDip, bool save, bool preserveAnchor)
    {
        var oldCenterX = Left + ActualWidth / 2.0;
        var oldBottom = Top + ActualHeight;

        _sceneWidthDip = Math.Round(Math.Clamp(widthDip, MinWidthDip, MaxWidthDip));
        var sceneHeight = Math.Round(_sceneWidthDip / FrameAspect);
        var badgeExtra = _isActionRunning ? ActiveBadgeExtraHeight : 0.0;

        Width = _sceneWidthDip;
        Height = sceneHeight + badgeExtra;
        MinWidth = Width;
        MaxWidth = Width;
        MinHeight = Height;
        MaxHeight = Height;

        SceneSprite.Width = _sceneWidthDip;
        SceneSprite.Height = sceneHeight;
        PetRigHost.Width = Math.Round(sceneHeight * 1.15);
        PetRigHost.Height = sceneHeight;
        TargetNameText.MaxWidth = Math.Max(150.0, _sceneWidthDip - 24.0);
        UpdateSizeMenuChecks();

        if (save)
        {
            SaveWidth(_sceneWidthDip);
        }

        if (preserveAnchor && IsLoaded)
        {
            var workArea = GetCurrentWorkAreaDip();
            Left = Math.Round(Math.Clamp(oldCenterX - Width / 2.0, workArea.Left, workArea.Right - Width));
            Top = _dockedToTaskbar
                ? Math.Round(workArea.Bottom - Height + TaskbarContactOverlapDip)
                : Math.Round(Math.Clamp(oldBottom - Height, workArea.Top, workArea.Bottom - Height + TaskbarContactOverlapDip));
        }
    }

    private Rect GetCurrentWorkAreaDip()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                    var sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                    return new Rect(
                        info.rcWork.Left / sx,
                        info.rcWork.Top / sy,
                        (info.rcWork.Right - info.rcWork.Left) / sx,
                        (info.rcWork.Bottom - info.rcWork.Top) / sy);
                }
            }
        }
        catch
        {
        }

        return SystemParameters.WorkArea;
    }

    private void UpdateSizeMenuChecks()
    {
        SmallSizeMenuItem.IsCheckable = true;
        MediumSizeMenuItem.IsCheckable = true;
        LargeSizeMenuItem.IsCheckable = true;
        SmallSizeMenuItem.IsChecked = _sceneWidthDip < 234.0;
        MediumSizeMenuItem.IsChecked = _sceneWidthDip >= 234.0 && _sceneWidthDip < 304.0;
        LargeSizeMenuItem.IsChecked = _sceneWidthDip >= 304.0;
    }

    private void ResetPetRigPose()
    {
        PetRigRotateTransform.BeginAnimation(RotateTransform.AngleProperty, null);
        PetRigTranslateTransform.BeginAnimation(TranslateTransform.XProperty, null);
        PetRigTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        PetRigRotateTransform.Angle = 0;
        PetRigTranslateTransform.X = 0;
        PetRigTranslateTransform.Y = 0;
    }

    private void ApplyFailurePose()
    {
        ResetPetRigPose();
        StartFailureMotionAnimation(PetRigRotateTransform, RotateTransform.AngleProperty,
        [
            (0, 0.0), (160, 10.0), (380, 42.0), (620, 72.0), (760, 55.0),
            (1_080, 68.0), (1_420, 49.0), (1_820, 66.0), (2_220, 50.0),
            (2_700, 67.0), (3_180, 51.0), (3_720, 65.0), (4_260, 52.0), (5_000, 58.0)
        ]);
        StartFailureMotionAnimation(PetRigTranslateTransform, TranslateTransform.XProperty,
        [
            (0, 0.0), (380, 5.0), (620, 18.0), (1_080, 24.0), (1_420, -1.0),
            (1_820, 23.0), (2_700, 24.0), (3_720, 22.0), (5_000, 8.0)
        ]);
        StartFailureMotionAnimation(PetRigTranslateTransform, TranslateTransform.YProperty,
        [
            (0, 0.0), (380, 12.0), (620, 33.0), (1_080, 31.0), (1_420, 21.0),
            (1_820, 32.0), (2_700, 32.0), (3_720, 31.0), (5_000, 25.0)
        ]);
    }

    private static void StartFailureMotionAnimation(
        Animatable target,
        DependencyProperty property,
        (int Milliseconds, double Value)[] keys)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(keys[^1].Milliseconds),
            FillBehavior = FillBehavior.HoldEnd
        };

        foreach (var key in keys)
        {
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(
                key.Value,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(key.Milliseconds)),
                new KeySpline(0.2, 0.0, 0.18, 1.0)));
        }

        target.BeginAnimation(property, animation);
    }

    private void StartCryMotionAnimations(bool hardCry)
    {
        StartCryStreamAnimation(CryLeftStream, 0, hardCry ? 760 : 1_000, hardCry ? 0.92 : 0.74, 1.0);
        StartCryStreamAnimation(CryRightStream, 120, hardCry ? 820 : 1_000, hardCry ? 0.90 : 0.70, 1.0);
        StartCryDropAnimation(CryLeftDropA, CryLeftDropATransform, 0, hardCry ? 820 : 1_120, hardCry ? 30 : 18, hardCry ? -0.45 : -0.15);
        StartCryDropAnimation(CryRightDropA, CryRightDropATransform, 180, hardCry ? 860 : 1_120, hardCry ? 30 : 18, hardCry ? 0.45 : 0.15);

        if (hardCry)
        {
            StartCryDropAnimation(HardCryLeftDrop, HardCryLeftDropTransform, 320, 900, 35, -0.9);
            StartCryDropAnimation(HardCryRightDrop, HardCryRightDropTransform, 470, 940, 36, 0.9);
        }
    }

    private static void StartCryStreamAnimation(UIElement stream, int delayMs, int durationMs, double minOpacity, double maxOpacity)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            Duration = TimeSpan.FromMilliseconds(durationMs),
            RepeatBehavior = RepeatBehavior.Forever
        };
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(minOpacity, KeyTime.FromPercent(0), new KeySpline(0.32, 0.0, 0.24, 1.0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(maxOpacity, KeyTime.FromPercent(0.42), new KeySpline(0.32, 0.0, 0.24, 1.0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(minOpacity, KeyTime.FromPercent(1), new KeySpline(0.32, 0.0, 0.24, 1.0)));
        stream.BeginAnimation(OpacityProperty, animation);
    }

    private static void StartCryDropAnimation(
        UIElement drop,
        TranslateTransform transform,
        int delayMs,
        int durationMs,
        double fallDistance,
        double driftDistance)
    {
        var opacityAnimation = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            Duration = TimeSpan.FromMilliseconds(durationMs),
            RepeatBehavior = RepeatBehavior.Forever
        };
        opacityAnimation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        opacityAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromPercent(0.18), new KeySpline(0.16, 0.0, 0.22, 1.0)));
        opacityAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromPercent(0.72), new KeySpline(0.16, 0.0, 0.22, 1.0)));
        opacityAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(1), new KeySpline(0.58, 0.0, 1.0, 1.0)));
        drop.BeginAnimation(OpacityProperty, opacityAnimation);

        var fallAnimation = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            Duration = TimeSpan.FromMilliseconds(durationMs),
            RepeatBehavior = RepeatBehavior.Forever
        };
        fallAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(0), new KeySpline(0.2, 0.0, 0.18, 1.0)));
        fallAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(fallDistance, KeyTime.FromPercent(1), new KeySpline(0.22, 0.0, 0.34, 1.0)));
        transform.BeginAnimation(TranslateTransform.YProperty, fallAnimation);

        var driftAnimation = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            Duration = TimeSpan.FromMilliseconds(durationMs),
            RepeatBehavior = RepeatBehavior.Forever
        };
        driftAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(0), new KeySpline(0.2, 0.0, 0.18, 1.0)));
        driftAnimation.KeyFrames.Add(new SplineDoubleKeyFrame(driftDistance, KeyTime.FromPercent(1), new KeySpline(0.22, 0.0, 0.34, 1.0)));
        transform.BeginAnimation(TranslateTransform.XProperty, driftAnimation);
    }

    private void StopCryMotionAnimations()
    {
        CryLeftStream.BeginAnimation(OpacityProperty, null);
        CryRightStream.BeginAnimation(OpacityProperty, null);
        StopCryDropAnimation(CryLeftDropA, CryLeftDropATransform);
        StopCryDropAnimation(CryRightDropA, CryRightDropATransform);
        StopCryDropAnimation(HardCryLeftDrop, HardCryLeftDropTransform);
        StopCryDropAnimation(HardCryRightDrop, HardCryRightDropTransform);
    }

    private static void StopCryDropAnimation(UIElement drop, TranslateTransform transform)
    {
        drop.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        drop.Opacity = 0;
        transform.X = 0;
        transform.Y = 0;
    }

    private static double LoadSavedWidth()
    {
        try
        {
            if (!File.Exists(ScalePath))
            {
                return MediumWidthDip;
            }

            var raw = File.ReadAllText(ScalePath).Trim();
            return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var width)
                ? Math.Clamp(width, MinWidthDip, MaxWidthDip)
                : MediumWidthDip;
        }
        catch
        {
            return MediumWidthDip;
        }
    }

    private static void SaveWidth(double width)
    {
        try
        {
            AppPaths.EnsureCreated();
            File.WriteAllText(ScalePath, Math.Round(width).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch
        {
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        SceneSprite.Pause();
        StopCryMotionAnimations();
        ResetPetRigPose();
        FailureLayer.BeginAnimation(OpacityProperty, null);
        base.OnClosed(e);
    }

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }
}
