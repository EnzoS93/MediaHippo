using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;
using MediaHippo.Core.Online;

namespace MediaHippo.App.Views;

/// <summary>Riga dell'anteprima: brano locale a sinistra, come diventerà a destra.</summary>
public sealed record OnlineMatchRow(string Current, string File, string Proposed, string Detail, IBrush? ProposedBrush);

/// <summary>Cerca su MusicBrainz l'uscita dei brani selezionati e ne applica tag e copertina.</summary>
public partial class OnlineTagWindow : Window
{
    private readonly AppServices? _services;
    private readonly IReadOnlyList<Track> _tracks = [];
    private readonly MusicBrainzClient _client = new();
    private CancellationTokenSource? _cts;
    private OnlineRelease? _release;
    private byte[]? _cover;
    private List<(Track Local, OnlineTrack? Online)> _matches = [];
    private bool _working;

    public OnlineTagWindow() => InitializeComponent();

    public OnlineTagWindow(AppServices services, IReadOnlyList<Track> tracks) : this()
    {
        _services = services;
        _tracks = tracks;
        var single = tracks.Count == 1;
        HeaderTitle.Text = single ? $"Tag online per «{Display(tracks[0])}»" : $"Tag online per {tracks.Count:N0} brani";
        TitleBox.IsVisible = single;
        TitleBox.Text = single ? tracks[0].Title : "";
        ArtistBox.Text = Common(t => t.DisplayAlbumArtist) ?? Common(t => t.Artist) ?? "";
        AlbumBox.Text = Common(t => t.Album) ?? "";
        UseTitles.Content = single ? "Titolo" : "Titoli";
        Closing += (_, e) => e.Cancel = _working;
        Closed += (_, _) => { _cts?.Cancel(); _client.Dispose(); };
        Opened += (_, _) => OnSearchClick(null, new RoutedEventArgs());
    }

    /// <summary>Vero se almeno un file è stato modificato.</summary>
    public bool Saved { get; private set; }

    private string? Common(Func<Track, string> field)
    {
        var values = _tracks.Select(field).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return values.Count == 1 ? values[0] : null;
    }

    private static string Display(Track t) => t.Title.Length > 0 ? t.Title : Path.GetFileNameWithoutExtension(t.Path);

    private CancellationToken Restart()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private async void OnSearchClick(object? sender, RoutedEventArgs e)
    {
        var ct = Restart();
        ResultsList.ItemsSource = null;
        ClearPreview();
        StatusText.Text = "Ricerca in corso…";
        try
        {
            var title = TitleBox.IsVisible ? TitleBox.Text ?? "" : "";
            var artist = ArtistBox.Text ?? "";
            var album = AlbumBox.Text ?? "";
            // Con l'album noto la ricerca per album è la più precisa; quella per brano aggiunge le altre uscite.
            var results = new List<ReleaseCandidate>();
            if (album.Trim().Length > 0) results.AddRange(await _client.SearchReleasesAsync(album, artist, ct));
            if (title.Trim().Length > 0)
            {
                var byRecording = await _client.SearchByRecordingAsync(title, artist, album, ct);
                if (byRecording.Count == 0 && album.Trim().Length > 0)
                    byRecording = await _client.SearchByRecordingAsync(title, artist, "", ct);
                results.AddRange(byRecording.Where(r => results.All(x => x.Id != r.Id)));
            }
            // Più brani: prima le uscite con lo stesso numero di brani (o di più).
            if (_tracks.Count > 1)
                results = [.. results.OrderByDescending(r => r.Score >= 80 && r.TrackCount >= _tracks.Count).ThenByDescending(r => r.Score)];
            ResultsList.ItemsSource = results;
            StatusText.Text = results.Count == 0 ? "Nessun risultato: prova a togliere o cambiare qualche parola." : "";
            if (results.Count > 0) ResultsList.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = "Ricerca non riuscita: " + Friendly(ex);
        }
    }

    private async void OnResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not ReleaseCandidate candidate) return;
        var ct = Restart();
        ClearPreview();
        ReleaseTitle.Text = candidate.Title;
        ReleaseInfo.Text = "Caricamento dei brani…";
        try
        {
            var release = await _client.GetReleaseAsync(candidate.Id, ct);
            _release = release;
            ReleaseInfo.Text = string.Join(" · ", new[] { release.AlbumArtist, release.Year > 0 ? release.Year.ToString() : "", release.Genre,
                $"{release.Tracks.Count} brani" }.Where(s => s.Length > 0));
            _matches = ReleaseMatcher.Match(_tracks, release.Tracks);
            RefreshPreview();
            ApplyButton.IsEnabled = true;

            // La copertina è un di più: se non arriva, tag e anteprima restano validi.
            try
            {
                _cover = release.HasFrontCover ? await _client.GetFrontCoverAsync(release.Id, 500, ct) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _cover = null;
                StatusText.Text = "Copertina non scaricata: " + Friendly(ex);
            }
            UseCover.IsEnabled = UseFolderCover.IsEnabled = _cover is not null;
            if (_cover is null) UseCover.IsChecked = UseFolderCover.IsChecked = false;
            if (_cover is not null)
            {
                using var stream = new MemoryStream(_cover);
                CoverImage.Source = Bitmap.DecodeToWidth(stream, 264);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ReleaseInfo.Text = "Non riesco a caricare questa uscita: " + Friendly(ex);
        }
    }

    private void ClearPreview()
    {
        _release = null;
        _cover = null;
        _matches = [];
        CoverImage.Source = null;
        ReleaseTitle.Text = ReleaseInfo.Text = MatchSummary.Text = StatusText.Text = "";
        UseCover.IsChecked = true;
        MatchList.ItemsSource = null;
        ApplyButton.IsEnabled = false;
    }

    private void OnFieldsChanged(object? sender, RoutedEventArgs e) => RefreshPreview();

    private void RefreshPreview()
    {
        if (_release is null) return;
        var accent = Brush("MhAccentLight");
        var normal = Brush("MhText");
        MatchList.ItemsSource = _matches.Select(m =>
        {
            var tags = Proposed(m.Local, m.Online);
            var changed = !Same(m.Local, tags);
            var detail = m.Online is null
                ? "Nessun brano corrispondente: cambiano solo i dati dell'album"
                : string.Join(" · ", new[] { tags.Artist, tags.Album, tags.Year > 0 ? tags.Year.ToString() : "", tags.Genre }.Where(s => s.Length > 0));
            var number = tags.TrackNumber > 0 ? $"{tags.TrackNumber}. " : "";
            return new OnlineMatchRow(
                (m.Local.TrackNumber > 0 ? $"{m.Local.TrackNumber}. " : "") + Display(m.Local),
                Path.GetFileName(_services!.Paths.ToAbsolute(m.Local.Path)),
                number + tags.Title, detail, changed ? accent : normal);
        }).ToList();
        var matched = _matches.Count(m => m.Online is not null);
        MatchSummary.Text = $"{matched:N0} di {_matches.Count:N0} brani abbinati"
            + (matched < _matches.Count ? ". Quelli senza abbinamento ricevono solo album, anno, genere e copertina." : ".");
    }

    private IBrush? Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as IBrush : null;

    /// <summary>I tag che avrà il brano con i campi scelti.</summary>
    private TrackTags Proposed(Track t, OnlineTrack? o)
    {
        var r = _release!;
        var title = UseTitles.IsChecked == true && o is not null ? o.Title : t.Title;
        var artist = UseArtist.IsChecked == true && o is not null && o.Artist.Length > 0 ? o.Artist : t.Artist;
        var album = UseAlbum.IsChecked == true ? r.Title : t.Album;
        var albumArtist = UseAlbum.IsChecked == true || UseArtist.IsChecked == true ? r.AlbumArtist : t.AlbumArtist;
        var genre = UseGenre.IsChecked == true && r.Genre.Length > 0 ? r.Genre : t.Genre;
        var year = UseYear.IsChecked == true && r.Year > 0 ? r.Year : t.Year;
        var number = UseNumbers.IsChecked == true && o is not null ? o.Number : t.TrackNumber;
        var disc = UseNumbers.IsChecked == true && o is not null ? (r.Tracks.Select(x => x.Disc).Distinct().Count() > 1 ? o.Disc : t.DiscNumber) : t.DiscNumber;
        return new TrackTags(title, artist, albumArtist, album, genre, year, number, disc);
    }

    private static bool Same(Track t, TrackTags g) =>
        t.Title == g.Title && t.Artist == g.Artist && t.AlbumArtist == g.AlbumArtist && t.Album == g.Album
        && t.Genre == g.Genre && t.Year == g.Year && t.TrackNumber == g.TrackNumber && t.DiscNumber == g.DiscNumber;

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _release is null || _working) return;
        _working = true;
        ApplyButton.IsEnabled = CloseButton.IsEnabled = SearchButton.IsEnabled = false;
        var services = _services;
        var plan = _matches.Select(m => (m.Local, Tags: Proposed(m.Local, m.Online))).ToList();
        var cover = UseCover.IsChecked == true ? _cover : null;
        var folderCover = UseFolderCover.IsChecked == true ? _cover : null;
        var errors = new List<string>();
        var saved = 0;
        var progress = new Progress<int>(n => StatusText.Text = $"Salvataggio {n:N0} di {plan.Count:N0}…");
        await Task.Run(() =>
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < plan.Count; i++)
            {
                ((IProgress<int>)progress).Report(i + 1);
                var (track, tags) = plan[i];
                var path = services.Paths.ToAbsolute(track.Path);
                try
                {
                    if (cover is not null) TagWriter.WriteCover(path, cover);
                    if (!Same(track, tags) || cover is not null)
                    {
                        if (cover is not null) track.HasEmbeddedCover = true;
                        TagWriter.Save(track, path, tags, services.Database, services.Library);
                        saved++;
                    }
                    CoverLoader.Invalidate(path);
                    if (folderCover is not null && Path.GetDirectoryName(path) is { } dir && folders.Add(dir))
                        File.WriteAllBytes(Path.Combine(dir, "cover.jpg"), folderCover);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
                {
                    errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }
        });
        _working = false;
        Saved |= saved > 0;
        CloseButton.IsEnabled = SearchButton.IsEnabled = ApplyButton.IsEnabled = true;
        if (errors.Count == 0)
        {
            Close();
            return;
        }
        StatusText.Text = $"Salvati {saved:N0} brani. {errors.Count:N0} non modificati, per esempio {errors[0]}";
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => "connessione a Internet assente o sito non raggiungibile.",
        TaskCanceledException => "il sito non ha risposto in tempo.",
        _ => ex.Message,
    };

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
