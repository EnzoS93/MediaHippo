using CommunityToolkit.Mvvm.ComponentModel;
using MediaHippo.Core.Library;

namespace MediaHippo.App.ViewModels;

/// <summary>Una riga della tabella brani.</summary>
public sealed partial class TrackRow(Track track, int number, TrackSources? sources = null) : ObservableObject
{
    public Track Track { get; } = track;
    public int Number { get; } = number;
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string Genre => Track.Genre;
    public int Year => Track.Year;
    public int TrackNumber => Track.TrackNumber;
    public int DurationMs => Track.DurationMs;
    public string Duration => Track.DurationText;
    public int PlayCount => Track.PlayCount;
    public string Codec => Track.Codec;
    public string AlbumArtist => Track.AlbumArtist;
    public string YearText => Track.Year > 0 ? Track.Year.ToString() : "";
    public int Bitrate => Track.Bitrate;
    public string BitrateText => Track.Bitrate > 0 ? $"{Track.Bitrate} kbps" : "";
    public long FileSize => Track.FileSize;
    public string SizeText => Track.FileSize <= 0 ? ""
        : Track.FileSize >= 1L << 30 ? $"{Track.FileSize / (double)(1L << 30):0.00} GB"
        : $"{Track.FileSize / (double)(1L << 20):0.0} MB";

    /// <summary>Percorso completo del file su questo PC.</summary>
    public string FullPath => sources?.ToAbsolute(Track.Path) ?? Track.Path;
    public string FileName => System.IO.Path.GetFileName(FullPath);

    /// <summary>Cartella della libreria da cui viene il brano (utile con più percorsi musicali).</summary>
    public string Source => sources?.SourceOf(FullPath) ?? "";

    public int Rating => Track.Rating;

    /// <summary>Nel pannello Salute: che problema ha il brano.</summary>
    public string Note { get; init; } = "";

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    public void RefreshRating()
    {
        OnPropertyChanged(nameof(Rating));
    }
}
