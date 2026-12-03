using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ProperAppUpdater.Controls;

namespace ProperAppUpdater;

public partial class MainWindow
{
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

        if (deck is WorkspaceDeck.Patch or WorkspaceDeck.Backup)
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
        ApplyDeck();
    }

    private void ApplyDeck()
    {
        var deck = WorkspaceSwitcher.SelectedDeck;
        var isUpdate = deck == WorkspaceDeck.Update;
        var isDelete = deck == WorkspaceDeck.Delete;
        var isPreview = !isUpdate && !isDelete;

        UpdateActions.Visibility = UpdatePage.Visibility = StatusText.Visibility = FooterText.Visibility =
            isUpdate ? Visibility.Visible : Visibility.Collapsed;
        DeleteActions.Visibility = DeletePage.Visibility = DeleteStatusText.Visibility = DeleteFooterText.Visibility =
            isDelete ? Visibility.Visible : Visibility.Collapsed;
        PreviewActions.Visibility = DevelopmentPage.Visibility = DeckStatusText.Visibility = DevelopmentFooterText.Visibility =
            isPreview ? Visibility.Visible : Visibility.Collapsed;

        // Window-scoped colors leave the broom assistant and all other windows alone.
        WorkspacePalette.ApplyDeckResources(Resources, deck);
        UpdateDeleteModeVisuals();
    }

    private void AnimateDeckSwipe()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        FrameworkElement[] parts = WorkspaceSwitcher.SelectedDeck switch
        {
            WorkspaceDeck.Update => [UpdateActions, UpdatePage],
            WorkspaceDeck.Delete => [DeleteActions, DeletePage],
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
