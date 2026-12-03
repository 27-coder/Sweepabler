using System.Windows;
using System.Windows.Media;

namespace ProperAppUpdater.Controls;

public static class WorkspacePalette
{
    private static readonly string[] DeckBrushKeys =
    [
        "WindowBackgroundBrush", "WindowBorderBrush", "PanelBrush", "InkBrush", "MutedBrush",
        "LineBrush", "ButtonBackgroundBrush", "ButtonBorderBrush", "PrimaryBrush", "PrimaryForegroundBrush", "AccentForegroundBrush"
    ];

    public static string Background(WorkspaceDeck deck) => deck switch
    {
        WorkspaceDeck.Update => "#211108",
        WorkspaceDeck.Delete => "#08170F",
        WorkspaceDeck.Patch => "#09182E",
        WorkspaceDeck.Backup => "#000000",
        _ => throw new ArgumentOutOfRangeException(nameof(deck))
    };

    public static void ApplyDeckResources(ResourceDictionary resources, WorkspaceDeck deck)
    {
        foreach (var key in DeckBrushKeys) resources.Remove(key);
        string[] colors = deck switch
        {
            WorkspaceDeck.Update =>
                [Background(deck), "#3E2B1C", "#28160C", "#DFD4CB", "#B3A295", "#3E2B1C", "#2D1C11", "#4B3121", "#382011", "#CFBEB0", "#A97B5A"],
            WorkspaceDeck.Delete =>
                [Background(deck), "#1E3023", "#0C1D13", "#D4DED6", "#9BAC9F", "#1E3023", "#102318", "#273E2E", "#193225", "#BDD0C2", "#789785"],
            WorkspaceDeck.Patch =>
                [Background(deck), "#20304A", "#0D1E37", "#D2DAE5", "#9FABBF", "#20304A", "#13243C", "#2B3E5B", "#1B2D48", "#BEC9D8", "#8196B5"],
            WorkspaceDeck.Backup =>
                [Background(deck), "#222222", "#030303", "#D4D4D4", "#A2A2A2", "#202020", "#090909", "#2B2B2B", "#191919", "#C0C0C0", "#999999"],
            _ => throw new ArgumentOutOfRangeException(nameof(deck))
        };
        for (var index = 0; index < DeckBrushKeys.Length; index++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[index]));
            brush.Freeze();
            resources[DeckBrushKeys[index]] = brush;
        }

        resources["BadgeBackgroundBrush"] = resources["ButtonBackgroundBrush"];
        resources["BadgeBorderBrush"] = resources["LineBrush"];
        resources["BadgeForegroundBrush"] = resources["AccentForegroundBrush"];
        resources["FamilyBackgroundBrush"] = resources["ButtonBackgroundBrush"];
        resources["FamilyHeaderBrush"] = resources["PrimaryBrush"];
        resources["FamilyBorderBrush"] = resources["LineBrush"];
        resources["FamilyForegroundBrush"] = resources["InkBrush"];
    }
}
