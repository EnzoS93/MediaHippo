namespace MediaHippo.Core.Audio;

/// <summary>Bande e preset dell'equalizzatore a 10 bande.</summary>
public static class Equalizer
{
    /// <summary>Frequenze centrali delle bande, in Hz (un'ottava l'una dall'altra).</summary>
    public static readonly IReadOnlyList<double> Frequencies = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public const double MaxGain = 12;

    /// <summary>Etichette brevi delle bande, per l'interfaccia.</summary>
    public static readonly IReadOnlyList<string> Labels = ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];

    public static readonly IReadOnlyList<(string Name, double[] Gains)> Presets =
    [
        ("Piatto", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ("Rock", [5, 4, 3, 1, -1, -1, 1, 3, 4, 5]),
        ("Pop", [-1, 1, 3, 4, 3, 0, -1, -1, 1, 2]),
        ("Jazz", [3, 2, 1, 2, -1, -1, 0, 1, 2, 3]),
        ("Classica", [4, 3, 2, 1, -1, -1, 0, 2, 3, 4]),
        ("Elettronica", [5, 4, 1, 0, -2, 1, 0, 1, 4, 5]),
        ("Hip hop", [5, 4, 1, 3, -1, -1, 1, -1, 2, 3]),
        ("Più bassi", [6, 5, 4, 2, 0, 0, 0, 0, 0, 0]),
        ("Più acuti", [0, 0, 0, 0, 0, 1, 2, 4, 5, 6]),
        ("Voce", [-2, -1, 0, 2, 4, 4, 3, 1, 0, -1]),
        ("Volume basso", [5, 4, 2, 0, -1, -1, 0, 2, 4, 5]),
    ];

    /// <summary>Attenuazione (dB, ≤ 0) da applicare prima dei filtri perché le bande alzate non distorcano.</summary>
    public static double Preamp(IReadOnlyList<double> gains) => -Math.Max(0, gains.Count == 0 ? 0 : gains.Max());

    /// <summary>Nome del preset con questi valori, o null se sono personalizzati.</summary>
    public static string? PresetName(IReadOnlyList<double> gains) =>
        Presets.FirstOrDefault(p => p.Gains.Length == gains.Count && p.Gains.Zip(gains).All(z => Math.Abs(z.First - z.Second) < 0.05)).Name;
}
