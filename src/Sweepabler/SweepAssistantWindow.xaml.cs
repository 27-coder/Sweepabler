using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
/// Borderless transparent companion window docked flush onto the Windows taskbar
/// (SystemParameters.WorkArea.Bottom) so Süpürge Adam sits directly on top of the taskbar
/// and switches animations live with the active workspace page.
/// </summary>
public partial class SweepAssistantWindow : Window
{
    private const double MinScale = 0.30;
    private const double MaxScale = 0.48;
    private const double DefaultScale = 0.34;
    private const double FrameAspect = 520.0 / 272.0;
    private const double ActiveBadgeExtraHeight = 24.0;
    private static readonly string ScalePath = Path.Combine(AppPaths.DataRoot, "assistant-scale.txt");

    private bool _closedByUser;
    private bool _failedState;
    private bool _showActiveBadge;
    private bool _dockedToTaskbar = true;
    private double _scale = DefaultScale;
    private AssistantSceneMode? _loadedSceneMode;

    public SweepAssistantWindow(AssistantSceneMode mode = AssistantSceneMode.Sweep)
    {
        InitializeComponent();
        RefreshLocalization();
        _scale = LoadScale();
        ApplyScale(_scale, save: false, preserveAnchor: false);
        SetSceneMode(mode);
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

    public void SetSceneMode(AssistantSceneMode mode)
    {
        if (_loadedSceneMode == mode && !_failedState)
        {
            UpdateSceneTooltip();
            return;
        }

        _loadedSceneMode = mode;
        var (sheet, frames, fps, staticFrame) = mode switch
        {
            AssistantSceneMode.KickApps => ("Assets/animations/page2_kick.png", 38, 13.5, 22),
            AssistantSceneMode.FightWindow => ("Assets/animations/page3_fight.png", 60, 13.5, 47),
            AssistantSceneMode.Backup => ("Assets/animations/page4_backup.png", 38, 12.5, 32),
            _ => ("Assets/animations/page1_sweep.png", 20, 13.0, 4)
        };

        SceneSprite.LoadSheet(sheet, frames, fps, startFrame: 0, staticFallbackFrame: staticFrame);
        UpdateSceneTooltip();
    }

    public void SetIdleMode(AssistantSceneMode mode)
    {
        _showActiveBadge = false;
        TargetBadge.Visibility = Visibility.Collapsed;
        SetWorkingState();
        SetSceneMode(mode);
        ApplyScale(_scale, save: false, preserveAnchor: IsLoaded);
    }

    public void SetBusyMode(AssistantSceneMode mode, string? targetName = null)
    {
        _showActiveBadge = true;
        TargetBadge.Visibility = Visibility.Visible;
        SetWorkingState();
        SetSceneMode(mode);
        SetTarget(targetName ?? LocalizationService.Current.Get("AssistantWorking"));
        ApplyScale(_scale, save: false, preserveAnchor: IsLoaded);
    }

    public void SetTarget(string targetName)
    {
        var cleaned = string.IsNullOrWhiteSpace(targetName)
            ? LocalizationService.Current.Get("AssistantWorking")
            : targetName.Trim();
        TargetNameText.Text = cleaned;
        TargetNameText.ToolTip = cleaned;
        TargetBadge.Visibility = _showActiveBadge ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetMessage(string message)
    {
        Title = string.IsNullOrWhiteSpace(message)
            ? LocalizationService.Current.Get("AssistantWorking")
            : message;
    }

    public void SetWorkingState()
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
        SceneSprite.Resume();
    }

    public void SetFailureState()
    {
        _failedState = true;
        _showActiveBadge = true;
        TargetBadge.Visibility = Visibility.Visible;
        SceneSprite.Pause();
        SceneSprite.Visibility = Visibility.Collapsed;
        PetRigHost.Visibility = Visibility.Visible;
        ApplyFailurePose();
        StartCryMotionAnimations(hardCry: true);
        CryLayer.Opacity = 1;
        FailureLayer.Opacity = 1;
        ApplyScale(_scale, save: false, preserveAnchor: IsLoaded);
    }

    public void PausePlayback() => SceneSprite.Pause();

    public void ResumePlayback()
    {
        if (!_failedState)
        {
            SceneSprite.Resume();
        }
    }

    public void DockOnTaskbar()
    {
        _dockedToTaskbar = true;
        var workArea = SystemParameters.WorkArea;
        // Sit literally flush on top of the Windows taskbar (zero bottom gap; 4px sink matches bristle contact baseline)
        Left = Math.Max(workArea.Left + 12, workArea.Right - Width - 26);
        Top = workArea.Bottom - Height + 4;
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
        var workArea = SystemParameters.WorkArea;
        // Snap gently back onto the taskbar top rim when released near the bottom edge
        if (Math.Abs((Top + Height) - (workArea.Bottom + 4)) <= 32)
        {
            Top = workArea.Bottom - Height + 4;
            _dockedToTaskbar = true;
        }
        else
        {
            _dockedToTaskbar = false;
        }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ApplyScale(_scale + (e.Delta > 0 ? 0.03 : -0.03), save: true, preserveAnchor: true);
        e.Handled = true;
    }

    private void SmallSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyScale(0.30, save: true, preserveAnchor: true);
    }

    private void MediumSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyScale(0.37, save: true, preserveAnchor: true);
    }

    private void LargeSizeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ApplyScale(0.48, save: true, preserveAnchor: true);
    }

    private void CloseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _closedByUser = true;
        Close();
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

    private void ApplyScale(double scale, bool save, bool preserveAnchor)
    {
        var oldCenterX = Left + ActualWidth / 2.0;
        var oldBottom = Top + ActualHeight;

        _scale = Math.Clamp(scale, MinScale, MaxScale);
        var t = (_scale - MinScale) / (MaxScale - MinScale);

        var sceneWidth = Math.Round(Lerp(196, 290, t));
        var sceneHeight = Math.Round(sceneWidth / FrameAspect);
        var badgeExtra = _showActiveBadge ? ActiveBadgeExtraHeight : 0.0;

        Width = sceneWidth;
        Height = sceneHeight + badgeExtra;
        MinWidth = Width;
        MaxWidth = Width;
        MinHeight = Height;
        MaxHeight = Height;

        SceneSprite.Width = sceneWidth;
        SceneSprite.Height = sceneHeight;
        PetRigHost.Width = Math.Round(sceneHeight * 1.15);
        PetRigHost.Height = sceneHeight;
        TargetNameText.MaxWidth = Math.Max(140, sceneWidth - 22);
        UpdateSizeMenuChecks();

        if (save)
        {
            SaveScale(_scale);
        }

        if (preserveAnchor && IsLoaded)
        {
            var workArea = SystemParameters.WorkArea;
            Left = Math.Clamp(oldCenterX - Width / 2.0, workArea.Left, workArea.Right - Width);
            Top = _dockedToTaskbar
                ? workArea.Bottom - Height + 4
                : Math.Clamp(oldBottom - Height, workArea.Top, workArea.Bottom - Height + 4);
        }
    }

    private void UpdateSizeMenuChecks()
    {
        SmallSizeMenuItem.IsCheckable = true;
        MediumSizeMenuItem.IsCheckable = true;
        LargeSizeMenuItem.IsCheckable = true;
        SmallSizeMenuItem.IsChecked = _scale < 0.34;
        MediumSizeMenuItem.IsChecked = _scale >= 0.34 && _scale < 0.43;
        LargeSizeMenuItem.IsChecked = _scale >= 0.43;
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

    private static double LoadScale()
    {
        try
        {
            if (!File.Exists(ScalePath))
            {
                return DefaultScale;
            }

            var raw = File.ReadAllText(ScalePath).Trim();
            return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale)
                ? Math.Clamp(scale, MinScale, MaxScale)
                : DefaultScale;
        }
        catch
        {
            return DefaultScale;
        }
    }

    private static void SaveScale(double scale)
    {
        try
        {
            AppPaths.EnsureCreated();
            File.WriteAllText(ScalePath, scale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch
        {
        }
    }

    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

    protected override void OnClosed(EventArgs e)
    {
        SceneSprite.Pause();
        StopCryMotionAnimations();
        ResetPetRigPose();
        FailureLayer.BeginAnimation(OpacityProperty, null);
        base.OnClosed(e);
    }
}
