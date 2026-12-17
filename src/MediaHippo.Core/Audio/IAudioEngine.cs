namespace MediaHippo.Core.Audio;

public enum PlaybackState
{
    Stopped,
    Playing,
    Paused,
}

public interface IAudioEngine : IDisposable
{
    /// <summary>Vero se il motore audio è pronto (DLL trovate e dispositivo aperto).</summary>
    bool IsAvailable { get; }

    /// <summary>Messaggio leggibile se il motore non è disponibile.</summary>
    string? UnavailableReason { get; }

    PlaybackState State { get; }

    /// <summary>Posizione nel brano corrente.</summary>
    TimeSpan Position { get; }

    /// <summary>Durata del brano corrente.</summary>
    TimeSpan Duration { get; }

    /// <summary>Volume 0–1.</summary>
    double Volume { get; set; }

    /// <summary>Se vero, il brano successivo viene agganciato senza pause (gapless).</summary>
    bool Gapless { get; set; }

    /// <summary>
    /// Secondi di dissolvenza incrociata nel passaggio automatico al brano successivo (0 = spenta).
    /// Vale per il brano che parte dopo la modifica.
    /// </summary>
    double CrossfadeSeconds { get; set; }

    /// <summary>
    /// Fattore di volume (1 = invariato) da applicare a un file quando viene aperto: serve al volume uniforme.
    /// Viene chiamato anche dal thread audio.
    /// </summary>
    Func<string, float>? GainProvider { get; set; }

    /// <summary>
    /// Equalizzatore: guadagno in dB per ogni banda di <see cref="Equalizer.Frequencies"/>, null = spento.
    /// </summary>
    void SetEqualizer(IReadOnlyList<double>? gainsDb) { }

    /// <summary>
    /// Decodifica tutto il file e ne misura loudness e picco, senza riprodurlo. Null se non si può aprire.
    /// </summary>
    LoudnessMeter? Analyze(string absolutePath, CancellationToken cancellation) => null;

    /// <summary>
    /// Ascolta 30 secondi a partire da un terzo del brano e dice se il file senza perdita è autentico.
    /// Null se non si può aprire o se il brano non dice abbastanza (troppo corto o silenzioso).
    /// </summary>
    QualityProbe? ProbeQuality(string absolutePath, CancellationToken cancellation) => null;

    /// <summary>
    /// Chiamato dal motore quando sta per finire il brano corrente: deve restituire
    /// il percorso assoluto del successivo, o null per fermarsi.
    /// </summary>
    Func<string?>? NextTrackProvider { get; set; }

    /// <summary>
    /// Il motore è passato da solo al brano successivo (gapless). L'argomento è il percorso, o null se la coda è finita.
    /// Può essere chiamato da un thread audio.
    /// </summary>
    event Action<string?>? AdvancedToNext;

    /// <summary>Con gapless spento: il brano è finito e il player deve avviare il successivo.</summary>
    event Action? SourceEndedWithoutGapless;

    /// <summary>Un file non è stato aperto. Può essere chiamato da un thread audio.</summary>
    event Action<string, string>? PlaybackFailed;

    bool Play(string absolutePath);
    void Pause();
    void Resume();
    void Stop();
    void Seek(TimeSpan position);
}
