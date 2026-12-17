using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static MediaHippo.Core.Audio.BassNative;

namespace MediaHippo.Core.Audio;

/// <summary>
/// Motore audio basato su BASS. Ogni brano è un canale di decodifica dentro un mixer:
/// quando il brano finisce, il successivo viene aggiunto al mixer nello stesso istante
/// (sincronizzazione "mixtime"), così il passaggio è gapless.
/// </summary>
public sealed unsafe class BassAudioEngine : IAudioEngine
{
    private static BassAudioEngine? _instance;

    private readonly Lock _gate = new();
    private int _mixer;
    private int _mixerFreq;
    private int _mixerChans;
    private int _current;
    /// <summary>Il brano che sta sfumando durante una dissolvenza (0 se nessuno).</summary>
    private int _fading;
    private double _volume = 0.8;

    public BassAudioEngine(string appDirectory)
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(BassAudioEngine).Assembly, (name, _, _) =>
            {
                foreach (var candidate in CandidateFiles(appDirectory, name))
                    if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                        return handle;
                return 0;
            });
        }
        catch (InvalidOperationException)
        {
            // Resolver già impostato: succede solo se si creano più motori nello stesso processo.
        }

        try
        {
            if (!Init(-1, 48000, 0, 0, 0) && ErrorGetCode() != BASS_ERROR_ALREADY)
            {
                UnavailableReason = $"Impossibile aprire il dispositivo audio (errore BASS {ErrorGetCode()}).";
                return;
            }
            LoadPlugins(appDirectory);
            IsAvailable = true;
            _instance = this;
        }
        catch (DllNotFoundException)
        {
            UnavailableReason = "Librerie audio BASS non trovate. Esegui tools/get-bass.ps1 e copia le DLL accanto a MediaHippo.exe.";
        }
        catch (EntryPointNotFoundException)
        {
            UnavailableReason = "Versione delle librerie BASS non compatibile.";
        }
    }

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public bool Gapless { get; set; } = true;
    public double CrossfadeSeconds { get; set; }
    public Func<string, float>? GainProvider { get; set; }
    public Func<string?>? NextTrackProvider { get; set; }

    public event Action<string?>? AdvancedToNext;
    public event Action<string, string>? PlaybackFailed;
    public event Action? SourceEndedWithoutGapless;

    public PlaybackState State
    {
        get
        {
            if (!IsAvailable || _mixer == 0 || _current == 0) return PlaybackState.Stopped;
            return ChannelIsActive(_mixer) switch
            {
                BASS_ACTIVE_PAUSED => PlaybackState.Paused,
                BASS_ACTIVE_STOPPED => PlaybackState.Stopped,
                _ => PlaybackState.Playing,
            };
        }
    }

    public TimeSpan Position
    {
        get
        {
            var source = _current;
            if (source == 0) return TimeSpan.Zero;
            var bytes = MixerChannelGetPosition(source, BASS_POS_BYTE);
            return bytes < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(ChannelBytes2Seconds(source, bytes));
        }
    }

    public TimeSpan Duration
    {
        get
        {
            var source = _current;
            if (source == 0) return TimeSpan.Zero;
            var bytes = ChannelGetLength(source, BASS_POS_BYTE);
            return bytes < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(ChannelBytes2Seconds(source, bytes));
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_mixer != 0) ChannelSetAttribute(_mixer, BASS_ATTRIB_VOL, (float)_volume);
        }
    }

    public bool Play(string absolutePath)
    {
        if (!IsAvailable) return false;
        lock (_gate)
        {
            var source = OpenSource(absolutePath);
            if (source == 0) return false;

            ChannelGetInfo(source, out var info);
            EnsureMixer(info.Freq, info.Chans);

            ChannelStop(_mixer);
            RemoveSources();

            AttachSource(source);
            MixerChannelSetPosition(source, 0, BASS_POS_BYTE | BASS_POS_MIXER_RESET);
            ChannelPlay(_mixer, restart: true);
            return true;
        }
    }

    public void Pause()
    {
        if (_mixer != 0) ChannelPause(_mixer);
    }

    public void Resume()
    {
        if (_mixer != 0) ChannelPlay(_mixer, restart: false);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_mixer != 0) ChannelStop(_mixer);
            RemoveSources();
        }
    }

    public void Seek(TimeSpan position)
    {
        var source = _current;
        if (source == 0) return;
        var bytes = ChannelSeconds2Bytes(source, Math.Max(0, position.TotalSeconds));
        MixerChannelSetPosition(source, bytes, BASS_POS_BYTE | BASS_POS_MIXER_RESET);
    }

    /// <summary>Toglie dal mixer il brano corrente e quello che sta sfumando.</summary>
    private void RemoveSources()
    {
        foreach (var source in new[] { _current, _fading })
        {
            if (source == 0) continue;
            MixerChannelRemove(source);
            StreamFree(source);
        }
        _current = 0;
        _fading = 0;
    }

    private int OpenSource(string absolutePath)
    {
        var source = StreamCreateFile(false, absolutePath, 0, 0,
            BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_ASYNCFILE | BASS_UNICODE);
        if (source == 0)
        {
            PlaybackFailed?.Invoke(absolutePath, OpenErrorText(ErrorGetCode(), absolutePath));
            return 0;
        }
        // Volume uniforme: il guadagno va nei dati del brano, così vale anche dentro il mixer e nelle dissolvenze.
        var gain = GainProvider?.Invoke(absolutePath) ?? 1f;
        if (Math.Abs(gain - 1f) > 0.001f) ChannelSetAttribute(source, BASS_ATTRIB_VOLDSP, gain);
        return source;
    }

    private void EnsureMixer(int freq, int chans)
    {
        if (freq <= 0) freq = 44100;
        if (chans <= 0) chans = 2;
        if (_mixer != 0 && freq == _mixerFreq && chans == _mixerChans) return;
        if (_mixer != 0) StreamFree(_mixer);
        _mixer = MixerStreamCreate(freq, chans, BASS_SAMPLE_FLOAT | BASS_MIXER_NONSTOP);
        _mixerFreq = freq;
        _mixerChans = chans;
        ChannelSetAttribute(_mixer, BASS_ATTRIB_VOL, (float)_volume);
        _eqFx = [];
        _preampFx = 0;
        ApplyEqualizer();
    }

    // ---------- Equalizzatore ----------

    private double[]? _eqGains;
    private int[] _eqFx = [];
    private int _preampFx;

    public void SetEqualizer(IReadOnlyList<double>? gainsDb)
    {
        lock (_gate)
        {
            _eqGains = gainsDb is null ? null : [.. gainsDb];
            ApplyEqualizer();
        }
    }

    /// <summary>Sul mixer: un filtro per banda e, prima, un'attenuazione pari alla banda più alta per non distorcere.</summary>
    private void ApplyEqualizer()
    {
        if (_mixer == 0) return;
        if (_eqGains is null || _eqGains.All(g => Math.Abs(g) < 0.05))
        {
            foreach (var fx in _eqFx) ChannelRemoveFX(_mixer, fx);
            if (_preampFx != 0) ChannelRemoveFX(_mixer, _preampFx);
            _eqFx = [];
            _preampFx = 0;
            return;
        }
        if (_eqFx.Length != Equalizer.Frequencies.Count)
        {
            foreach (var fx in _eqFx) ChannelRemoveFX(_mixer, fx);
            if (_preampFx == 0) _preampFx = ChannelSetFX(_mixer, BASS_FX_VOLUME, 10);
            _eqFx = Equalizer.Frequencies.Select(_ => ChannelSetFX(_mixer, BASS_FX_DX8_PARAMEQ, 5)).ToArray();
        }
        for (var i = 0; i < _eqFx.Length; i++)
        {
            if (_eqFx[i] == 0) continue;
            var band = new BASS_DX8_PARAMEQ
            {
                Center = (float)Math.Min(Equalizer.Frequencies[i], _mixerFreq / 2.2),
                Bandwidth = 12f, // un'ottava: bande vicine si raccordano senza buchi
                Gain = (float)Math.Clamp(i < _eqGains.Length ? _eqGains[i] : 0, -15, 15),
            };
            FXSetParameters(_eqFx[i], &band);
        }
        if (_preampFx != 0)
        {
            var preamp = (float)Math.Pow(10, Equalizer.Preamp(_eqGains) / 20);
            var volume = new BASS_FX_VOLUME_PARAM { Target = preamp, Current = preamp, Time = 0, Curve = 0 };
            FXSetParameters(_preampFx, &volume);
        }
    }

    private void AttachSource(int source)
    {
        MixerStreamAddChannel(_mixer, source, BASS_MIXER_CHAN_BUFFER | BASS_MIXER_CHAN_NORAMPIN | BASS_STREAM_AUTOFREE);
        ChannelSetSync(source, BASS_SYNC_END | BASS_SYNC_MIXTIME, 0, &OnSourceEnded, 0);
        _current = source;

        // Dissolvenza: un segnale a "durata meno dissolvenza" fa partire il brano successivo sopra la coda di questo.
        var fade = CrossfadeSeconds;
        if (fade <= 0) return;
        var length = ChannelGetLength(source, BASS_POS_BYTE);
        var fadeBytes = ChannelSeconds2Bytes(source, fade);
        if (length <= 0 || fadeBytes <= 0 || length < fadeBytes * 3) return; // brani troppo corti: niente dissolvenza
        ChannelSetSync(source, BASS_SYNC_POS | BASS_SYNC_MIXTIME, length - fadeBytes, &OnFadePoint, 0);
    }

    /// <summary>Gira sul thread del mixer: aggancia il successivo e incrocia i volumi dei due brani.</summary>
    private void HandleFadePoint(int fadingSource)
    {
        string? nextPath;
        lock (_gate)
        {
            if (fadingSource != _current || _mixer == 0) return;
            nextPath = NextTrackProvider?.Invoke();
            if (nextPath is null) return; // fine coda: il brano finisce normalmente
            var next = OpenSource(nextPath);
            if (next == 0) return;

            var fadeBytes = ChannelSeconds2Bytes(_mixer, CrossfadeSeconds);
            var fadeOut = stackalloc BASS_MIXER_NODE[2];
            fadeOut[0] = new BASS_MIXER_NODE { Pos = 0, Value = 1 };
            fadeOut[1] = new BASS_MIXER_NODE { Pos = fadeBytes, Value = 0 };
            MixerChannelSetEnvelope(fadingSource, BASS_MIXER_ENV_VOL, fadeOut, 2);
            MixerChannelSetEnvelopePos(fadingSource, BASS_MIXER_ENV_VOL, 0);
            _fading = fadingSource;

            AttachSource(next); // da qui il brano "corrente" è il nuovo; il vecchio si libera da solo alla fine
            var fadeIn = stackalloc BASS_MIXER_NODE[2];
            fadeIn[0] = new BASS_MIXER_NODE { Pos = 0, Value = 0 };
            fadeIn[1] = new BASS_MIXER_NODE { Pos = fadeBytes, Value = 1 };
            MixerChannelSetEnvelope(next, BASS_MIXER_ENV_VOL, fadeIn, 2);
            MixerChannelSetEnvelopePos(next, BASS_MIXER_ENV_VOL, 0);
        }
        AdvancedToNext?.Invoke(nextPath);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnFadePoint(int handle, int channel, int data, nint user)
    {
        try
        {
            _instance?.HandleFadePoint(channel);
        }
        catch
        {
            // Nessuna eccezione deve tornare nel codice nativo.
        }
    }

    /// <summary>Gira sul thread del mixer: aggancia subito il brano successivo.</summary>
    private void HandleSourceEnded(int endedSource)
    {
        string? nextPath = null;
        lock (_gate)
        {
            if (endedSource == _fading) _fading = 0;
            if (endedSource != _current) return;
            _current = 0;
            if (Gapless)
            {
                nextPath = NextTrackProvider?.Invoke();
                var next = nextPath is null ? 0 : OpenSource(nextPath);
                if (next != 0) AttachSource(next);
                else nextPath = null;
            }
        }
        // Con gapless il brano è già agganciato; senza gapless (o a fine coda) è il player a decidere.
        if (Gapless) AdvancedToNext?.Invoke(nextPath);
        else SourceEndedWithoutGapless?.Invoke();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnSourceEnded(int handle, int channel, int data, nint user)
    {
        try
        {
            _instance?.HandleSourceEnded(channel);
        }
        catch
        {
            // Nessuna eccezione deve tornare nel codice nativo.
        }
    }

    public LoudnessMeter? Analyze(string absolutePath, CancellationToken cancellation)
    {
        if (!IsAvailable) return null;
        var stream = StreamCreateFile(false, absolutePath, 0, 0, BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_UNICODE);
        if (stream == 0) return null;
        try
        {
            ChannelGetInfo(stream, out var info);
            if (info.Freq <= 0 || info.Chans <= 0) return null;
            var meter = new LoudnessMeter(info.Freq, info.Chans);
            var buffer = new float[16384 * info.Chans];
            fixed (float* p = buffer)
            {
                while (!cancellation.IsCancellationRequested)
                {
                    var bytes = ChannelGetData(stream, p, buffer.Length * sizeof(float));
                    if (bytes <= 0) break;
                    meter.Add(new ReadOnlySpan<float>(p, bytes / sizeof(float)));
                }
            }
            return cancellation.IsCancellationRequested ? null : meter;
        }
        finally
        {
            StreamFree(stream);
        }
    }

    public QualityProbe? ProbeQuality(string absolutePath, CancellationToken cancellation)
    {
        if (!IsAvailable) return null;
        var stream = StreamCreateFile(false, absolutePath, 0, 0, BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_UNICODE);
        if (stream == 0) return null;
        try
        {
            ChannelGetInfo(stream, out var info);
            if (info.Freq <= 0 || info.Chans <= 0) return null;
            var bits = info.OrigRes & 0xFFFF;
            if ((info.OrigRes & 0x10000) != 0) bits = 32; // campioni float: niente controllo dei 24 bit
            var probe = new QualityProbe(info.Freq, info.Chans, bits is > 16 and <= 24 ? bits : 16);

            // Un pezzo dal centro basta, e sulla SD legge molto meno.
            var length = ChannelGetLength(stream, BASS_POS_BYTE);
            if (length > 0 && ChannelBytes2Seconds(stream, length) > 60)
                ChannelSetPosition(stream, length / 3 / (4 * info.Chans) * (4 * info.Chans), BASS_POS_BYTE);
            var remaining = (long)info.Freq * info.Chans * 30;
            var buffer = new float[16384 * info.Chans];
            fixed (float* p = buffer)
            {
                while (remaining > 0 && !cancellation.IsCancellationRequested)
                {
                    var want = (int)Math.Min(buffer.Length, remaining);
                    var bytes = ChannelGetData(stream, p, want * sizeof(float));
                    if (bytes <= 0) break;
                    probe.Add(new ReadOnlySpan<float>(p, bytes / sizeof(float)));
                    remaining -= bytes / sizeof(float);
                }
            }
            return cancellation.IsCancellationRequested ? null : probe;
        }
        finally
        {
            StreamFree(stream);
        }
    }

    /// <summary>Motivo leggibile per cui un file non si apre.</summary>
    private static string OpenErrorText(int code, string absolutePath) => code switch
    {
        2 when !File.Exists(absolutePath) => "Il file non c'è più",
        2 => "Il file non si apre (forse è usato da un altro programma)",
        41 => "Formato non riconosciuto o file danneggiato",
        44 => "Manca il decodificatore per questo formato",
        _ => $"Il file non si apre (errore BASS {code})",
    };

    private static void LoadPlugins(string appDirectory)
    {
        var folders = new[] { appDirectory, Path.Combine(appDirectory, "native") };
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(folder, OperatingSystem.IsWindows() ? "bass*.dll" : "libbass*.so"))
            {
                var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                if (name is "bass" or "bassmix" or "libbass" or "libbassmix") continue;
                PluginLoad(file, BASS_UNICODE);
            }
        }
    }

    private static IEnumerable<string> CandidateFiles(string appDirectory, string name)
    {
        var fileName = OperatingSystem.IsWindows() ? name + ".dll" : "lib" + name + ".so";
        yield return Path.Combine(appDirectory, fileName);
        yield return Path.Combine(appDirectory, "native", fileName);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!IsAvailable) return;
            Stop();
            if (_mixer != 0) StreamFree(_mixer);
            _mixer = 0;
            Free();
            if (_instance == this) _instance = null;
        }
    }
}
