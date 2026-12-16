using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaHippo.App.Services;
using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Playback;

namespace MediaHippo.App.ViewModels;

/// <summary>Barra di trasporto e pannello "In riproduzione".</summary>
public sealed partial class PlayerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _timer;
    private bool _updatingPosition;

    public PlayerViewModel(AppServices services)
    {
        _services = services;
        Volume = services.Settings.Volume * 100;
        _services.Player.CurrentChanged += track => Dispatcher.UIThread.Post(() => OnCurrentChanged(track));
        _services.Player.Error += message => Dispatcher.UIThread.Post(() => LastError = message);
        _services.Player.Queue.Changed += () => Dispatcher.UIThread.Post(RefreshQueue);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();

        if (!services.Player.Engine.IsAvailable)
            LastError = services.Player.Engine.UnavailableReason;
    }

    public event Action<Track?>? CurrentTrackChanged;

    public ObservableCollection<QueueItem> UpNext { get; } = [];

    [ObservableProperty] public partial Track? CurrentTrack { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "Nessun brano";
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial string ArtistAndAlbum { get; set; } = "";
    [ObservableProperty] public partial string FormatInfo { get; set; } = "";
    [ObservableProperty] public partial Bitmap? Cover { get; set; }
    [ObservableProperty] public partial bool HasCover { get; set; }
    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial double PositionSeconds { get; set; }
    [ObservableProperty] public partial double DurationSeconds { get; set; } = 1;
    [ObservableProperty] public partial string PositionText { get; set; } = "0:00";
    [ObservableProperty] public partial string DurationText { get; set; } = "0:00";
    [ObservableProperty] public partial double Volume { get; set; }
    [ObservableProperty] public partial bool Shuffle { get; set; }
    [ObservableProperty] public partial RepeatMode Repeat { get; set; }
    [ObservableProperty] public partial string? LastError { get; set; }

    public bool HasTrack => CurrentTrack is not null;
    public bool Star1 => (CurrentTrack?.Rating ?? 0) >= 1;
    public bool Star2 => (CurrentTrack?.Rating ?? 0) >= 2;
    public bool Star3 => (CurrentTrack?.Rating ?? 0) >= 3;
    public bool Star4 => (CurrentTrack?.Rating ?? 0) >= 4;
    public bool Star5 => (CurrentTrack?.Rating ?? 0) >= 5;

    /// <summary>La valutazione del brano corrente è cambiata dalla barra di trasporto.</summary>
    public event Action<Track>? RatingChanged;

    partial void OnCurrentTrackChanged(Track? value)
    {
        OnPropertyChanged(nameof(HasTrack));
        RefreshStars();
    }

    public void RefreshStars()
    {
        OnPropertyChanged(nameof(Star1));
        OnPropertyChanged(nameof(Star2));
        OnPropertyChanged(nameof(Star3));
        OnPropertyChanged(nameof(Star4));
        OnPropertyChanged(nameof(Star5));
    }

    /// <summary>Clic sulla stella N: imposta N stelle; un secondo clic sulla stessa stella toglie la valutazione.</summary>
    [RelayCommand]
    private void Rate(string? stars)
    {
        if (CurrentTrack is not { } track || !int.TryParse(stars, out var value)) return;
        _services.Library.SetRating(track, track.Rating == value ? 0 : value);
        RefreshStars();
        RatingChanged?.Invoke(track);
    }

    public bool IsRepeatOn => Repeat != RepeatMode.Off;
    public bool IsRepeatOne => Repeat == RepeatMode.One;

    partial void OnVolumeChanged(double value)
    {
        _services.Player.Engine.Volume = value / 100.0;
        _services.Settings.Volume = value / 100.0;
    }

    partial void OnShuffleChanged(bool value) => _services.Player.Queue.Shuffle = value;

    partial void OnRepeatChanged(RepeatMode value)
    {
        _services.Player.Queue.Repeat = value;
        OnPropertyChanged(nameof(IsRepeatOn));
        OnPropertyChanged(nameof(IsRepeatOne));
    }

    partial void OnPositionSecondsChanged(double value)
    {
        PositionText = Format(TimeSpan.FromSeconds(value));
        if (!_updatingPosition) _services.Player.Engine.Seek(TimeSpan.FromSeconds(value));
    }

    [RelayCommand]
    private void TogglePlay()
    {
        _services.Player.TogglePause();
        Tick();
    }

    [RelayCommand]
    private void Next() => Task.Run(_services.Player.Next);

    [RelayCommand]
    private void Previous() => Task.Run(_services.Player.Previous);

    [RelayCommand]
    private void ToggleShuffle() => Shuffle = !Shuffle;

    [RelayCommand]
    private void CycleRepeat() => Repeat = Repeat switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    };

    [RelayCommand]
    private void PlayQueueItem(QueueItem? item)
    {
        if (item is not null) Task.Run(() => _services.Player.PlayQueueItem(item.Index));
    }

    private void Tick()
    {
        var engine = _services.Player.Engine;
        IsPlaying = engine.State == PlaybackState.Playing;
        var duration = engine.Duration;
        _updatingPosition = true;
        try
        {
            if (duration > TimeSpan.Zero)
            {
                DurationSeconds = duration.TotalSeconds;
                DurationText = Format(duration);
            }
            PositionSeconds = Math.Min(engine.Position.TotalSeconds, DurationSeconds);
        }
        finally
        {
            _updatingPosition = false;
        }
    }

    private async void OnCurrentChanged(Track? track)
    {
        CurrentTrack = track;
        CurrentTrackChanged?.Invoke(track);
        RefreshQueue();
        if (track is null)
        {
            Title = "Nessun brano";
            Artist = ArtistAndAlbum = FormatInfo = "";
            Cover = null;
            HasCover = false;
            return;
        }

        Title = track.Title;
        Artist = track.Artist;
        ArtistAndAlbum = string.IsNullOrEmpty(track.Album) ? track.Artist : $"{track.Artist} · {track.Album}";
        FormatInfo = BuildFormatInfo(track);
        DurationSeconds = Math.Max(1, track.DurationMs / 1000.0);
        DurationText = track.DurationText;

        var cover = await CoverLoader.LoadAsync(_services.Paths.ToAbsolute(track.Path), 504);
        if (CurrentTrack == track)
        {
            Cover = cover;
            HasCover = cover is not null;
        }
    }

    /// <summary>Ricarica titolo, artista e stelle del brano corrente (dopo una modifica dei tag).</summary>
    public void RefreshCurrentInfo()
    {
        if (CurrentTrack is not { } track) return;
        Title = track.Title;
        Artist = track.Artist;
        ArtistAndAlbum = string.IsNullOrEmpty(track.Album) ? track.Artist : $"{track.Artist} · {track.Album}";
        RefreshStars();
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        UpNext.Clear();
        var queue = _services.Player.Queue;
        var items = queue.Items;
        foreach (var i in queue.Upcoming(30))
            UpNext.Add(new QueueItem(i, items[i].Title, items[i].Artist, items[i].DurationText));
    }

    private static string BuildFormatInfo(Track t)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(t.Codec)) parts.Add(t.Codec);
        if (t.SampleRate > 0) parts.Add($"{t.SampleRate / 1000.0:0.#} kHz");
        if (t.Bitrate > 0) parts.Add($"{t.Bitrate} kbps");
        return string.Join(" · ", parts);
    }

    internal static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}
