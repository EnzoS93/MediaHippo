using MediaHippo.Core.Library;

namespace MediaHippo.Core.Playback;

/// <summary>Quale valore di volume uniforme usare.</summary>
public enum ReplayGainMode
{
    /// <summary>Nessuna correzione.</summary>
    Off,
    /// <summary>Ogni brano allo stesso volume (ideale per la riproduzione casuale).</summary>
    Track,
    /// <summary>Gli album restano coerenti al loro interno (ideale per ascoltare un disco intero).</summary>
    Album,
}

public static class ReplayGain
{
    /// <summary>
    /// Fattore di volume per un brano: 10^((guadagno + preamp)/20), limitato a 1/picco così il segnale non supera 0 dBFS.
    /// Senza valori analizzati restituisce 1 (o il preamp, se negativo, per non far sobbalzare i brani non analizzati).
    /// </summary>
    public static float Factor(Track track, ReplayGainMode mode, double preampDb)
    {
        if (mode == ReplayGainMode.Off) return 1f;
        var gain = mode == ReplayGainMode.Album ? track.AlbumGain ?? track.TrackGain : track.TrackGain ?? track.AlbumGain;
        if (gain is null) return 1f;
        var factor = Math.Pow(10, (gain.Value + preampDb) / 20);
        if (track.Peak is > 0 and var peak && factor * peak > 1) factor = 1 / peak;
        return (float)Math.Clamp(factor, 0.01, 15.85);
    }
}
