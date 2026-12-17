namespace MediaHippo.Core.Library;

/// <summary>Un brano della libreria. Tenuto in memoria per tutta la libreria.</summary>
public sealed class Track
{
    public long Id { get; set; }

    /// <summary>Percorso in forma portatile (vedi PortablePaths).</summary>
    public string Path { get; set; } = "";

    public long FileSize { get; set; }
    public long ModifiedTicks { get; set; }

    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int Year { get; set; }
    public int TrackNumber { get; set; }
    public int DiscNumber { get; set; }
    public int DurationMs { get; set; }
    public int Bitrate { get; set; }
    public int SampleRate { get; set; }
    public string Codec { get; set; } = "";

    /// <summary>Voto in mezze stelle: 0 = nessun voto, 1 = mezza stella, 10 = cinque stelle.</summary>
    public int Rating { get; set; }
    public int PlayCount { get; set; }
    public long LastPlayedTicks { get; set; }
    public long AddedTicks { get; set; }
    public bool HasEmbeddedCover { get; set; }

    /// <summary>ReplayGain del brano in dB (null = non analizzato).</summary>
    public double? TrackGain { get; set; }

    /// <summary>ReplayGain dell'album in dB (null = non disponibile).</summary>
    public double? AlbumGain { get; set; }

    /// <summary>Picco del brano (1.0 = fondo scala), per evitare la distorsione quando si alza il volume.</summary>
    public double? Peak { get; set; }

    /// <summary>Artista dell'album se presente, altrimenti artista del brano.</summary>
    public string DisplayAlbumArtist => string.IsNullOrEmpty(AlbumArtist) ? Artist : AlbumArtist;

    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);

    public string DurationText => Duration.TotalHours >= 1
        ? Duration.ToString(@"h\:mm\:ss")
        : Duration.ToString(@"m\:ss");
}
