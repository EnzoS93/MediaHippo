using System.Numerics;
using MediaHippo.Core.Library;

namespace MediaHippo.Core.Audio;

/// <summary>
/// Controlla se un file senza perdita lo è davvero. Si alimenta con campioni float intercalati e calcola
/// lo spettro medio: un taglio netto sotto i 20,5 kHz vuol dire che il file viene da un MP3 o AAC,
/// un taglio verso i 22 kHz in un file a 88,2 kHz o più che è un CD ricampionato. Per i file a 24 bit
/// controlla anche che gli 8 bit bassi non siano sempre a zero (un 16 bit allargato).
/// </summary>
public sealed class QualityProbe
{
    public const int FftSize = 4096;

    /// <summary>Calo minimo, in dB, perché un taglio conti come netto.</summary>
    public const double MinimumDropDb = 30;

    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly int _bits;
    private readonly double[] _window = new double[FftSize];
    private readonly double[] _power = new double[FftSize / 2];
    private readonly float[] _frame = new float[FftSize];
    private readonly Complex[] _fft = new Complex[FftSize];
    private int _filled;
    private long _samples;
    private long _below16Bit;
    private double _loudest;

    public QualityProbe(int sampleRate, int channels, int bits)
    {
        if (sampleRate <= 0 || channels <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _sampleRate = sampleRate;
        _channels = channels;
        _bits = bits;
        for (var i = 0; i < FftSize; i++) _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1));
    }

    /// <summary>Quanti blocchi di spettro sono stati sommati.</summary>
    public int Frames { get; private set; }

    public void Add(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / _channels;
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < _channels; c++)
            {
                var x = interleaved[f * _channels + c];
                sum += x;
                if (_bits > 16)
                {
                    _samples++;
                    var scaled = x * 32768.0;
                    if (scaled != Math.Floor(scaled)) _below16Bit++;
                }
                var abs = Math.Abs(x);
                if (abs > _loudest) _loudest = abs;
            }
            _frame[_filled++] = sum / _channels;
            if (_filled == FftSize)
            {
                Accumulate();
                _filled = 0;
            }
        }
    }

    private void Accumulate()
    {
        for (var i = 0; i < FftSize; i++) _fft[i] = new Complex(_frame[i] * _window[i], 0);
        Fft.Forward(_fft);
        for (var i = 0; i < _power.Length; i++)
        {
            var m = _fft[i].Magnitude;
            _power[i] += m * m;
        }
        Frames++;
    }

    /// <summary>Spettro medio in dB, un valore per ogni banda di frequenza (larga SampleRate / FftSize).</summary>
    public double[] SpectrumDb()
    {
        var db = new double[_power.Length];
        for (var i = 0; i < db.Length; i++) db[i] = 10 * Math.Log10(_power[i] / Math.Max(1, Frames) + 1e-20);
        return db;
    }

    /// <summary>Esito: null se il brano è troppo corto o silenzioso per dire qualcosa.</summary>
    public (AudioQuality Quality, int? CutoffHz)? Result()
    {
        if (Frames < 20 || _loudest < 0.01) return null;
        var cutoff = FindCutoff(SpectrumDb(), _sampleRate);
        if (cutoff is { } hz)
        {
            if (hz < 20_500) return (AudioQuality.FromLossy, hz);
            if (_sampleRate > 48_000 && hz < 24_500) return (AudioQuality.Upsampled, hz);
        }
        if (_bits > 16 && _samples > 0 && _below16Bit == 0) return (AudioQuality.Fake24Bit, cutoff);
        return (AudioQuality.Good, cutoff);
    }

    /// <summary>
    /// Cerca un taglio netto: il punto, sopra gli 11 kHz, in cui il livello medio scende di almeno
    /// <see cref="MinimumDropDb"/> dB nel giro di poche centinaia di Hz. Il calo dolce naturale degli acuti
    /// e il filtro vicino alla metà della frequenza di campionamento non contano.
    /// </summary>
    public static int? FindCutoff(double[] spectrumDb, int sampleRate)
    {
        var binHz = sampleRate / 2.0 / spectrumDb.Length;
        var nyquist = sampleRate / 2.0;
        var last = Math.Min(nyquist * 0.93, 30_000);
        double bestDrop = 0;
        int? best = null;
        for (var f = 11_000.0; f <= last; f += 50)
        {
            var below = Mean(spectrumDb, f - 1000, f - 150, binHz);
            var above = Mean(spectrumDb, f + 150, Math.Min(f + 1500, nyquist * 0.98), binHz);
            if (below is null || above is null) continue;
            var drop = below.Value - above.Value;
            if (drop > bestDrop)
            {
                bestDrop = drop;
                best = (int)(Math.Round(f / 100) * 100);
            }
        }
        return bestDrop >= MinimumDropDb ? best : null;
    }

    private static double? Mean(double[] db, double fromHz, double toHz, double binHz)
    {
        var from = Math.Max(0, (int)(fromHz / binHz));
        var to = Math.Min(db.Length - 1, (int)(toHz / binHz));
        if (to - from < 4) return null;
        double sum = 0;
        for (var i = from; i <= to; i++) sum += db[i];
        return sum / (to - from + 1);
    }
}

/// <summary>Trasformata di Fourier veloce (radice 2, sul posto).</summary>
public static class Fft
{
    public static void Forward(Complex[] data) => Transform(data, -1);

    public static void Inverse(Complex[] data)
    {
        Transform(data, 1);
        for (var i = 0; i < data.Length; i++) data[i] /= data.Length;
    }

    private static void Transform(Complex[] data, int sign)
    {
        var n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = sign * 2 * Math.PI / len;
            var wlen = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var k = 0; k < len / 2; k++)
                {
                    var u = data[i + k];
                    var v = data[i + k + len / 2] * w;
                    data[i + k] = u + v;
                    data[i + k + len / 2] = u - v;
                    w *= wlen;
                }
            }
        }
    }
}
