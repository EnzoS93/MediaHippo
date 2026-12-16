using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;

namespace MediaHippo.App.Views;

/// <summary>
/// Proprietà di un brano: tag modificabili (scritti nel file), valutazione,
/// dati del file e statistiche di ascolto.
/// </summary>
public partial class TrackPropertiesWindow : Window
{
    private readonly AppServices? _services;
    private readonly Track? _track;
    private int _rating;

    public TrackPropertiesWindow() => InitializeComponent();

    public TrackPropertiesWindow(AppServices services, Track track) : this()
    {
        _services = services;
        _track = track;
        _rating = track.Rating;

        HeaderTitle.Text = track.Title;
        HeaderSubtitle.Text = string.Join(" · ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrEmpty(s)));
        TitleBox.Text = track.Title;
        ArtistBox.Text = track.Artist;
        AlbumArtistBox.Text = track.AlbumArtist;
        AlbumBox.Text = track.Album;
        GenreBox.Text = track.Genre;
        YearBox.Text = track.Year > 0 ? track.Year.ToString(CultureInfo.InvariantCulture) : "";
        TrackBox.Text = track.TrackNumber > 0 ? track.TrackNumber.ToString(CultureInfo.InvariantCulture) : "";
        DiscBox.Text = track.DiscNumber > 0 ? track.DiscNumber.ToString(CultureInfo.InvariantCulture) : "";
        RefreshStars();
        FillInfo();
        Opened += async (_, _) =>
        {
            TitleBox.Focus();
            var cover = await CoverLoader.LoadAsync(AbsolutePath, 192);
            CoverImage.Source = cover;
            CoverIcon.IsVisible = cover is null;
        };
    }

    /// <summary>Vero se i tag o la valutazione sono stati salvati.</summary>
    public bool Saved { get; private set; }

    private string AbsolutePath => _services!.Paths.ToAbsolute(_track!.Path);

    private void FillInfo()
    {
        var t = _track!;
        var it = CultureInfo.GetCultureInfo("it-IT");
        Add("Percorso", AbsolutePath);
        Add("Formato", string.Join(" · ", new[]
        {
            t.Codec,
            t.Bitrate > 0 ? $"{t.Bitrate} kbps" : "",
            t.SampleRate > 0 ? $"{t.SampleRate / 1000.0:0.#} kHz" : "",
        }.Where(s => s.Length > 0)));
        Add("Durata", t.DurationText);
        Add("Dimensione", t.FileSize >= 1 << 20 ? $"{t.FileSize / 1048576.0:N1} MB".Replace('.', ',') : $"{t.FileSize / 1024.0:N0} KB");
        Add("Modificato", Date(t.ModifiedTicks));
        Add("Copertina", t.HasEmbeddedCover ? "Incorporata nel file" : "Non incorporata");
        Add("Ascolti", t.PlayCount.ToString("N0", it));
        Add("Ultimo ascolto", t.LastPlayedTicks > 0 ? Date(t.LastPlayedTicks) : "Mai");
        Add("In libreria dal", t.AddedTicks > 0 ? Date(t.AddedTicks) : "—");

        string Date(long utcTicks) => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("d MMMM yyyy, HH:mm", it);

        void Add(string label, string value)
        {
            var block = new StackPanel { Spacing = 1 };
            block.Children.Add(new TextBlock { Text = label, Classes = { "label" } });
            block.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(value) ? "—" : value, Classes = { "value" } });
            InfoPanel.Children.Add(block);
        }
    }

    private void OnStarClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var value)) return;
        _rating = _rating == value ? 0 : value;
        RefreshStars();
    }

    private void RefreshStars()
    {
        Button[] stars = [Star1, Star2, Star3, Star4, Star5];
        for (var i = 0; i < stars.Length; i++) stars[i].Classes.Set("on", i < _rating);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _track is null) return;
        ErrorText.Text = "";
        if (!TryNumber(YearBox.Text, out var year) || !TryNumber(TrackBox.Text, out var trackNo) || !TryNumber(DiscBox.Text, out var disc))
        {
            ErrorText.Text = "Anno, traccia e disco devono essere numeri.";
            return;
        }

        if (_rating != _track.Rating)
        {
            _services.Library.SetRating(_track, _rating);
            Saved = true;
        }

        var tags = new TrackTags(TitleBox.Text ?? "", ArtistBox.Text ?? "", AlbumArtistBox.Text ?? "",
            AlbumBox.Text ?? "", GenreBox.Text ?? "", year, trackNo, disc);
        if (TagsChanged(tags))
        {
            try
            {
                TagWriter.Save(_track, AbsolutePath, tags, _services.Database, _services.Library);
                Saved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorText.Text = "Non riesco a scrivere nel file: forse è in sola lettura o usato da un altro programma. " +
                                 (Saved ? "La valutazione è stata salvata." : "");
                return;
            }
            catch (Exception ex)
            {
                ErrorText.Text = "Non riesco a salvare i tag in questo file: " + ex.Message;
                return;
            }
        }
        Close();
    }

    private bool TagsChanged(TrackTags tags)
    {
        var t = _track!;
        return tags.Title.Trim() != t.Title || tags.Artist.Trim() != t.Artist || tags.AlbumArtist.Trim() != t.AlbumArtist
               || tags.Album.Trim() != t.Album || tags.Genre.Trim() != t.Genre || tags.Year != t.Year
               || tags.TrackNumber != t.TrackNumber || tags.DiscNumber != t.DiscNumber;
    }

    private static bool TryNumber(string? text, out int value)
    {
        value = 0;
        return string.IsNullOrWhiteSpace(text) || (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value < 10000);
    }
}
