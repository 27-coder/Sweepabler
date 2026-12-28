using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using ProperAppUpdater.Services;
using ProperAppUpdater.ViewModels;

namespace ProperAppUpdater;

public partial class PirateLoverWindow : Window
{
    private readonly InstalledAppScanner _scanner = new();
    private readonly UnsupportedIgnoreService _ignoreService = new();
    private readonly CancellationTokenSource _cts = new();
    private bool _loaded;
    private bool _isSaving;

    public PirateLoverWindow()
    {
        InitializeComponent();
        DataContext = this;
        IgnoreButton.IsEnabled = false;
        ApplyLocalization();
        Closing += OnWindowClosing;
        Closed += (_, _) => _cts.Dispose();
    }

    public ObservableCollection<IgnoreAppViewModel> Apps { get; } = new();

    private void ApplyLocalization()
    {
        var text = LocalizationService.Current;
        Title = text.Get("PirateTitle");
        TitleText.Text = text.Get("PirateTitle");
        IntroText.Text = text.Get("PirateIntro");
        IgnoreButton.Content = text.Get("DoNotSweep");
        CloseButton.Content = text.Get("Close");
        StatusText.Text = text.Get("AllAppsLoading");
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _cts.Cancel();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var token = _cts.Token;
            var ignored = (await _ignoreService.LoadAsync(token))
                .Select(AppMatcher.Normalize)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var installedApps = await Task.Run(_scanner.Scan, token);
            token.ThrowIfCancellationRequested();

            Apps.Clear();
            var distinctApps = SelectDistinctApps(installedApps);

            foreach (var app in distinctApps)
            {
                Apps.Add(new IgnoreAppViewModel
                {
                    DisplayName = app.DisplayName,
                    DisplayVersion = app.DisplayVersion,
                    Publisher = app.Publisher,
                    IsSelected = ignored.Contains(AppMatcher.Normalize(app.DisplayName))
                });
            }

            _loaded = true;
            IgnoreButton.IsEnabled = true;
            StatusText.Text = string.Empty;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            CrashLogger.Log(exception);
            StatusText.Text = exception.Message;
        }
    }

    internal static IReadOnlyList<ProperAppUpdater.Models.InstalledApp> SelectDistinctApps(
        IEnumerable<ProperAppUpdater.Models.InstalledApp> installedApps)
    {
        return installedApps
            .GroupBy(app => AppMatcher.Normalize(app.DisplayName), StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(app => app.DisplayVersion, InstalledVersionComparer.Instance)
                .First())
            .OrderBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async void IgnoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _isSaving)
        {
            return;
        }

        _isSaving = true;
        IgnoreButton.IsEnabled = false;
        try
        {
            var selected = Apps
                .Where(app => app.IsSelected)
                .Select(app => app.DisplayName)
                .ToList();

            var saved = await _ignoreService.ReplaceAsync(selected, _cts.Token);
            StatusText.Text = string.Format(LocalizationService.Current.Get("IgnoredSaved"), saved);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            CrashLogger.Log(exception);
            StatusText.Text = exception.Message;
        }
        finally
        {
            _isSaving = false;
            if (_loaded && !_cts.IsCancellationRequested)
            {
                IgnoreButton.IsEnabled = true;
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private sealed class InstalledVersionComparer : IComparer<string>
    {
        public static InstalledVersionComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            return VersionComparer.Compare(x, y);
        }
    }
}
