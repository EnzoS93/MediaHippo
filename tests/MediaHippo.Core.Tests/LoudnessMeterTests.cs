using MediaHippo.Core.Audio;

namespace MediaHippo.Core.Tests;

public sealed class LoudnessMeterTests
{
    private static float[] Sine(int sampleRate, int channels, double seconds, double amplitude, double freq = 1000)
    {
        var frames = (int)(sampleRate * seconds);
        var data = new float[frames * channels];
        for (var i = 0; i < frames; i++)
        {
            var v = (float)(amplitude * Math.Sin(2 * Math.PI * freq * i / sampleRate));
            for (var c = 0; c < channels; c++) data[i * channels + c] = v;
        }
        return data;
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void StereoSineAtMinus23DbfsMeasuresMinus23Lufs(int sampleRate)
    {
        // Prova di EBU Tech 3341: seno a 1 kHz stereo a -23 dBFS = -23 LUFS.
        var meter = new LoudnessMeter(sampleRate, 2);
        meter.Add(Sine(sampleRate, 2, 10, Math.Pow(10, -23 / 20.0)));
        Assert.InRange(meter.IntegratedLoudness!.Value, -23.1, -22.9);
        Assert.InRange(meter.Peak, 0.0707, 0.0709);
    }

    [Fact]
    public void SilenceHasNoLoudnessAndQuietPartsAreGated()
    {
        var silent = new LoudnessMeter(48000, 2);
        silent.Add(new float[48000 * 2 * 3]);
        Assert.Null(silent.IntegratedLoudness);

        // 10 s a -23 dBFS e 10 s di silenzio: il silenzio è escluso dalla soglia.
        var meter = new LoudnessMeter(48000, 2);
        meter.Add(Sine(48000, 2, 10, Math.Pow(10, -23 / 20.0)));
        meter.Add(new float[48000 * 2 * 10]);
        Assert.InRange(meter.IntegratedLoudness!.Value, -23.2, -22.8);
    }

    [Fact]
    public void AlbumCombinesBlocksOfSeveralTracks()
    {
        var a = new LoudnessMeter(48000, 2);
        a.Add(Sine(48000, 2, 5, Math.Pow(10, -20 / 20.0)));
        var b = new LoudnessMeter(48000, 2);
        b.Add(Sine(48000, 2, 5, Math.Pow(10, -26 / 20.0)));
        var album = LoudnessMeter.Integrated(a.Blocks.Concat(b.Blocks))!.Value;
        Assert.InRange(album, -23, -20.5); // tra i due brani, più vicino al più forte
    }
}
