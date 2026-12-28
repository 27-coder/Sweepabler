using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ProperAppUpdater.Controls;

namespace ProperAppUpdater;

public enum HeaderSceneMode
{
    Sweep,
    KickApps,
    FightWindow,
    Backup
}

public partial class MainWindow
{
    private bool _isHeaderActionRunning;
    private HeaderSceneMode? _loadedHeaderScene;

    private static (string Sheet, int Frames, int Columns, double Fps, int LoopStart, string TooltipKey) GetHeaderSceneSpec(HeaderSceneMode mode) => mode switch
    {
        HeaderSceneMode.KickApps => ("Assets/animations/page2_kick.png", 96, 12, 26.0, 1, "DioramaDeleteTip"),
        HeaderSceneMode.FightWindow => ("Assets/animations/page3_fight.png", 112, 14, 26.0, 0, "DioramaPatchTip"),
        HeaderSceneMode.Backup => ("Assets/animations/page4_backup.png", 72, 9, 24.0, 0, "DioramaBackupTip"),
        _ => ("Assets/animations/page1_sweep.png", 40, 8, 24.0, 1, "DioramaUpdateTip")
    };

    /// <summary>
    /// Reveals and plays the page's high-FPS animation strictly in the ex-logo header slot
    /// while a real Sweep / Delete / Patch execution action is running.
    /// </summary>
    private void StartHeaderActionAnimation(HeaderSceneMode mode)
    {
        if (_isClosing)
        {
            return;
        }

        var (sheet, frames, cols, fps, loopStart, tooltipKey) = GetHeaderSceneSpec(mode);
        var modeChanged = _loadedHeaderScene != mode;
        _loadedHeaderScene = mode;
        _isHeaderActionRunning = true;

        if (modeChanged || HeaderActionSprite.FrameCount != frames)
        {
            HeaderActionSprite.LoadSheet(
                sheet,
                frameCount: frames,
                fps: fps,
                startFrame: loopStart,
                staticFallbackFrame: loopStart,
                columns: cols,
                autoPlay: true,
                loopStartFrame: loopStart);
        }
        else
        {
            HeaderActionSprite.PlayFromLoopStart();
        }

        HeaderActionSprite.ToolTip = Text.Get(tooltipKey);
        HeaderActionStage.Visibility = Visibility.Visible;

        if (SystemParameters.ClientAreaAnimation)
        {
            HeaderActionStage.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            HeaderActionStage.BeginAnimation(OpacityProperty, null);
            HeaderActionStage.Opacity = 1.0;
        }
    }

    private void StopHeaderActionAnimation()
    {
        _isHeaderActionRunning = false;
        HeaderActionSprite.Pause();
        HeaderActionStage.BeginAnimation(OpacityProperty, null);
        HeaderActionStage.Opacity = 0.0;
        HeaderActionStage.Visibility = Visibility.Collapsed;
    }

    /// <summary>Deterministic frame hook used only by headless UI verification captures.</summary>
    internal void SetHeaderActionPreviewFrame(HeaderSceneMode? mode, int frameIndex = 0)
    {
        if (mode is null)
        {
            StopHeaderActionAnimation();
            return;
        }

        var (sheet, frames, cols, fps, loopStart, tooltipKey) = GetHeaderSceneSpec(mode.Value);
        _loadedHeaderScene = mode.Value;
        _isHeaderActionRunning = true;
        HeaderActionSprite.LoadSheet(
            sheet,
            frameCount: frames,
            fps: fps,
            startFrame: frameIndex,
            staticFallbackFrame: frameIndex,
            columns: cols,
            autoPlay: false,
            loopStartFrame: loopStart);
        HeaderActionSprite.JumpToFrame(frameIndex);
        HeaderActionSprite.ToolTip = Text.Get(tooltipKey);
        HeaderActionStage.BeginAnimation(OpacityProperty, null);
        HeaderActionStage.Opacity = 1.0;
        HeaderActionStage.Visibility = Visibility.Visible;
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

        if (_loadedHeaderScene is { } activeScene)
        {
            HeaderActionSprite.ToolTip = Text.Get(GetHeaderSceneSpec(activeScene).TooltipKey);
        }

        RefreshDeleteLocalization();
        RefreshPatchLocalization();
        ApplyDeck();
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

        WorkspacePalette.ApplyDeckResources(Resources, deck);
        UpdateDeleteModeVisuals();
        UpdatePatchModeVisuals();

        if (isPatch)
        {
            _ = RefreshPatchUndoAvailabilityAsync();
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            HeaderActionSprite.Pause();
        }
        else if (_isHeaderActionRunning && HeaderActionStage.Visibility == Visibility.Visible)
        {
            HeaderActionSprite.Resume();
        }
    }

    private void StopHeaderAnimations()
    {
        StopHeaderActionAnimation();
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
