using CommunityToolkit.Mvvm.ComponentModel;
using MediaHippo.Core.Library;

namespace MediaHippo.App.ViewModels;

/// <summary>Una riga della tabella brani.</summary>
public sealed partial class TrackRow(Track track, int number) : ObservableObject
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

    public int Rating => Track.Rating;
    public string Stars => new string('★', Track.Rating);
    public string EmptyStars => new string('★', 5 - Track.Rating);

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    public void RefreshRating()
    {
        OnPropertyChanged(nameof(Rating));
        OnPropertyChanged(nameof(Stars));
        OnPropertyChanged(nameof(EmptyStars));
    }
}
