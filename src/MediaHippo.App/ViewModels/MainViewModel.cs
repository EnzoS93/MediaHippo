using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;

namespace MediaHippo.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _searchDebounce;
    private readonly DispatcherTimer _libraryRefresh;
    private CancellationTokenSource? _scanCancellation;
    private TrackRow? _playingRow;
    private readonly HashSet<string> _pendingScopes = new(StringComparer.OrdinalIgnoreCase);

    public MainViewModel(AppServices services)
    {
        _services = services;
        Player = new PlayerViewModel(services);
        Player.CurrentTrackChanged += OnCurrentTrackChanged;
        services.Watcher.FoldersChanged += scopes => Dispatcher.UIThread.Post(() =>
        {
            foreach (var scope in scopes) _pendingScopes.Add(scope);
            _ = ScanPendingScopesAsync();
        });
        Player.RatingChanged += track =>
        {
            foreach (var row in Tracks)
                if (row.Track.Id == track.Id) row.RefreshRating();
        };

        LibraryNav =
        [
            new NavItem("Brani", Icon("IconMusic"), NavKind.AllTracks),
            new NavItem("Album", Icon("IconDisc"), NavKind.Grouped, LibraryGrouping.Album),
            new NavItem("Artisti", Icon("IconUser"), NavKind.Grouped, LibraryGrouping.AlbumArtist),
            new NavItem("Generi", Icon("IconTag"), NavKind.Grouped, LibraryGrouping.Genre),
            new NavItem("Anni", Icon("IconCalendar"), NavKind.Grouped, LibraryGrouping.Year),
            new NavItem("Cartelle", Icon("IconFolder"), NavKind.Grouped, LibraryGrouping.Folder),
            new NavItem("Duplicati", Icon("IconDuplicates"), NavKind.Duplicates),
            new NavItem("Salute", Icon("IconHealth"), NavKind.Health),
            new NavItem("Coda", Icon("IconQueue"), NavKind.Queue),
        ];

        _searchDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (_, _) =>
        {
            _searchDebounce!.Stop();
            Refresh();
        });
        // Durante la scansione la vista si aggiorna al massimo ogni 2 secondi.
        _libraryRefresh = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            _libraryRefresh!.Stop();
            UpdateCounts();
            Refresh(keepGroup: true);
        });
        _services.Library.PlayErrorsChanged += () => Dispatcher.UIThread.Post(() =>
        {
            if (ActiveNav?.Kind == NavKind.Health) Refresh(keepGroup: true);
        });
        _services.Library.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (!_libraryRefresh.IsEnabled) _libraryRefresh.Start();
        });

        SelectedNav = LibraryNav[0];
        UpdateDriveInfo();
    }

    public PlayerViewModel Player { get; }

    public ObservableCollection<NavItem> LibraryNav { get; }
    public ObservableCollection<NavItem> Playlists { get; } = [];
    public ObservableCollection<GroupItem> Groups { get; } = [];

    [ObservableProperty] public partial NavItem? SelectedNav { get; set; }
    [ObservableProperty] public partial NavItem? SelectedPlaylist { get; set; }
    [ObservableProperty] public partial GroupItem? SelectedGroup { get; set; }
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Tracks { get; set; } = [];

    /// <summary>
    /// Identifica la vista mostrata in <see cref="Tracks"/>: se resta uguale (scansione, ricerca, modifica dei tag)
    /// la tabella mantiene l'ordinamento scelto dall'utente.
    /// </summary>
    public string TracksViewKey { get; private set; } = "";
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string Heading { get; set; } = "Brani";
    [ObservableProperty] public partial string Summary { get; set; } = "";

    /// <summary>La vista attuale contiene almeno un brano (abilita i comandi sotto il titolo).</summary>
    [ObservableProperty] public partial bool HasTracks { get; set; }

    /// <summary>La vista attuale è la coda: lì "Aggiungi alla coda" non ha senso.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnqueueAll))]
    public partial bool IsQueueView { get; set; }
    [ObservableProperty] public partial bool ShowGroups { get; set; }
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string ScanStatus { get; set; } = "";
    [ObservableProperty] public partial bool IsLibraryEmpty { get; set; }
    [ObservableProperty] public partial string DriveName { get; set; } = "";
    [ObservableProperty] public partial string DriveDetails { get; set; } = "";
    [ObservableProperty] public partial double DriveUsedPercent { get; set; }

    public bool HasLibraryFolders => _services.Settings.LibraryFolders.Count > 0;

    public AppServices Services => _services;

    // ---------- Avvio ----------

    public void Start()
    {
        Task.Run(() =>
        {
            _services.Library.Load();
            Dispatcher.UIThread.Post(() =>
            {
                LoadPlaylists();
                UpdateCounts();
                Refresh();
                if (HasLibraryFolders) _ = ScanAsync();
                _services.UpdateWatcher();
            });
        });
    }

    public void SaveState()
    {
        _scanCancellation?.Cancel();
        _analysisCancellation?.Cancel();
        _services.SaveSettings();
    }

    // ---------- Navigazione e ricerca ----------

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null) return;
        SelectedPlaylist = null;
        SelectedGroup = null;
        Refresh();
    }

    partial void OnSelectedPlaylistChanged(NavItem? value)
    {
        if (value is null) return;
        SelectedNav = null;
        Refresh();
    }

    partial void OnSelectedGroupChanged(GroupItem? value) => RefreshTracks();

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private NavItem? ActiveNav => SelectedPlaylist ?? SelectedNav;

    private void Refresh(bool keepGroup = false)
    {
        var nav = ActiveNav;
        if (nav is null) return;
        Heading = nav.Name;
        ShowGroups = nav.Kind is NavKind.Grouped or NavKind.Health;

        if (nav.Kind == NavKind.Health)
        {
            _ = CheckHealthAsync(keepGroup);
            return;
        }
        if (ShowGroups && nav.Grouping is { } grouping)
        {
            var selectedKey = keepGroup ? SelectedGroup?.Key : null;
            var source = string.IsNullOrWhiteSpace(SearchText) ? null : _services.Library.Query(SearchText);
            var groups = _services.Library.GetGroups(grouping, source);
            Groups.Clear();
            foreach (var g in groups) Groups.Add(new GroupItem(g.Key, g.Name, g.TrackCount.ToString("N0")));
            SelectedGroup = selectedKey is null ? Groups.FirstOrDefault() : Groups.FirstOrDefault(g => g.Key == selectedKey) ?? Groups.FirstOrDefault();
        }
        else
        {
            Groups.Clear();
        }
        RefreshTracks();
    }

    private void RefreshTracks()
    {
        var nav = ActiveNav;
        if (nav is null) return;
        List<Track> tracks;
        List<int>? groupNumbers = null;
        List<string>? notes = null;
        _duplicateGroups = [];
        switch (nav.Kind)
        {
            case NavKind.Grouped when nav.Grouping is { } grouping:
                tracks = SelectedGroup is null ? [] : _services.Library.Query(SearchText, grouping, SelectedGroup.Key);
                break;
            case NavKind.Playlist:
                tracks = nav.Smart is { } smart
                    ? Membership().Evaluate(smart)
                    : _services.Library.GetMany(_services.Database.LoadPlaylistTrackIds(nav.PlaylistId));
                if (nav.IsSmart) nav.Count = tracks.Count.ToString("N0");
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    var hits = _services.Database.Search(SearchText);
                    tracks = tracks.Where(t => hits.Contains(t.Id)).ToList();
                }
                break;
            case NavKind.Duplicates:
            {
                // Tutti i gruppi di doppioni, uno dopo l'altro: il "#" è il numero del gruppo.
                var all = _services.Library.Query(SearchText);
                _duplicateGroups = DuplicateFinder.Find(all);
                tracks = [];
                groupNumbers = [];
                for (var g = 0; g < _duplicateGroups.Count; g++)
                {
                    foreach (var t in _duplicateGroups[g].Tracks.OrderByDescending(t => ReferenceEquals(t, _duplicateGroups[g].Best)))
                    {
                        tracks.Add(t);
                        groupNumbers.Add(g + 1);
                    }
                }
                nav.Count = _duplicateGroups.Count.ToString("N0");
                break;
            }
            case NavKind.Health:
            {
                var issue = SelectedGroup is not null && Enum.TryParse<HealthIssue>(SelectedGroup.Key, out var i) ? i : (HealthIssue?)null;
                tracks = issue is { } chosen && _health?.TryGetValue(chosen, out var found) == true ? found : [];
                notes = issue is { } shown ? tracks.Select(t => LibraryHealth.Describe(t, shown)).ToList() : null;
                break;
            }
            case NavKind.Queue:
                tracks = [.. _services.Player.Queue.Items];
                break;
            default:
                tracks = _services.Library.Query(SearchText);
                break;
        }

        var current = Player.CurrentTrack;
        _playingRow = null;
        var sources = new TrackSources(_services.Paths, _services.Settings.LibraryFolders);
        var rows = new List<TrackRow>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            var row = new TrackRow(tracks[i], groupNumbers?[i] ?? i + 1, sources) { Note = notes?[i] ?? "" };
            if (current is not null && tracks[i].Id == current.Id)
            {
                row.IsPlaying = true;
                _playingRow = row;
            }
            rows.Add(row);
        }
        TracksViewKey = $"{nav.Kind}|{nav.Name}|{nav.PlaylistId}|{(ShowGroups ? SelectedGroup?.Key : null)}";
        Tracks = rows;

        var totalMs = tracks.Sum(t => (long)t.DurationMs);
        var hours = totalMs / 3_600_000.0;
        var minutes = Math.Max(1, (int)Math.Round(totalMs / 60_000.0));
        var count = tracks.Count == 1 ? "1 brano" : $"{tracks.Count:N0} brani";
        Summary = tracks.Count == 0 ? "Nessun brano"
            : count + " · " + (hours >= 1.5 ? $"{hours:N0} ore" : minutes == 1 ? "1 minuto" : $"{minutes:N0} minuti");
        IsLibraryEmpty = _services.Library.Count == 0 && !IsScanning;
        HasTracks = tracks.Count > 0;
        IsQueueView = ActiveNav?.Kind == NavKind.Queue;
        IsDuplicatesView = ActiveNav?.Kind == NavKind.Duplicates;
        IsHealthView = ActiveNav?.Kind == NavKind.Health;
        if (IsHealthView)
            Summary = _health is null ? "Controllo della libreria in corso…"
                : Groups.Count == 0 ? "Nessun problema trovato"
                : Summary;
        if (IsDuplicatesView)
            Summary = _duplicateGroups.Count == 0 ? "Nessun doppione trovato"
                : $"{_duplicateGroups.Count:N0} " + (_duplicateGroups.Count == 1 ? "gruppo" : "gruppi") + $" · {tracks.Count:N0} brani";
    }

    // ---------- Salute della libreria ----------

    private Dictionary<HealthIssue, List<Track>>? _health;
    private int _healthRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnqueueAll))]
    public partial bool IsHealthView { get; set; }

    /// <summary>
    /// Controlla la libreria in background (sulla SD leggere tutte le cartelle richiede qualche secondo)
    /// e mostra le categorie con dei problemi.
    /// </summary>
    private async Task CheckHealthAsync(bool keepGroup)
    {
        // Durante una scansione la vista si aggiorna spesso: le cartelle si rileggono solo alla fine.
        if (keepGroup && IsScanning && _health is not null)
        {
            RefreshTracks();
            return;
        }
        var run = ++_healthRun;
        var selectedKey = keepGroup ? SelectedGroup?.Key : null;
        if (!keepGroup) _health = null;
        if (_health is null) RefreshTracks();
        var source = _services.Library.Query(SearchText);
        var paths = _services.Paths;
        var database = _services.Database;
        var health = await Task.Run(() => LibraryHealth.Check(source, paths, database.LoadMediaMonkeyMissing()));
        if (run != _healthRun || ActiveNav?.Kind != NavKind.Health) return;

        _health = health;
        Groups.Clear();
        foreach (var (issue, list) in health)
            if (list.Count > 0) Groups.Add(new GroupItem(issue.ToString(), LibraryHealth.Title(issue), list.Count.ToString("N0")));
        var total = health.Where(h => h.Key != HealthIssue.NotAnalyzed).SelectMany(h => h.Value).Distinct().Count();
        ActiveNav.Count = total.ToString("N0");
        SelectedGroup = Groups.FirstOrDefault(g => g.Key == selectedKey) ?? Groups.FirstOrDefault();
        RefreshTracks();
    }

    /// <summary>Analizza i file senza perdita mai controllati, cercando falsi lossless e falsi 24 bit.</summary>
    [RelayCommand]
    private Task AnalyzeMissingQuality() =>
        AnalyzeQualityAsync(_services.Library.Snapshot().Where(t => t.IsLossless && t.Quality is null).ToList());

    /// <summary>Analizza (o rianalizza) la qualità dei brani indicati, in background.</summary>
    public async Task AnalyzeQualityAsync(IReadOnlyList<Track> tracks)
    {
        tracks = tracks.Where(t => t.IsLossless).ToList();
        if (IsAnalyzing) return;
        if (tracks.Count == 0)
        {
            ScanStatus = "Nessun file senza perdita da analizzare";
            return;
        }
        if (!_services.Player.Engine.IsAvailable)
        {
            ScanStatus = "Analisi della qualità non disponibile: motore audio non caricato";
            return;
        }
        IsAnalyzing = true;
        _analysisCancellation = new CancellationTokenSource();
        var progress = new Progress<(int Done, int Total)>(p => ScanStatus = $"Analisi qualità {p.Done:N0} di {p.Total:N0}");
        try
        {
            var analyzer = new QualityAnalyzer(_services.Player.Engine, _services.Database, _services.Paths);
            var result = await analyzer.AnalyzeAsync(tracks, progress, _analysisCancellation.Token);
            ScanStatus = (result.Cancelled ? "Analisi interrotta: " : "Qualità analizzata: ")
                + $"{result.Analyzed:N0} file, {result.Suspicious:N0} sospetti"
                + (result.Failed > 0 ? $", {result.Failed:N0} non letti" : "");
        }
        catch (Exception ex)
        {
            ScanStatus = "Errore nell'analisi della qualità: " + ex.Message;
        }
        finally
        {
            IsAnalyzing = false;
            _analysisCancellation = null;
            if (ActiveNav?.Kind == NavKind.Health) Refresh(keepGroup: true);
        }
    }

    // ---------- Duplicati ----------

    private List<DuplicateGroup> _duplicateGroups = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnqueueAll))]
    public partial bool IsDuplicatesView { get; set; }

    public bool ShowEnqueueAll => !IsQueueView && !IsDuplicatesView && !IsHealthView;

    /// <summary>Chiede alla vista di selezionare queste righe.</summary>
    public event Action<IReadOnlyList<TrackRow>>? SelectRowsRequested;

    /// <summary>
    /// Seleziona in ogni gruppo le copie peggiori, tenendo quella consigliata
    /// (senza perdita, bitrate più alto, con copertina, voto e ascolti).
    /// </summary>
    [RelayCommand]
    public void SelectWorseDuplicates()
    {
        var worse = _duplicateGroups.SelectMany(g => g.Worse).Select(t => t.Id).ToHashSet();
        var rows = Tracks.Where(r => worse.Contains(r.Track.Id)).ToList();
        if (rows.Count > 0) SelectRowsRequested?.Invoke(rows);
    }

    private void UpdateCounts()
    {
        var all = _services.Library.Snapshot();
        LibraryNav[0].Count = all.Count.ToString("N0");
        foreach (var nav in LibraryNav.Where(n => n.Kind == NavKind.Grouped && n.Grouping is not null))
            nav.Count = all.Select(t => MusicLibrary.KeyOf(t, nav.Grouping!.Value)).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString("N0");
        LibraryNav[^1].Count = _services.Player.Queue.Items.Count.ToString("N0");
        RefreshSmartCounts();
        UpdateDriveInfo(all.Count);
    }

    private void UpdateDriveInfo(int? trackCount = null)
    {
        try
        {
            var drive = new DriveInfo(_services.Paths.DriveRoot);
            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Unità" : drive.VolumeLabel;
            DriveName = $"{label} ({drive.Name.TrimEnd('\\', '/')})";
            var used = drive.TotalSize - drive.AvailableFreeSpace;
            DriveUsedPercent = drive.TotalSize > 0 ? used * 100.0 / drive.TotalSize : 0;
            DriveDetails = $"{FormatSize(used)} di {FormatSize(drive.TotalSize)} · {(trackCount ?? _services.Library.Count):N0} brani";
        }
        catch (Exception)
        {
            DriveName = "Unità";
            DriveDetails = "";
        }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.0} TB" : $"{bytes / (double)(1L << 30):N0} GB";

    // ---------- Riproduzione ----------

    public void PlayRow(TrackRow row)
    {
        var list = Tracks;
        var index = -1;
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], row)) { index = i; break; }
        if (index < 0) return;
        var tracks = list.Select(r => r.Track).ToList();
        if (ActiveNav?.Kind == NavKind.Queue)
            Task.Run(() => _services.Player.PlayQueueItem(index));
        else
            Task.Run(() => _services.Player.PlayTracks(tracks, index));
    }

    /// <summary>Riproduce tutti i brani della vista, in ordine, dal primo.</summary>
    [RelayCommand]
    public void PlayAll() => PlayView(shuffle: false);

    /// <summary>Riproduce tutti i brani della vista in ordine casuale.</summary>
    [RelayCommand]
    public void PlayShuffled() => PlayView(shuffle: true);

    /// <summary>Aggiunge in fondo alla coda tutti i brani della vista.</summary>
    [RelayCommand]
    public void EnqueueAll()
    {
        if (Tracks.Count == 0 || ActiveNav?.Kind == NavKind.Queue) return;
        Enqueue(Tracks);
    }

    private void PlayView(bool shuffle)
    {
        var list = Tracks;
        if (list.Count == 0) return;
        Player.Shuffle = shuffle;
        if (ActiveNav?.Kind == NavKind.Queue)
        {
            var start = shuffle ? Random.Shared.Next(list.Count) : 0;
            Task.Run(() => _services.Player.PlayQueueItem(start));
            return;
        }
        var tracks = list.Select(r => r.Track).ToList();
        var index = shuffle ? Random.Shared.Next(tracks.Count) : 0;
        Task.Run(() => _services.Player.PlayTracks(tracks, index));
    }

    public void PlayNext(IEnumerable<TrackRow> rows) => _services.Player.PlayNext(rows.Select(r => r.Track).ToList());

    public void Enqueue(IEnumerable<TrackRow> rows)
    {
        var tracks = rows.Select(r => r.Track).ToList();
        Task.Run(() => _services.Player.Enqueue(tracks));
    }

    public void SetRating(IEnumerable<TrackRow> rows, int rating)
    {
        foreach (var row in rows)
        {
            _services.Library.SetRating(row.Track, rating);
            row.RefreshRating();
        }
        Player.RefreshStars();
        RefreshSmartCounts();
    }

    private void OnCurrentTrackChanged(Track? track)
    {
        if (_playingRow is not null) _playingRow.IsPlaying = false;
        _playingRow = track is null ? null : Tracks.FirstOrDefault(r => r.Track.Id == track.Id);
        if (_playingRow is not null) _playingRow.IsPlaying = true;
        LibraryNav[^1].Count = _services.Player.Queue.Items.Count.ToString("N0");
        if (ActiveNav?.Kind == NavKind.Queue) RefreshTracks();
    }

    // ---------- Vai al brano in riproduzione ----------

    /// <summary>Chiede alla vista di selezionare e far vedere una riga della tabella.</summary>
    public event Action<TrackRow>? RevealRequested;

    /// <summary>
    /// Mostra il brano in riproduzione nella vista attuale: se c'è già lo seleziona e ci scorre;
    /// in una vista a gruppi apre il suo gruppo (album, artista…); altrimenti torna a "Brani".
    /// </summary>
    [RelayCommand]
    public void ShowPlaying()
    {
        if (Player.CurrentTrack is not { } track) return;
        var row = Tracks.FirstOrDefault(r => r.Track.Id == track.Id);
        if (row is null && ShowGroups && ActiveNav?.Grouping is { } grouping)
        {
            var key = MusicLibrary.KeyOf(track, grouping);
            var group = Groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
            if (group is null && !string.IsNullOrEmpty(SearchText))
            {
                SearchText = "";
                Refresh();
                group = Groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
            }
            if (group is not null)
            {
                SelectedGroup = group;
                row = Tracks.FirstOrDefault(r => r.Track.Id == track.Id);
            }
        }
        if (row is null)
        {
            // Non è nella vista attuale: si passa a tutti i brani, senza filtro di ricerca.
            _searchDebounce.Stop();
            SearchText = "";
            _searchDebounce.Stop();
            SelectedNav = LibraryNav[0];
            Refresh();
            row = Tracks.FirstOrDefault(r => r.Track.Id == track.Id);
        }
        if (row is not null) RevealRequested?.Invoke(row);
    }

    // ---------- Playlist ----------

    private void LoadPlaylists()
    {
        Playlists.Clear();
        var membership = Membership();
        foreach (var (id, name, rules) in _services.Database.LoadAllPlaylists())
        {
            var smart = SmartPlaylist.FromJson(rules);
            var item = new NavItem(name, Icon(smart is null ? "IconPlaylist" : "IconSmartPlaylist"), NavKind.Playlist, playlistId: id)
            {
                Smart = smart,
            };
            item.Count = (smart is null ? _services.Database.LoadPlaylistTrackIds(id).Count : membership.Evaluate(smart).Count).ToString("N0");
            Playlists.Add(item);
        }
    }

    /// <summary>Le playlist in cui si possono aggiungere brani a mano (non quelle automatiche).</summary>
    public IEnumerable<NavItem> ManualPlaylists => Playlists.Where(p => !p.IsSmart);

    /// <summary>Brani che soddisfano le regole, per l'anteprima nell'editor.</summary>
    public int CountSmart(SmartPlaylist smart) => Membership().Evaluate(smart).Count;

    /// <summary>Per valutare le playlist automatiche, anche quelle con regole "è nella playlist".</summary>
    private PlaylistMembership Membership() => new(_services.Database, _services.Library.Snapshot());

    /// <summary>I nomi delle playlist, per i suggerimenti dell'editor di regole.</summary>
    public IReadOnlyList<string> PlaylistNames => Playlists.Select(p => p.Name).ToList();

    public NavItem CreateSmartPlaylist(string name, SmartPlaylist smart)
    {
        var id = _services.Database.CreatePlaylist(name);
        _services.Database.SavePlaylistRules(id, smart.ToJson());
        var item = new NavItem(name, Icon("IconSmartPlaylist"), NavKind.Playlist, playlistId: id) { Smart = smart };
        item.Count = CountSmart(smart).ToString("N0");
        Playlists.Add(item);
        return item;
    }

    public void UpdateSmartPlaylist(NavItem playlist, string name, SmartPlaylist smart)
    {
        if (name != playlist.Name) RenamePlaylist(playlist, name);
        playlist.Smart = smart;
        _services.Database.SavePlaylistRules(playlist.PlaylistId, smart.ToJson());
        playlist.Count = CountSmart(smart).ToString("N0");
        if (SelectedPlaylist == playlist) RefreshTracks();
    }

    /// <summary>Ricalcola il numero di brani delle playlist automatiche (dopo voti, ascolti, scansioni).</summary>
    private void RefreshSmartCounts()
    {
        var membership = Membership();
        foreach (var playlist in Playlists)
            if (playlist.Smart is { } smart) playlist.Count = membership.Evaluate(smart).Count.ToString("N0");
    }

    public NavItem CreatePlaylist(string name)
    {
        var id = _services.Database.CreatePlaylist(name);
        var item = new NavItem(name, Icon("IconPlaylist"), NavKind.Playlist, playlistId: id) { Count = "0" };
        Playlists.Add(item);
        return item;
    }

    public void AddToPlaylist(NavItem playlist, IEnumerable<TrackRow> rows)
    {
        if (playlist.IsSmart) return;
        _services.Database.AppendToPlaylist(playlist.PlaylistId, rows.Select(r => r.Track.Id));
        playlist.Count = _services.Database.LoadPlaylistTrackIds(playlist.PlaylistId).Count.ToString("N0");
        if (SelectedPlaylist == playlist) RefreshTracks();
    }

    public void RemoveFromPlaylist(IEnumerable<TrackRow> rows)
    {
        if (SelectedPlaylist is not { IsSmart: false } playlist) return;
        var remove = rows.Select(r => r.Track.Id).ToHashSet();
        var ids = _services.Database.LoadPlaylistTrackIds(playlist.PlaylistId).Where(id => !remove.Contains(id)).ToList();
        _services.Database.SavePlaylistTracks(playlist.PlaylistId, ids);
        playlist.Count = ids.Count.ToString("N0");
        RefreshTracks();
    }

    public void RenamePlaylist(NavItem playlist, string name)
    {
        _services.Database.RenamePlaylist(playlist.PlaylistId, name);
        playlist.Name = name;
        if (SelectedPlaylist == playlist) Heading = name;
    }

    public void DeletePlaylist(NavItem playlist)
    {
        _services.Database.DeletePlaylist(playlist.PlaylistId);
        Playlists.Remove(playlist);
        if (SelectedPlaylist == playlist) SelectedNav = LibraryNav[0];
    }

    public int ImportPlaylist(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var wanted = M3uPlaylist.Import(file).Select(_services.Paths.ToStored).ToList();
        var byPath = _services.Library.Snapshot().ToDictionary(t => t.Path, t => t.Id, StringComparer.OrdinalIgnoreCase);
        var ids = wanted.Where(byPath.ContainsKey).Select(p => byPath[p]).ToList();
        var item = CreatePlaylist(name);
        _services.Database.SavePlaylistTracks(item.PlaylistId, ids);
        item.Count = ids.Count.ToString("N0");
        return wanted.Count - ids.Count;
    }

    public void ExportPlaylist(NavItem playlist, string file)
    {
        var tracks = playlist.Smart is { } smart
            ? Membership().Evaluate(smart)
            : _services.Library.GetMany(_services.Database.LoadPlaylistTrackIds(playlist.PlaylistId));
        M3uPlaylist.Export(file, tracks.Select(t => (_services.Paths.ToAbsolute(t.Path), t)));
    }

    // ---------- Scansione ----------

    [RelayCommand]
    public Task ScanAsync() => ScanCoreAsync(forceReread: false);

    /// <summary>Aggiornamento forzato: rilegge file e tag di tutta la libreria, anche quelli non cambiati.</summary>
    public Task FullRescanAsync() => ScanCoreAsync(forceReread: true);

    private async Task ScanCoreAsync(bool forceReread)
    {
        if (IsScanning || !HasLibraryFolders) return;
        List<Track> toOrganize = [];
        IsScanning = true;
        IsLibraryEmpty = false;
        _scanCancellation = new CancellationTokenSource();
        var progress = new Progress<ScanProgress>(p =>
        {
            ScanStatus = p.FilesToRead == 0
                ? $"Controllo cartelle… {p.FilesFound:N0} file"
                : $"{(forceReread ? "Rilettura" : "Lettura")} tag {p.FilesRead:N0} di {p.FilesToRead:N0}";
        });
        try
        {
            var folders = _services.Settings.LibraryFolders.ToList();
            var threads = _services.Settings.ScanThreads;
            using var saved = CollectSavedTracks();
            var result = await Task.Run(() => _services.Scanner.ScanAsync(folders, threads, progress, _scanCancellation.Token, forceReread));
            toOrganize = saved.Tracks;
            ScanStatus = result.Added + result.Updated + result.Removed == 0
                ? "Libreria aggiornata"
                : $"+{result.Added:N0} nuovi · {result.Updated:N0} aggiornati · {result.Removed:N0} rimossi ({result.Elapsed:m\\:ss})";
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "Scansione interrotta";
        }
        catch (Exception ex)
        {
            ScanStatus = "Errore nella scansione: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
            UpdateCounts();
            Refresh(keepGroup: true);
        }
        await AutoOrganizeAsync(toOrganize);
        _ = ScanPendingScopesAsync();
    }

    /// <summary>Riscansiona solo le cartelle segnalate dal monitor, appena non c'è un'altra scansione in corso.</summary>
    private async Task ScanPendingScopesAsync()
    {
        // Mentre si spostano file una scansione li vedrebbe a metà: si aspetta la fine.
        if (IsScanning || IsOrganizing || _pendingScopes.Count == 0) return;
        var scopes = FolderWatcher.Collapse(_pendingScopes);
        _pendingScopes.Clear();
        IsScanning = true;
        _scanCancellation = new CancellationTokenSource();
        ScanStatus = "Aggiornamento cartelle modificate…";
        var changed = false;
        List<Track> toOrganize = [];
        try
        {
            var threads = _services.Settings.ScanThreads;
            using var saved = CollectSavedTracks();
            var result = await Task.Run(() => _services.Scanner.ScanScopesAsync(scopes, threads, null, _scanCancellation.Token));
            toOrganize = saved.Tracks;
            changed = result.Added + result.Updated + result.Removed > 0;
            ScanStatus = result.Added + result.Updated + result.Removed == 0
                ? "Libreria aggiornata"
                : $"+{result.Added:N0} nuovi · {result.Updated:N0} aggiornati · {result.Removed:N0} rimossi";
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "Aggiornamento interrotto";
        }
        catch (Exception ex)
        {
            ScanStatus = "Errore nell'aggiornamento: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
            if (changed)
            {
                UpdateCounts();
                Refresh(keepGroup: true);
            }
        }
        await AutoOrganizeAsync(toOrganize);
        _ = ScanPendingScopesAsync();
    }

    // ---------- Organizzazione automatica ----------

    /// <summary>Raccoglie i brani salvati dallo scanner finché non viene chiuso.</summary>
    private sealed class SavedTracksCollector : IDisposable
    {
        private readonly LibraryScanner _scanner;
        private readonly Lock _gate = new();
        private readonly List<Track> _tracks = [];

        public SavedTracksCollector(LibraryScanner scanner)
        {
            _scanner = scanner;
            _scanner.BatchSaved += OnSaved;
        }

        public List<Track> Tracks { get { lock (_gate) return [.. _tracks]; } }

        private void OnSaved(IReadOnlyList<Track> batch) { lock (_gate) _tracks.AddRange(batch); }

        public void Dispose() => _scanner.BatchSaved -= OnSaved;
    }

    private SavedTracksCollector CollectSavedTracks() => new(_services.Scanner);

    private bool _organizing;

    /// <summary>Si stanno spostando file: le scansioni delle cartelle modificate aspettano.</summary>
    public bool IsOrganizing
    {
        get => _organizing;
        set
        {
            _organizing = value;
            if (!value) _ = ScanPendingScopesAsync();
        }
    }

    /// <summary>Se l'opzione è attiva, sposta e rinomina i brani indicati secondo lo schema delle impostazioni.</summary>
    public async Task AutoOrganizeAsync(IReadOnlyList<Track> tracks)
    {
        var settings = _services.Settings;
        if (!settings.AutoOrganize || tracks.Count == 0 || _organizing || IsScanning) return;
        var pattern = string.IsNullOrWhiteSpace(settings.OrganizePattern) ? FileOrganizer.DefaultPattern : settings.OrganizePattern;
        var destination = settings.OrganizeDestination switch
        {
            "" => null,
            FileOrganizer.KeepFolder => FileOrganizer.KeepFolder,
            var d => _services.Paths.ToAbsolute(d),
        };
        var roots = settings.LibraryFolders.Select(_services.Paths.ToAbsolute).ToList();
        var playing = Player.CurrentTrack;
        // Le copie in memoria della libreria: così il nuovo percorso si vede subito.
        var current = _services.Library.GetMany(tracks.Select(t => t.Id)).Where(t => playing is null || t.Id != playing.Id).ToList();
        if (current.Count == 0) return;
        IsOrganizing = true;
        try
        {
            var organizer = new FileOrganizer(_services.Database, _services.Paths);
            var result = await Task.Run(() =>
            {
                var moves = organizer.Plan(current, pattern, roots, destination).Where(m => m.Changes).ToList();
                return moves.Count == 0 ? null : organizer.Execute(moves);
            });
            if (result is null) return;
            ScanStatus = $"Organizzati {result.Moved:N0} file"
                + (result.Errors.Count > 0 ? $", {result.Errors.Count:N0} non spostati ({result.Errors[0]})" : "");
            Refresh(keepGroup: true);
            Player.RefreshCurrentInfo();
        }
        catch (Exception ex)
        {
            ScanStatus = "Errore nell'organizzazione dei file: " + ex.Message;
        }
        finally
        {
            IsOrganizing = false;
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCancellation?.Cancel();

    // ---------- Volume uniforme ----------

    [ObservableProperty] public partial bool IsAnalyzing { get; set; }

    private CancellationTokenSource? _analysisCancellation;

    [RelayCommand]
    private void CancelAnalysis() => _analysisCancellation?.Cancel();

    /// <summary>Analizza il volume dei brani della libreria che non hanno ancora un valore.</summary>
    public Task AnalyzeMissingVolumeAsync() =>
        AnalyzeVolumeAsync(_services.Library.Snapshot().Where(t => t.TrackGain is null).ToList());

    /// <summary>Misura il volume (ReplayGain) dei brani indicati, in background.</summary>
    public async Task AnalyzeVolumeAsync(IReadOnlyList<Track> tracks)
    {
        if (IsAnalyzing || tracks.Count == 0) return;
        if (!_services.Player.Engine.IsAvailable)
        {
            ScanStatus = "Analisi del volume non disponibile: motore audio non caricato";
            return;
        }
        IsAnalyzing = true;
        _analysisCancellation = new CancellationTokenSource();
        var progress = new Progress<(int Done, int Total)>(p => ScanStatus = $"Analisi volume {p.Done:N0} di {p.Total:N0}");
        try
        {
            var analyzer = new VolumeAnalyzer(_services.Player.Engine, _services.Database, _services.Paths);
            var result = await analyzer.AnalyzeAsync(tracks, _services.Library.Snapshot(), progress, _analysisCancellation.Token);
            ScanStatus = (result.Cancelled ? "Analisi interrotta: " : "Volume analizzato: ")
                + $"{result.Analyzed:N0} brani, {result.AlbumsWithGain:N0} album"
                + (result.Failed > 0 ? $", {result.Failed:N0} non letti" : "");
        }
        catch (Exception ex)
        {
            ScanStatus = "Errore nell'analisi del volume: " + ex.Message;
        }
        finally
        {
            IsAnalyzing = false;
            _analysisCancellation = null;
        }
    }

    /// <summary>Dopo una modifica di tag o valutazione dalla finestra Proprietà.</summary>
    /// <param name="tagsChanged">Brani con i tag cambiati: con l'opzione attiva vengono riorganizzati.</param>
    public async void AfterTrackEdited(IReadOnlyList<Track>? tagsChanged = null)
    {
        Refresh(keepGroup: true);
        Player.RefreshCurrentInfo();
        RefreshSmartCounts();
        if (tagsChanged is { Count: > 0 }) await AutoOrganizeAsync(tagsChanged);
    }

    /// <summary>
    /// Elimina i file dei brani dal disco (nel Cestino quando Windows lo permette) e li toglie
    /// dalla libreria. Restituisce un messaggio d'errore o null.
    /// </summary>
    public string? DeleteFiles(IReadOnlyList<TrackRow> rows)
    {
        var deleted = new List<long>();
        var failed = 0;
        // Brani di MediaMonkey non trovati: non hanno un file, si tolgono solo dall'elenco.
        var notFound = rows.Where(r => r.Track.Id < 0).Select(r => r.Track.Id).ToList();
        if (notFound.Count > 0)
        {
            _services.Database.DeleteMediaMonkeyMissing(notFound);
            if (notFound.Count == rows.Count) Refresh(keepGroup: true);
        }
        foreach (var row in rows.Where(r => r.Track.Id >= 0))
        {
            var path = _services.Paths.ToAbsolute(row.Track.Path);
            try
            {
                if (File.Exists(path)) FileDeleter.Delete(path);
                deleted.Add(row.Track.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                failed++;
            }
        }
        if (deleted.Count > 0)
        {
            _services.Database.DeleteTracks(deleted);
            _services.Library.Remove(deleted);
            UpdateCounts();
            Refresh(keepGroup: true);
        }
        return failed == 0 ? null
            : $"{failed} file non eliminati: forse sono in riproduzione, in sola lettura o usati da un altro programma.";
    }

    public void ReloadAfterImport()
    {
        LoadPlaylists();
        UpdateCounts();
        Refresh(keepGroup: true);
    }

    public void OnSettingsChanged(bool foldersChanged)
    {
        _services.Player.Engine.Gapless = _services.Settings.Gapless;
        _services.Player.Engine.CrossfadeSeconds = _services.Settings.CrossfadeSeconds;
        _services.ApplyReplayGain();
        _services.SaveSettings();
        OnPropertyChanged(nameof(HasLibraryFolders));
        _services.UpdateWatcher();
        if (foldersChanged) _ = ScanAsync();
    }

    private static Geometry? Icon(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true ? value as Geometry : null;
}
