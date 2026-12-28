using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ProperAppUpdater.Controls;

namespace ProperAppUpdater;

public partial class MainWindow
{
    /// <summary>
    /// Modular header companion slot specification living in the ex-logo position.
    /// Currently configured for the 2027 Snowman; post-2027, swap this record to the
    /// tail-chasing cat spritesheet without changing MainWindow layout.
    /// </summary>
    private sealed record HeaderCompanionSpec(
        string SheetPath,
        int FrameCount,
        double Fps,
        int StaticFallbackFrame,
        string TooltipKey,
        string HideMenuKey,
        bool SupportsGreetingBubble);

    private static readonly HeaderCompanionSpec ActiveHeaderCompanion = new(
        SheetPath: "Assets/animations/snowman_2027.png",
        FrameCount: 44,
        Fps: 11.5,
        StaticFallbackFrame: 20,
        TooltipKey: "SnowmanTooltip",
        HideMenuKey: "SnowmanHideMenu",
        SupportsGreetingBubble: true);

    private static readonly SolidColorBrush SnowmanHelloTextBrush = CreateFrozenBrush(0xFF, 0xF7, 0xE3, 0xA3);
    private static readonly SolidColorBrush SnowmanHelloBorderBrush = CreateFrozenBrush(0x99, 0xE8, 0xC2, 0x52);
    private static readonly SolidColorBrush SnowmanKissTextBrush = CreateFrozenBrush(0xFF, 0xFF, 0xB8, 0xC6);
    private static readonly SolidColorBrush SnowmanKissBorderBrush = CreateFrozenBrush(0xA6, 0xF2, 0x5C, 0x7A);

    private bool _companionsInitialized;
    private int _lastSnowmanSpeechState = -1;
    private SweepAssistantWindow? _taskbarCompanion;
    private bool _taskbarCompanionDismissedByUser;

    /// <summary>Optional hook for isolated single-window screenshot tests.</summary>
    internal bool SuppressTaskbarCompanion { get; set; }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static AssistantSceneMode DeckToSceneMode(WorkspaceDeck deck) => deck switch
    {
        WorkspaceDeck.Delete => AssistantSceneMode.KickApps,
        WorkspaceDeck.Patch => AssistantSceneMode.FightWindow,
        WorkspaceDeck.Backup => AssistantSceneMode.Backup,
        _ => AssistantSceneMode.Sweep
    };

    private void InitializeRooftopAnimations()
    {
        if (_companionsInitialized)
        {
            return;
        }

        _companionsInitialized = true;
        Snowman2027Sprite.FrameChanged += Snowman2027Sprite_FrameChanged;
        Snowman2027Sprite.LoadSheet(
            ActiveHeaderCompanion.SheetPath,
            ActiveHeaderCompanion.FrameCount,
            ActiveHeaderCompanion.Fps,
            startFrame: 0,
            staticFallbackFrame: ActiveHeaderCompanion.StaticFallbackFrame);

        EnsureTaskbarCompanion(forceShow: false);
        RefreshRooftopLocalization();
    }

    private void EnsureTaskbarCompanion(bool forceShow)
    {
        if (_isClosing || SuppressTaskbarCompanion)
        {
            return;
        }

        if (_taskbarCompanionDismissedByUser && !forceShow)
        {
            return;
        }

        if (_taskbarCompanion is { IsClosedByUser: false, IsLoaded: true })
        {
            if (!_isBusy)
            {
                _taskbarCompanion.SetIdleMode(DeckToSceneMode(WorkspaceSwitcher.SelectedDeck));
            }
            if (_taskbarCompanion.Visibility != Visibility.Visible)
            {
                _taskbarCompanion.Show();
                _taskbarCompanion.ResumePlayback();
            }
            return;
        }

        _taskbarCompanionDismissedByUser = false;
        var mode = DeckToSceneMode(WorkspaceSwitcher.SelectedDeck);
        var companion = new SweepAssistantWindow(mode)
        {
            Owner = this
        };
        companion.Closed += TaskbarCompanion_Closed;
        _taskbarCompanion = companion;
        companion.SetIdleMode(mode);
        companion.Show();
    }

    private void TaskbarCompanion_Closed(object? sender, EventArgs e)
    {
        if (sender is SweepAssistantWindow closed)
        {
            closed.Closed -= TaskbarCompanion_Closed;
            if (closed.IsClosedByUser)
            {
                _taskbarCompanionDismissedByUser = true;
            }
            if (ReferenceEquals(_taskbarCompanion, closed))
            {
                _taskbarCompanion = null;
            }
        }
    }

    /// <summary>
    /// Acquires the taskbar companion for an active Update / Delete / Patch execution run,
    /// reusing the live taskbar buddy without spawning a duplicate window.
    /// </summary>
    private SweepAssistantWindow? AcquireWorkAssistant(AssistantSceneMode mode, string? initialTarget = null)
    {
        if (_isClosing || SuppressTaskbarCompanion)
        {
            return null;
        }

        if (_taskbarCompanion is { IsClosedByUser: false, IsLoaded: true } existing)
        {
            existing.SetBusyMode(mode, initialTarget);
            if (existing.Visibility != Visibility.Visible)
            {
                existing.Show();
                existing.ResumePlayback();
            }
            return existing;
        }

        if (_taskbarCompanionDismissedByUser)
        {
            return null;
        }

        EnsureTaskbarCompanion(forceShow: false);
        if (_taskbarCompanion is { IsClosedByUser: false } created)
        {
            created.SetBusyMode(mode, initialTarget);
            return created;
        }

        return null;
    }

    private void ReleaseWorkAssistant(SweepAssistantWindow? assistant)
    {
        if (assistant is null || assistant.IsClosedByUser || _isClosing)
        {
            return;
        }

        if (ReferenceEquals(assistant, _taskbarCompanion))
        {
            assistant.SetIdleMode(DeckToSceneMode(WorkspaceSwitcher.SelectedDeck));
        }
        else
        {
            assistant.Close();
        }
    }

    private void RefreshRooftopLocalization()
    {
        Snowman2027Sprite.ToolTip = Text.Get(ActiveHeaderCompanion.TooltipKey);
        SnowmanHideMenuItem.Header = Text.Get(ActiveHeaderCompanion.HideMenuKey);
        ShowAssistantMenuItem.Header = Text.Get("ShowAssistantMenu");
        ShowHeaderCompanionMenuItem.Header = Text.Get("ShowHeaderCompanionMenu");
        _taskbarCompanion?.RefreshLocalization();
        UpdateSnowmanSpeechForFrame(Snowman2027Sprite.CurrentFrame, forceTextRefresh: true);
    }

    private void WorkspaceSwitcher_SelectedDeckChanged(object? sender, EventArgs e)
    {
        RefreshDeckLocalization();
        AnimateDeckSwipe();
    }

    private void RefreshDeckLocalization()
    {
        var deck = WorkspaceSwitcher.SelectedDeck;
        var label = Text.Get($"Deck{deck}");
        Title = $"{Text.AppName} · {label}";
        ModeTitleText.Text = label;
        WorkspaceSwitcher.RefreshLocalization();
        DeckStatusText.Text = Text.Get("DeckInDevelopment");
        DevelopmentBadgeText.Text = Text.Get("DeckPlanned");
        DevelopmentFooterText.Text = Text.Get("DeckPreviewFooter");

        if (deck == WorkspaceDeck.Backup)
        {
            DeckTitleText.Text = Text.Get($"Deck{deck}Title");
            DeckDescriptionText.Text = Text.Get($"Deck{deck}Description");
            PlannedFeaturesText.Text = Text.Get($"Deck{deck}Features");
            PreviewFindButton.Content = Text.Get($"Deck{deck}Find");
            PreviewSweepButton.Content = Text.Get($"Deck{deck}Action");
            PreviewFindButton.ToolTip = Text.Get("DeckPreviewFooter");
            PreviewSweepButton.ToolTip = Text.Get("DeckPreviewFooter");
        }

        RefreshDeleteLocalization();
        RefreshPatchLocalization();
        ApplyDeck();
        if (_companionsInitialized)
        {
            RefreshRooftopLocalization();
        }
    }

    private void ApplyDeck()
    {
        var deck = WorkspaceSwitcher.SelectedDeck;
        var isUpdate = deck == WorkspaceDeck.Update;
        var isDelete = deck == WorkspaceDeck.Delete;
        var isPatch = deck == WorkspaceDeck.Patch;
        var isPreview = !isUpdate && !isDelete && !isPatch;

        UpdateActions.Visibility = UpdatePage.Visibility = StatusText.Visibility = FooterText.Visibility =
            isUpdate ? Visibility.Visible : Visibility.Collapsed;
        DeleteActions.Visibility = DeletePage.Visibility = DeleteStatusText.Visibility = DeleteFooterText.Visibility =
            isDelete ? Visibility.Visible : Visibility.Collapsed;
        PatchActions.Visibility = PatchPage.Visibility = PatchStatusText.Visibility = PatchFooterText.Visibility =
            isPatch ? Visibility.Visible : Visibility.Collapsed;
        PreviewActions.Visibility = DevelopmentPage.Visibility = DeckStatusText.Visibility = DevelopmentFooterText.Visibility =
            isPreview ? Visibility.Visible : Visibility.Collapsed;

        // Window-scoped colors leave the taskbar broom companion and all other windows alone.
        WorkspacePalette.ApplyDeckResources(Resources, deck);
        UpdateDeleteModeVisuals();
        UpdatePatchModeVisuals();

        if (_companionsInitialized && _taskbarCompanion is { IsClosedByUser: false, IsLoaded: true } companion && !_isBusy)
        {
            companion.SetIdleMode(DeckToSceneMode(deck));
        }

        if (isPatch)
        {
            _ = RefreshPatchUndoAvailabilityAsync();
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (!_companionsInitialized || _isClosing)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            Snowman2027Sprite.Pause();
            if (_taskbarCompanion is { IsClosedByUser: false, IsLoaded: true } companion && !_isBusy)
            {
                companion.PausePlayback();
                companion.Hide();
            }
        }
        else
        {
            if (Snowman2027Stage.Visibility == Visibility.Visible)
            {
                Snowman2027Sprite.Resume();
            }
            if (_taskbarCompanion is { IsClosedByUser: false, IsLoaded: true } companion)
            {
                companion.Show();
                companion.ResumePlayback();
            }
        }
    }

    private void Snowman2027Sprite_FrameChanged(int frameIndex)
    {
        UpdateSnowmanSpeechForFrame(frameIndex, forceTextRefresh: false);
    }

    private void UpdateSnowmanSpeechForFrame(int frameIndex, bool forceTextRefresh)
    {
        if (!ActiveHeaderCompanion.SupportsGreetingBubble || Snowman2027Stage.Visibility != Visibility.Visible)
        {
            SnowmanSpeechBubble.Opacity = 0;
            return;
        }

        // Frames 17..27: waves hello; Frames 29..38: blows 3D ruby hearts; otherwise rests cozily.
        var state = frameIndex is >= 17 and <= 27
            ? 1
            : frameIndex is >= 29 and <= 38
                ? 2
                : 0;

        if (!forceTextRefresh && state == _lastSnowmanSpeechState)
        {
            return;
        }

        var stateChanged = state != _lastSnowmanSpeechState;
        _lastSnowmanSpeechState = state;

        if (state == 1)
        {
            SnowmanSpeechText.Text = Text.Get("SnowmanHello");
            SnowmanSpeechText.Foreground = SnowmanHelloTextBrush;
            SnowmanSpeechBubble.BorderBrush = SnowmanHelloBorderBrush;
        }
        else if (state == 2)
        {
            SnowmanSpeechText.Text = Text.Get("SnowmanKiss");
            SnowmanSpeechText.Foreground = SnowmanKissTextBrush;
            SnowmanSpeechBubble.BorderBrush = SnowmanKissBorderBrush;
        }

        if (!stateChanged)
        {
            return;
        }

        var targetOpacity = state == 0 ? 0.0 : 0.96;
        if (SystemParameters.ClientAreaAnimation)
        {
            SnowmanSpeechBubble.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            SnowmanSpeechBubble.BeginAnimation(OpacityProperty, null);
            SnowmanSpeechBubble.Opacity = targetOpacity;
        }
    }

    private void Snowman2027Sprite_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        e.Handled = true;
        Snowman2027Sprite.JumpToFrame(17);
        if (SystemParameters.ClientAreaAnimation)
        {
            PulseScale(SnowmanScale, from: 0.86);
        }
    }

    private void SnowmanHideMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Snowman2027Sprite.Pause();
        Snowman2027Stage.Visibility = Visibility.Collapsed;
        SnowmanSpeechBubble.BeginAnimation(OpacityProperty, null);
        SnowmanSpeechBubble.Opacity = 0;
        ShowHeaderCompanionMenuItem.Visibility = Visibility.Visible;
    }

    private void ShowHeaderCompanionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Snowman2027Stage.Visibility = Visibility.Visible;
        ShowHeaderCompanionMenuItem.Visibility = Visibility.Collapsed;
        Snowman2027Sprite.Resume();
        Snowman2027Sprite.JumpToFrame(17);
    }

    private void ShowAssistantMenuItem_Click(object sender, RoutedEventArgs e)
    {
        EnsureTaskbarCompanion(forceShow: true);
        _taskbarCompanion?.DockOnTaskbar();
    }

    private void StopRooftopAnimations()
    {
        if (!_companionsInitialized)
        {
            return;
        }

        Snowman2027Sprite.Pause();
        Snowman2027Sprite.FrameChanged -= Snowman2027Sprite_FrameChanged;
        if (_taskbarCompanion is { IsClosedByUser: false } companion)
        {
            companion.Closed -= TaskbarCompanion_Closed;
            companion.Close();
        }
        _taskbarCompanion = null;
    }

    private static void PulseScale(ScaleTransform transform, double from)
    {
        var anim = new DoubleAnimation(from, 1.0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void AnimateDeckSwipe()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        FrameworkElement[] parts = WorkspaceSwitcher.SelectedDeck switch
        {
            WorkspaceDeck.Update => [UpdateActions, UpdatePage],
            WorkspaceDeck.Delete => [DeleteActions, DeletePage],
            WorkspaceDeck.Patch => [PatchActions, PatchPage],
            _ => [PreviewActions, DevelopmentPage]
        };
        foreach (var part in parts)
        {
            var move = new TranslateTransform();
            part.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(230))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
            part.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, 1, TimeSpan.FromMilliseconds(230))
            {
                FillBehavior = FillBehavior.Stop
            });
        }
    }
}
