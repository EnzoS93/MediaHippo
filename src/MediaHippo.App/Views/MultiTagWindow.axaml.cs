using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;

namespace MediaHippo.App.Views;

/// <summary>
/// Modifica insieme i tag di più brani: un campo con lo stesso valore in tutti i brani
/// lo mostra, altrimenti resta vuoto con «valori diversi». Si salvano solo i campi cambiati.
/// </summary>
public partial class MultiTagWindow : Window
{
    private const string Mixed = "valori diversi";

    private readonly AppServices? _services;
    private readonly IReadOnlyList<Track> _tracks = [];
    private readonly Dictionary<TextBox, string> _initial = [];
    private int _rating;
    private bool _ratingChanged;
    private bool _saving;

    public MultiTagWindow() => InitializeComponent();

    public MultiTagWindow(AppServices services, IReadOnlyList<Track> tracks) : this()
    {
        _services = services;
        _tracks = tracks;
        HeaderTitle.Text = $"{tracks.Count:N0} brani selezionati";

        Fill(ArtistBox, t => t.Artist);
        Fill(AlbumArtistBox, t => t.AlbumArtist);
        Fill(AlbumBox, t => t.Album);
        Fill(GenreBox, t => t.Genre);
        Fill(YearBox, t => t.Year > 0 ? t.Year.ToString(CultureInfo.InvariantCulture) : "");
        Fill(DiscBox, t => t.DiscNumber > 0 ? t.DiscNumber.ToString(CultureInfo.InvariantCulture) : "");

        var ratings = tracks.Select(t => t.Rating).Distinct().ToList();
        _rating = ratings.Count == 1 ? ratings[0] : 0;
        RatingNote.Text = ratings.Count == 1 ? "" : Mixed;
        RefreshStars();

        Opened += (_, _) => ArtistBox.Focus();
        Closing += (_, e) => e.Cancel = _saving;
    }

    /// <summary>Vero se almeno un brano è stato modificato.</summary>
    public bool Saved { get; private set; }

    private void Fill(TextBox box, Func<Track, string> value)
    {
        var values = _tracks.Select(value).Distinct(StringComparer.Ordinal).Take(2).ToList();
        var common = values.Count == 1 ? values[0] : "";
        box.Text = common;
        if (values.Count > 1) box.PlaceholderText = Mixed;
        _initial[box] = common;
    }

    /// <summary>Il nuovo valore del campo, o null se l'utente non l'ha cambiato.</summary>
    private string? Changed(TextBox box)
    {
        var text = (box.Text ?? "").Trim();
        return text == _initial[box].Trim() ? null : text;
    }

    private void OnStarClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var value)) return;
        _rating = _rating == value ? 0 : value;
        _ratingChanged = true;
        RatingNote.Text = "";
        RefreshStars();
    }

    private void RefreshStars()
    {
        Button[] stars = [Star1, Star2, Star3, Star4, Star5];
        for (var i = 0; i < stars.Length; i++) stars[i].Classes.Set("on", i < _rating);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _saving) return;
        StatusText.Text = "";
        if (!TryNumber(Changed(YearBox), out var year) || !TryNumber(Changed(DiscBox), out var disc))
        {
            StatusText.Text = "Anno e disco devono essere numeri.";
            return;
        }

        var edit = new TagEdit(Changed(ArtistBox), Changed(AlbumArtistBox), Changed(AlbumBox), Changed(GenreBox),
            year, disc, NumberBox.IsChecked == true);

        if (_ratingChanged)
        {
            foreach (var track in _tracks) _services.Library.SetRating(track, _rating);
            Saved = true;
        }
        if (edit.IsEmpty)
        {
            Close();
            return;
        }

        _saving = true;
        SaveButton.IsEnabled = CancelButton.IsEnabled = false;
        var total = _tracks.Count;
        var progress = new Progress<int>(n => StatusText.Text = $"Salvataggio {n:N0} di {total:N0}…");
        var services = _services;
        var tracks = _tracks;
        TagEditResult result;
        try
        {
            result = await Task.Run(() => TagWriter.SaveMany(tracks, t => services.Paths.ToAbsolute(t.Path), edit,
                services.Database, services.Library, progress));
        }
        catch (Exception ex)
        {
            result = new TagEditResult(0, [(tracks[0], ex.Message)]);
        }
        _saving = false;
        Saved |= result.Saved > 0;

        if (result.Failed.Count == 0)
        {
            Close();
            return;
        }
        // Qualche file non si è potuto modificare: lo diciamo e lasciamo la finestra aperta.
        var first = result.Failed[0];
        StatusText.Text = $"Salvati {result.Saved:N0} brani. {result.Failed.Count:N0} non modificati, ad esempio " +
                          $"«{first.Track.Title}»: {first.Error}.";
        CancelButton.Content = "Chiudi";
        CancelButton.IsEnabled = true;
    }

    private static bool TryNumber(string? text, out int? value)
    {
        value = null;
        if (text is null) return true;
        if (text.Length == 0) { value = 0; return true; }
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 10000)
        {
            value = n;
            return true;
        }
        return false;
    }
}
