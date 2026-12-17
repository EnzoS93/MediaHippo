using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;

namespace MediaHippo.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppServices _services;
    private readonly List<string> _folders;

    public SettingsWindow() : this(null!) { }

    public SettingsWindow(AppServices services)
    {
        InitializeComponent();
        _services = services;
        if (services is null) { _folders = []; return; }
        _folders = [.. services.Settings.LibraryFolders];
        ThreadsBox.Value = services.Settings.ScanThreads;
        GaplessBox.IsChecked = services.Settings.Gapless;
        CrossfadeSlider.Value = services.Settings.CrossfadeSeconds;
        UpdateCrossfadeText();
        ReplayGainBox.SelectedIndex = services.Settings.ReplayGainMode switch { "Off" => 0, "Album" => 2, _ => 1 };
        PreampSlider.Value = services.Settings.ReplayGainPreamp;
        UpdatePreampText();
        var missing = services.Library.Snapshot().Count(t => t.TrackGain is null);
        MissingGainText.Text = missing == 0 ? "Tutti i brani hanno un valore" : $"{missing:N0} brani senza valore";
        AnalyzeVolumeButton.IsEnabled = missing > 0;
        WatchBox.IsChecked = services.Settings.WatchFolders;
        ThemeBox.SelectedIndex = services.Settings.Theme switch { "Light" => 1, "System" => 2, _ => 0 };
        foreach (var action in ToolbarActions.All)
            ToolbarChoices.Children.Add(new CheckBox
            {
                Content = action.Label,
                Tag = action.Id,
                IsChecked = services.Settings.ToolbarButtons.Contains(action.Id),
            });
        RefreshFolders();

        var version = typeof(SettingsWindow).Assembly.GetName().Version;
        VersionText.Text = version is null ? "" : $"Versione {version.Major}.{version.Minor}.{version.Build}";
        DataFolderText.Text = services.Paths.DataDirectory;
        LibraryStatsText.Text = $"{services.Library.Count:N0} brani in libreria";
        SectionList.SelectedIndex = 0;
    }

    /// <summary>Mostra solo il pannello della sezione scelta a sinistra.</summary>
    private void OnSectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SectionList.SelectedItem is not ListBoxItem { Tag: string panelName }) return;
        foreach (var panel in new Control[] { LibraryPanel, AppearancePanel, ToolbarPanel, PlaybackPanel, ImportPanel, AboutPanel })
            panel.IsVisible = panel.Name == panelName;
    }

    public bool Changed { get; private set; }
    public bool FoldersChanged { get; private set; }
    public bool LibraryImported { get; private set; }

    private async void OnImportMediaMonkeyClick(object? sender, RoutedEventArgs e)
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaMonkey5"));
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Database di MediaMonkey",
            SuggestedStartLocation = start,
            FileTypeFilter =
            [
                new FilePickerFileType("Database MediaMonkey") { Patterns = ["MM5.DB", "MM.DB", "*.DB", "*.db"] },
                FilePickerFileTypes.All,
            ],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is null) return;

        if (_services.Library.Count == 0)
        {
            MmResult.Text = "La libreria è vuota: aggiungi le cartelle musicali e attendi la fine della scansione, poi importa.";
            return;
        }

        var options = new MediaMonkeyImportOptions { OverwriteTags = MmTagsBox.IsChecked == true };
        MmImportButton.IsEnabled = false;
        MmProgress.IsVisible = true;
        MmResult.Text = "Importazione in corso…";
        try
        {
            var importer = new MediaMonkeyImporter(_services.Database, _services.Library);
            var r = await Task.Run(() => importer.Import(path, options, _services.Paths.ToAbsolute));
            LibraryImported = true;
            var text = $"Brani in MediaMonkey: {r.SongsInMediaMonkey:N0}. Abbinati: {r.Matched:N0}. " +
                       $"Statistiche aggiornate: {r.StatisticsUpdated:N0}. ";
            if (options.OverwriteTags) text += $"Tag aggiornati: {r.TagsUpdated:N0}. ";
            text += $"Playlist importate: {r.PlaylistsImported:N0}, automatiche: {r.AutoPlaylistsImported:N0}. ";
            text += $"Valori di volume uniforme: {r.GainsImported:N0}.";
            if (r.AutoPlaylistsWithSkippedRules.Count > 0)
                text += $"\nRegole non convertite (controlla queste playlist): {string.Join(", ", r.AutoPlaylistsWithSkippedRules)}";
            if (r.NotFound > 0)
                text += $"\nNon trovati in MediaHippo: {r.NotFound:N0}, per esempio {r.NotFoundSamples.FirstOrDefault()}";
            MmResult.Text = text;
        }
        catch (Exception ex)
        {
            MmResult.Text = "Importazione non riuscita: " + ex.Message;
        }
        finally
        {
            MmImportButton.IsEnabled = true;
            MmProgress.IsVisible = false;
        }
    }

    private void RefreshFolders() =>
        FolderList.ItemsSource = _folders.Select(f => _services.Paths.ToAbsolute(f)).ToList();

    private async void OnAddFolderClick(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Scegli una cartella musicale",
            AllowMultiple = true,
        });
        foreach (var folder in picked)
        {
            var path = folder.TryGetLocalPath();
            if (path is null) continue;
            var stored = _services.Paths.ToStored(path);
            if (_folders.Contains(stored, StringComparer.OrdinalIgnoreCase)) continue;
            _folders.Add(stored);
            FoldersChanged = true;
        }
        RefreshFolders();
    }

    private void OnRemoveFolderClick(object? sender, RoutedEventArgs e)
    {
        var index = FolderList.SelectedIndex;
        if (index < 0) return;
        var stored = _folders[index];
        _folders.RemoveAt(index);
        FoldersChanged = true;
        RefreshFolders();

        // Toglie dalla libreria i brani della cartella rimossa.
        var prefix = stored.TrimEnd('/', '\\');
        var ids = _services.Library.Snapshot()
            .Where(t => t.Path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)
                     || t.Path.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Id)
            .ToList();
        _services.Database.DeleteTracks(ids);
        _services.Library.Remove(ids);
    }

    /// <summary>Il tema si vede subito, mentre la finestra è ancora aperta.</summary>
    private void OnThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_services is null || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string theme }) return;
        _services.Settings.Theme = theme;
        App.ApplyTheme(theme);
        Changed = true;
    }

    private void OnCrossfadeChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) => UpdateCrossfadeText();

    private void UpdateCrossfadeText()
    {
        if (CrossfadeText is null) return;
        var seconds = (int)Math.Round(CrossfadeSlider.Value);
        CrossfadeText.Text = seconds == 0 ? "spenta" : $"{seconds} secondi";
    }

    /// <summary>L'utente ha chiesto di analizzare il volume dei brani che non hanno un valore.</summary>
    public bool AnalyzeVolumeRequested { get; private set; }

    private void OnAnalyzeVolumeClick(object? sender, RoutedEventArgs e)
    {
        AnalyzeVolumeRequested = true;
        OnCloseClick(sender, e);
    }

    private void OnPreampChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) => UpdatePreampText();

    private void UpdatePreampText()
    {
        if (PreampText is null) return;
        var db = (int)Math.Round(PreampSlider.Value);
        PreampText.Text = db == 0 ? "0 dB" : $"{db:+0;-0} dB";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        _services.Settings.LibraryFolders = _folders;
        _services.Settings.ScanThreads = (int)(ThreadsBox.Value ?? 3);
        _services.Settings.Gapless = GaplessBox.IsChecked == true;
        _services.Settings.CrossfadeSeconds = Math.Round(CrossfadeSlider.Value);
        _services.Settings.ReplayGainMode = ReplayGainBox.SelectedIndex switch { 0 => "Off", 2 => "Album", _ => "Track" };
        _services.Settings.ReplayGainPreamp = Math.Round(PreampSlider.Value);
        _services.Settings.WatchFolders = WatchBox.IsChecked == true;
        _services.Settings.ToolbarButtons = ToolbarChoices.Children.OfType<CheckBox>()
            .Where(c => c.IsChecked == true && c.Tag is string)
            .Select(c => (string)c.Tag!)
            .ToList();
        Changed = true;
        Close();
    }
}
