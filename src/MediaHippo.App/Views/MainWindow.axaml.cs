using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Collections;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MediaHippo.App.Services;
using MediaHippo.App.ViewModels;
using MediaHippo.Core.Settings;

namespace MediaHippo.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
        // In anteprima (tunnel): la tabella altrimenti usa Invio per spostarsi alla riga dopo.
        TrackGrid.AddHandler(KeyDownEvent, OnTrackKeyDown, RoutingStrategies.Tunnel);
        // Tasto destro sulle intestazioni: menu per mostrare o nascondere le colonne.
        TrackGrid.AddHandler(ContextRequestedEvent, OnGridContextRequested, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                var settings = vm.Services.Settings;
                NowPlayingGrid.RowDefinitions[0].Height = new GridLength(Math.Clamp(settings.NowPlayingHeight, 150, 540));
                LeftPanel.Width = Math.Clamp(settings.LeftPanelWidth, LeftMin, LeftMax);
                AlignSearchToContent();
                RightPanel.Width = Math.Clamp(settings.RightPanelWidth, RightMin, RightMax);
                ApplyColumnSettings(settings.TrackColumns);
            }
        };
        Closing += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Services.Settings.NowPlayingHeight = NowPlayingGrid.RowDefinitions[0].ActualHeight;
                vm.Services.Settings.LeftPanelWidth = LeftPanel.Width;
                vm.Services.Settings.RightPanelWidth = RightPanel.Width;
                vm.Services.Settings.TrackColumns = SaveColumnSettings();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) UpdateMaximizeIcon();
        };
        TrackGrid.Sorting += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(SnapshotSort);
        TrackGrid.PropertyChanged += (_, e) =>
        {
            if (e.Property == DataGrid.ItemsSourceProperty) RestoreSort();
        };
        Opened += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            BuildToolbar();
            UpdateEqualizerButton();
            UpdateIssueColumn();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.IsHealthView)) UpdateIssueColumn();
            };
            vm.RevealRequested += row =>
            {
                TrackGrid.SelectedItem = row;
                TrackGrid.ScrollIntoView(row, null);
                TrackGrid.Focus();
            };
            vm.SelectRowsRequested += rows =>
            {
                TrackGrid.SelectedItems.Clear();
                foreach (var row in rows) TrackGrid.SelectedItems.Add(row);
                TrackGrid.ScrollIntoView(rows[0], null);
                TrackGrid.Focus();
            };
            var thumbButtons = TaskbarButtons.Attach(this, new TaskbarButtons.Actions(
                PlayPause: () => vm.Player.TogglePlayCommand.Execute(null),
                Next: () => vm.Player.NextCommand.Execute(null),
                Previous: () => vm.Player.PreviousCommand.Execute(null)));
            if (thumbButtons is not null)
            {
                thumbButtons.SetPlaying(vm.Player.IsPlaying);
                vm.Player.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PlayerViewModel.IsPlaying)) thumbButtons.SetPlaying(vm.Player.IsPlaying);
                };
            }
            GlobalMediaKeys.Attach(this, new GlobalMediaKeys.Actions(
                PlayPause: () => vm.Player.TogglePlayCommand.Execute(null),
                Next: () => vm.Player.NextCommand.Execute(null),
                Previous: () => vm.Player.PreviousCommand.Execute(null),
                Stop: () => { if (vm.Player.IsPlaying) vm.Player.TogglePlayCommand.Execute(null); }));
        };
    }

    private void OnShowPlayingTapped(object? sender, TappedEventArgs e) => Vm.ShowPlaying();

    // ---------- Proprietà ed eliminazione ----------

    private async Task ShowPropertiesAsync(MediaHippo.Core.Library.Track? track)
    {
        if (track is null) return;
        var dialog = new TrackPropertiesWindow(Vm.Services, track);
        await dialog.ShowDialog(this);
        if (dialog.Saved) Vm.AfterTrackEdited(dialog.TagsSaved ? [track] : null);
    }

    // ---------- Colonne della tabella ----------

    /// <summary>Colonne che restano sempre visibili.</summary>
    private static readonly HashSet<string> FixedColumns = ["number", "title"];

    /// <summary>Colonna "Problema": compare solo nel pannello Salute e non si salva.</summary>
    private const string IssueColumn = "issue";

    private void UpdateIssueColumn()
    {
        var column = TrackGrid.Columns.FirstOrDefault(c => ColumnId(c) == IssueColumn);
        if (column is null) return;
        column.IsVisible = Vm.IsHealthView;
        if (Vm.IsHealthView) column.DisplayIndex = Math.Min(2, TrackGrid.Columns.Count - 1);
    }

    private static string ColumnId(DataGridColumn column) => column.Tag as string ?? "";

    private void ApplyColumnSettings(List<GridColumnSetting> saved)
    {
        if (saved.Count == 0) return;
        var byId = TrackGrid.Columns.ToDictionary(ColumnId);
        var index = 0;
        foreach (var entry in saved)
        {
            if (entry.Id == IssueColumn || !byId.TryGetValue(entry.Id, out var column)) continue;
            column.DisplayIndex = Math.Min(index++, TrackGrid.Columns.Count - 1);
            if (entry.Width >= 30 && column.CanUserResize) column.Width = new DataGridLength(entry.Width);
            column.IsVisible = entry.Visible || FixedColumns.Contains(entry.Id);
        }
    }

    private List<GridColumnSetting> SaveColumnSettings() =>
        TrackGrid.Columns
            .Where(c => ColumnId(c) != IssueColumn)
            .OrderBy(c => c.DisplayIndex)
            .Select(c => new GridColumnSetting
            {
                Id = ColumnId(c),
                Width = c.ActualWidth > 0 ? Math.Round(c.ActualWidth) : c.Width.Value,
                Visible = c.IsVisible,
            })
            .ToList();

    private void OnGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is null) return;
        e.Handled = true;
        var menu = new ContextMenu();
        foreach (var column in TrackGrid.Columns.OrderBy(c => c.DisplayIndex))
        {
            var id = ColumnId(column);
            if (FixedColumns.Contains(id) || id == IssueColumn) continue;
            var item = new MenuItem
            {
                Header = column.Header as string,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = column.IsVisible,
            };
            item.Click += (_, _) => column.IsVisible = !column.IsVisible;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Ripristina colonne predefinite" };
        reset.Click += (_, _) =>
        {
            foreach (var column in TrackGrid.Columns) column.IsVisible = ColumnId(column) != IssueColumn || Vm.IsHealthView;
        };
        menu.Items.Add(reset);
        menu.Open(TrackGrid);
    }

    /// <summary>Clic sulle stelle della colonna Voto (anche mezze stelle); clic sullo stesso voto lo azzera.</summary>
    private void OnRowRatingChosen(object? sender, RatingChosenEventArgs e)
    {
        if (sender is not Control { DataContext: TrackRow row } || DataContext is not MainViewModel vm) return;
        vm.SetRating([row], e.Value);
        e.Handled = true;
    }

    /// <summary>Un brano selezionato: le sue proprietà; più brani: l'editor tag multiplo.</summary>
    private async void OnPropertiesClick(object? sender, RoutedEventArgs e) => await ShowSelectedPropertiesAsync();

    private async Task ShowSelectedPropertiesAsync()
    {
        var rows = SelectedRows();
        if (rows.Count <= 1)
        {
            await ShowPropertiesAsync((TrackGrid.SelectedItem as TrackRow)?.Track);
            return;
        }
        // In ordine di lista (non di selezione), così "Numera le tracce" segue quello che vedi.
        var dialog = new MultiTagWindow(Vm.Services, rows.OrderBy(r => r.Number).Select(r => r.Track).ToList());
        await dialog.ShowDialog(this);
        if (dialog.Saved) Vm.AfterTrackEdited(dialog.TagsSaved ? dialog.Tracks : null);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        // In una playlist "elimina" toglie i brani dalla playlist, senza toccare i file.
        if (Vm.SelectedPlaylist is { IsSmart: false })
        {
            Vm.RemoveFromPlaylist(rows);
            return;
        }
        if (rows.All(r => r.Track.Id < 0))
        {
            var which = rows.Count == 1 ? $"\"{rows[0].Title}\"" : $"{rows.Count} brani";
            if (await ConfirmDialog.ShowAsync(this, "Togliere dall'elenco?",
                    $"Vuoi togliere {which} dall'elenco dei brani di MediaMonkey non trovati? Non viene cancellato nessun file.", "Togli"))
                Vm.DeleteFiles(rows);
            return;
        }
        var what = rows.Count == 1 ? $"il file di \"{rows[0].Title}\"" : $"i file di {rows.Count} brani";
        var ok = await ConfirmDialog.ShowAsync(this, "Eliminare dal disco?",
            $"Vuoi eliminare {what}? Su una scheda SD Windows non ha il Cestino, quindi i file vengono cancellati definitivamente.",
            "Elimina");
        if (!ok) return;
        var error = Vm.DeleteFiles(rows);
        if (error is not null) await ConfirmDialog.ShowAsync(this, "Eliminazione non completa", error, null);
    }

    // ---------- Barra strumenti ----------

    /// <summary>Crea i pulsanti della barra strumenti scelti nelle Impostazioni.</summary>
    private void BuildToolbar()
    {
        Toolbar.Children.Clear();
        foreach (var id in Vm.Services.Settings.ToolbarButtons)
        {
            if (ToolbarActions.Find(id) is not { } action) continue;
            var icon = new StrokeIcon { Width = 17, Height = 17 };
            if (this.TryFindResource(action.IconKey, out var geometry) && geometry is Avalonia.Media.Geometry g) icon.Data = g;
            if (id == "rate-playing-5") icon.Filled = true;
            var button = new Button { Classes = { "icon" }, Width = 38, Height = 38, Content = icon };
            ToolTip.SetTip(button, action.Label);
            Avalonia.Automation.AutomationProperties.SetName(button, action.Label);
            button.Click += (_, _) => RunToolbarAction(id);
            Toolbar.Children.Add(button);
        }
        ToolbarBorder.IsVisible = Toolbar.Children.Count > 0;
    }

    private async void RunToolbarAction(string id)
    {
        switch (id)
        {
            case "delete-selected": OnDeleteClick(this, new RoutedEventArgs()); break;
            case "rate-playing-1": Vm.Player.ToggleRating(2); break;
            case "rate-playing-5": Vm.Player.ToggleRating(10); break;
            case "properties-playing": await ShowPropertiesAsync(Vm.Player.CurrentTrack); break;
            case "properties-selected": await ShowSelectedPropertiesAsync(); break;
            case "online-tags-selected": OnOnlineTagsClick(this, new RoutedEventArgs()); break;
            case "show-playing": Vm.ShowPlaying(); break;
            case "play-next": Vm.PlayNext(SelectedRows()); break;
            case "enqueue": Vm.Enqueue(SelectedRows()); break;
            case "mini-player": OnMiniPlayerClick(this, new RoutedEventArgs()); break;
        }
    }

    // ---------- Pannelli laterali ridimensionabili ----------

    private const double LeftMin = 170, LeftMax = 380, RightMin = 240, RightMax = 520;

    // ---------- Ordinamento che resta quando la stessa vista si aggiorna ----------

    private List<DataGridSortDescription> _sort = [];
    private string _sortViewKey = "";

    private void SnapshotSort()
    {
        _sort = TrackGrid.CollectionView?.SortDescriptions.ToList() ?? [];
        _sortViewKey = Vm.TracksViewKey;
    }

    private void RestoreSort()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.TracksViewKey != _sortViewKey)
        {
            // Vista diversa: si parte dall'ordine naturale (per esempio quello della playlist).
            _sort = [];
            _sortViewKey = vm.TracksViewKey;
            return;
        }
        var view = TrackGrid.CollectionView;
        if (_sort.Count == 0 || view is null) return;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            foreach (var d in _sort) view.SortDescriptions.Add(d);
        }
    }

    private void OnLeftPanelDrag(object? sender, VectorEventArgs e)
    {
        LeftPanel.Width = Math.Clamp(LeftPanel.Width + e.Vector.X, LeftMin, LeftMax);
        AlignSearchToContent();
    }

    /// <summary>La ricerca inizia subito a destra della barra laterale, anche quando la si allarga o restringe.</summary>
    private void AlignSearchToContent() => TitleBrand.Width = Math.Max(0, LeftPanel.Width - 16);

    private void OnRightPanelDrag(object? sender, VectorEventArgs e) =>
        RightPanel.Width = Math.Clamp(RightPanel.Width - e.Vector.X, RightMin, RightMax);

    // ---------- Mini player ----------

    private MiniPlayerWindow? _mini;
    private bool _closingMini;

    private void OnMiniPlayerClick(object? sender, RoutedEventArgs e)
    {
        if (_mini is null)
        {
            var settings = Vm.Services.Settings;
            _mini = new MiniPlayerWindow { DataContext = Vm.Player };
            _mini.Width = Math.Clamp(settings.MiniWidth, _mini.MinWidth, _mini.MaxWidth);
            _mini.Height = Math.Clamp(settings.MiniHeight, _mini.MinHeight, _mini.MaxHeight);
            _mini.SizeChanged += (_, args) =>
            {
                settings.MiniWidth = Math.Round(args.NewSize.Width);
                settings.MiniHeight = Math.Round(args.NewSize.Height);
            };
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
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.L) { Vm.ShowPlaying(); e.Handled = true; }
        else if (e.Key == Key.Escape && e.Source is TextBox) { Vm.SearchText = ""; e.Handled = true; }
    }

    private void OnTrackKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && TrackGrid.SelectedItem is TrackRow row)
        {
            Vm.PlayRow(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Alt)
        {
            OnPropertiesClick(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            OnDeleteClick(sender, e);
            e.Handled = true;
        }
        else if (e.Key >= Key.D0 && e.Key <= Key.D5 && e.KeyModifiers == KeyModifiers.Control)
        {
            Vm.SetRating(SelectedRows(), (e.Key - Key.D0) * 2);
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

    private void OnSleepTimerClick(object? sender, RoutedEventArgs e)
    {
        switch ((sender as MenuItem)?.Tag)
        {
            case "end": Vm.Player.SleepAtEndOfTrack(); break;
            case "off": Vm.Player.CancelSleepTimer(); break;
            case string minutes when int.TryParse(minutes, out var m): Vm.Player.StartSleepTimer(m); break;
        }
    }

    // ---------- Equalizzatore ----------

    private EqualizerWindow? _equalizer;

    private void OnEqualizerClick(object? sender, RoutedEventArgs e)
    {
        if (_equalizer is not null) { _equalizer.Activate(); return; }
        _equalizer = new EqualizerWindow(Vm.Services);
        _equalizer.Changed += UpdateEqualizerButton;
        _equalizer.Closed += (_, _) => _equalizer = null;
        _equalizer.Show(this);
    }

    private void UpdateEqualizerButton() =>
        EqButton.Classes.Set("active", Vm.Services.Settings.EqualizerEnabled && Vm.Services.Settings.EqualizerGains.Any(g => g != 0));

    private async void OnOnlineTagsClick(object? sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var tracks = rows.OrderBy(r => r.Number).Select(r => r.Track).ToList();
        var dialog = new OnlineTagWindow(Vm.Services, tracks);
        await dialog.ShowDialog(this);
        if (dialog.Saved) Vm.AfterTrackEdited(tracks);
    }

    private async void OnAnalyzeQualityClick(object? sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        await Vm.AnalyzeQualityAsync(rows.Select(r => r.Track).ToList());
    }

    private async void OnOrganizeClick(object? sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        if (Vm.IsScanning)
        {
            await ConfirmDialog.ShowAsync(this, "Scansione in corso", "Aspetta che finisca l'aggiornamento della libreria, poi riprova.", null);
            return;
        }
        var dialog = new OrganizeWindow(Vm.Services, rows.Select(r => r.Track).ToList(), Vm.Player.CurrentTrack);
        Vm.IsOrganizing = true;
        try { await dialog.ShowDialog(this); }
        finally { Vm.IsOrganizing = false; }
        if (dialog.Moved) Vm.AfterTrackEdited();
    }

    private async void OnAnalyzeVolumeClick(object? sender, RoutedEventArgs e) =>
        await Vm.AnalyzeVolumeAsync(SelectedRows().Select(r => r.Track).ToList());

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
        RemoveFromPlaylistMenu.IsVisible = Vm.SelectedPlaylist is { IsSmart: false };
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
        if (Vm.ManualPlaylists.Any()) items.Add(new Separator());
        foreach (var playlist in Vm.ManualPlaylists)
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

    private async void OnFullRescanClick(object? sender, RoutedEventArgs e)
    {
        var count = Vm.Services.Library.Count;
        var ok = await ConfirmDialog.ShowAsync(this, "Aggiornamento forzato",
            $"Rilegge file e tag di tutti i {count:N0} brani, anche quelli che sembrano invariati. " +
            "Voti, ascolti e playlist restano come sono. Con una libreria grande può richiedere parecchio tempo; " +
            "puoi interromperlo con la ✕ in alto.", "Aggiorna tutto");
        if (ok) await Vm.FullRescanAsync();
    }

    private async void OnNewSmartPlaylistClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new SmartPlaylistWindow("Preferite non ascoltate", null, Vm.CountSmart);
        await dialog.ShowDialog(this);
        if (dialog.Result is { } smart) Vm.SelectedPlaylist = Vm.CreateSmartPlaylist(dialog.ResultName, smart);
    }

    private async void OnEditSmartPlaylistClick(object? sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not NavItem { Smart: { } current } playlist) return;
        var dialog = new SmartPlaylistWindow(playlist.Name, current, Vm.CountSmart);
        await dialog.ShowDialog(this);
        if (dialog.Result is { } smart) Vm.UpdateSmartPlaylist(playlist, dialog.ResultName, smart);
    }

    private void OnPlaylistMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e) =>
        EditRulesMenu.IsVisible = PlaylistList.SelectedItem is NavItem { IsSmart: true };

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
        BuildToolbar();
        if (settings.AnalyzeVolumeRequested) await Vm.AnalyzeMissingVolumeAsync();
    }
}
