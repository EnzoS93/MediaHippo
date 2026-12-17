namespace MediaHippo.Core.Audio;

/// <summary>
/// Misura la loudness integrata (LUFS) secondo ITU-R BS.1770 / EBU R128: filtro K, blocchi da 400 ms
/// sovrapposti al 75%, soglia assoluta a -70 LUFS e soglia relativa a -10 LU. Misura anche il picco.
/// Si alimenta con campioni float intercalati; i blocchi restano disponibili per calcolare l'album.
/// </summary>
public sealed class LoudnessMeter
{
    /// <summary>Livello di riferimento di ReplayGain 2.0: guadagno = Riferimento − loudness.</summary>
    public const double ReferenceLufs = -18.0;

    private readonly int _channels;
    private readonly Biquad[] _shelf;
    private readonly Biquad[] _highPass;
    private readonly int _subBlockFrames;
    private readonly List<double> _subBlocks = [];
    private double _subBlockSum;
    private int _subBlockCount;
    private readonly List<double> _blocks = [];

    public LoudnessMeter(int sampleRate, int channels)
    {
        if (sampleRate <= 0 || channels <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _channels = channels;
        _shelf = new Biquad[channels];
        _highPass = new Biquad[channels];
        for (var c = 0; c < channels; c++)
        {
            _shelf[c] = Biquad.HighShelf(sampleRate);
            _highPass[c] = Biquad.HighPass(sampleRate);
        }
        _subBlockFrames = Math.Max(1, sampleRate / 10); // 100 ms
    }

    /// <summary>Picco assoluto dei campioni (1.0 = fondo scala).</summary>
    public double Peak { get; private set; }

    /// <summary>Energia media dei blocchi da 400 ms, per combinare più brani in un album.</summary>
    public IReadOnlyList<double> Blocks => _blocks;

    public void Add(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / _channels;
        for (var f = 0; f < frames; f++)
        {
            double energy = 0;
            for (var c = 0; c < _channels; c++)
            {
                double x = interleaved[f * _channels + c];
                var abs = Math.Abs(x);
                if (abs > Peak) Peak = abs;
                var y = _highPass[c].Process(_shelf[c].Process(x));
                // Pesi BS.1770: 1.0 per i canali frontali; il canale LFE (4° nel 5.1) non conta.
                if (_channels >= 6 && c == 3) continue;
                energy += (_channels >= 6 && c >= 4 ? 1.41 : 1.0) * y * y;
            }
            _subBlockSum += energy;
            if (++_subBlockCount < _subBlockFrames) continue;

            _subBlocks.Add(_subBlockSum / _subBlockFrames);
            _subBlockSum = 0;
            _subBlockCount = 0;
            var n = _subBlocks.Count;
            if (n >= 4)
                _blocks.Add((_subBlocks[n - 1] + _subBlocks[n - 2] + _subBlocks[n - 3] + _subBlocks[n - 4]) / 4);
        }
    }

    /// <summary>Loudness integrata in LUFS, o null se il brano è silenzioso o troppo corto.</summary>
    public double? IntegratedLoudness => Integrated(_blocks);

    /// <summary>Loudness integrata di un insieme di blocchi (per esempio tutti i brani di un album).</summary>
    public static double? Integrated(IEnumerable<double> blocks)
    {
        const double absoluteGate = -70;
        var aboveAbsolute = blocks.Where(z => Lufs(z) > absoluteGate).ToList();
        if (aboveAbsolute.Count == 0) return null;
        var relativeGate = Lufs(aboveAbsolute.Average()) - 10;
        var gated = aboveAbsolute.Where(z => Lufs(z) > relativeGate).ToList();
        return gated.Count == 0 ? null : Lufs(gated.Average());
    }

    private static double Lufs(double meanSquare) => meanSquare <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(meanSquare);

    /// <summary>Filtro biquadratico (forma diretta I) con i coefficienti del filtro K di BS.1770.</summary>
    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2;
        private double _x1, _x2, _y1, _y2;

        public static Biquad HighShelf(int fs)
        {
            const double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
            var k = Math.Tan(Math.PI * f0 / fs);
            var vh = Math.Pow(10, gain / 20);
            var vb = Math.Pow(vh, 0.4996667741545416);
            var a0 = 1 + k / q + k * k;
            return new Biquad
            {
                _b0 = (vh + vb * k / q + k * k) / a0,
                _b1 = 2 * (k * k - vh) / a0,
                _b2 = (vh - vb * k / q + k * k) / a0,
                _a1 = 2 * (k * k - 1) / a0,
                _a2 = (1 - k / q + k * k) / a0,
            };
        }

        public static Biquad HighPass(int fs)
        {
            const double f0 = 38.13547087602444, q = 0.5003270373238773;
            var k = Math.Tan(Math.PI * f0 / fs);
            var a0 = 1 + k / q + k * k;
            return new Biquad
            {
                _b0 = 1, _b1 = -2, _b2 = 1,
                _a1 = 2 * (k * k - 1) / a0,
                _a2 = (1 - k / q + k * k) / a0,
            };
        }

        public double Process(double x)
        {
            var y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }
    }
}
