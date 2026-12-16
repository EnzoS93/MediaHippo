using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MediaHippo.App.Services;
using MediaHippo.App.ViewModels;

namespace MediaHippo.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                NowPlayingGrid.RowDefinitions[0].Height = new GridLength(Math.Clamp(vm.Services.Settings.NowPlayingHeight, 150, 540));
        };
        Closing += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.Services.Settings.NowPlayingHeight = NowPlayingGrid.RowDefinitions[0].ActualHeight;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) UpdateMaximizeIcon();
        };
        Opened += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            GlobalMediaKeys.Attach(this, new GlobalMediaKeys.Actions(
                PlayPause: () => vm.Player.TogglePlayCommand.Execute(null),
                Next: () => vm.Player.NextCommand.Execute(null),
                Previous: () => vm.Player.PreviousCommand.Execute(null),
                Stop: () => { if (vm.Player.IsPlaying) vm.Player.TogglePlayCommand.Execute(null); }));
        };
    }

    // ---------- Mini player ----------

    private MiniPlayerWindow? _mini;
    private bool _closingMini;

    private void OnMiniPlayerClick(object? sender, RoutedEventArgs e)
    {
        if (_mini is null)
        {
            _mini = new MiniPlayerWindow { DataContext = Vm.Player };
            _mini.ExpandRequested += (_, _) => ShowFullWindow();
            // Chiudere il mini player (anche dalla barra delle applicazioni) riporta alla finestra completa.
            _mini.Closing += (_, args) =>
            {
                if (_closingMini) return;
                args.Cancel = true;
                ShowFullWindow();
            };
            _mini.PlaceBottomRight(Screens.ScreenFromWindow(this) ?? Screens.Primary);
        }
        _mini.Show();
        Hide();
    }

    private void ShowFullWindow()
    {
        _mini?.Hide();
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closingMini = true;
        _mini?.Close();
        base.OnClosed(e);
    }

    // ---------- Barra del titolo ----------

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Trascina la finestra solo dalle zone vuote della barra, non da pulsanti o ricerca.
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<TextBox>(includeSelf: true) is null
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<TextBox>(includeSelf: true) is null)
            ToggleMaximize();
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateMaximizeIcon()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.IsVisible = !maximized;
        RestoreIcon.IsVisible = maximized;
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    private List<TrackRow> SelectedRows() => TrackGrid.SelectedItems.OfType<TrackRow>().ToList();

    // ---------- Tastiera ----------

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.Source is not TextBox)
        {
            Vm.Player.TogglePlayCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.MediaPlayPause) { Vm.Player.TogglePlayCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.MediaNextTrack) { Vm.Player.NextCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.MediaPreviousTrack) { Vm.Player.PreviousCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape && e.Source is TextBox) { Vm.SearchText = ""; e.Handled = true; }
    }

    private void OnTrackKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackGrid.SelectedItem is TrackRow row)
        {
            Vm.PlayRow(row);
            e.Handled = true;
        }
        else if (e.Key >= Key.D0 && e.Key <= Key.D5 && e.KeyModifiers == KeyModifiers.Control)
        {
            Vm.SetRating(SelectedRows(), e.Key - Key.D0);
            e.Handled = true;
        }
    }

    // ---------- Brani ----------

    private void OnTrackDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: TrackRow row }) Vm.PlayRow(row);
    }

    private void OnPlayClick(object? sender, RoutedEventArgs e)
    {
        if (TrackGrid.SelectedItem is TrackRow row) Vm.PlayRow(row);
    }

    private void OnPlayNextClick(object? sender, RoutedEventArgs e) => Vm.PlayNext(SelectedRows());

    private void OnEnqueueClick(object? sender, RoutedEventArgs e) => Vm.Enqueue(SelectedRows());

    private void OnRemoveFromPlaylistClick(object? sender, RoutedEventArgs e) => Vm.RemoveFromPlaylist(SelectedRows());

    private void OnRateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var rating))
            Vm.SetRating(SelectedRows(), rating);
    }

    private void OnShowInFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TrackGrid.SelectedItem is not TrackRow row) return;
        var path = Vm.Services.Paths.ToAbsolute(row.Track.Path);
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Esplora risorse non disponibile.
        }
    }

    private void OnTrackMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        RemoveFromPlaylistMenu.IsVisible = Vm.SelectedPlaylist is not null;
        var items = new List<object>();
        var create = new MenuItem { Header = "Nuova playlist…" };
        create.Click += async (_, _) =>
        {
            var rows = SelectedRows();
            var name = await TextPrompt.ShowAsync(this, "Nuova playlist");
            if (name is null) return;
            Vm.AddToPlaylist(Vm.CreatePlaylist(name), rows);
        };
        items.Add(create);
        if (Vm.Playlists.Count > 0) items.Add(new Separator());
        foreach (var playlist in Vm.Playlists)
        {
            var item = new MenuItem { Header = playlist.Name };
            item.Click += (_, _) => Vm.AddToPlaylist(playlist, SelectedRows());
            items.Add(item);
        }
        AddToPlaylistMenu.ItemsSource = items;
    }

    // ---------- Coda ----------

    private void OnUpNextDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (UpNextList.SelectedItem is QueueItem item) Vm.Player.PlayQueueItemCommand.Execute(item);
    }

    // ---------- Playlist ----------

    private async void OnNewPlaylistClick(object? sender, RoutedEventArgs e)
    {
        var name = await TextPrompt.ShowAsync(this, "Nuova playlist");
        if (name is not null) Vm.SelectedPlaylist = Vm.CreatePlaylist(name);
    }

    private async void OnRenamePlaylistClick(object? sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not NavItem playlist) return;
        var name = await TextPrompt.ShowAsync(this, "Rinomina playlist", playlist.Name);
        if (name is not null) Vm.RenamePlaylist(playlist, name);
    }

    private void OnDeletePlaylistClick(object? sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is NavItem playlist) Vm.DeletePlaylist(playlist);
    }

    private async void OnImportPlaylistClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importa playlist",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Playlist M3U") { Patterns = ["*.m3u", "*.m3u8"] }],
        });
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path is not null) Vm.ImportPlaylist(path);
        }
    }

    private async void OnExportPlaylistClick(object? sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not NavItem playlist) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Esporta playlist",
            SuggestedFileName = playlist.Name + ".m3u8",
            DefaultExtension = "m3u8",
            FileTypeChoices = [new FilePickerFileType("Playlist M3U8") { Patterns = ["*.m3u8"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is not null) Vm.ExportPlaylist(playlist, path);
    }

    // ---------- Impostazioni ----------

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(Vm.Services);
        await settings.ShowDialog(this);
        if (settings.LibraryImported) Vm.ReloadAfterImport();
        if (settings.Changed) Vm.OnSettingsChanged(settings.FoldersChanged);
    }
}
