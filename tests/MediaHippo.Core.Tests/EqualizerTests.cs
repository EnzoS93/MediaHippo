using MediaHippo.Core.Audio;

namespace MediaHippo.Core.Tests;

public sealed class EqualizerTests
{
    [Fact]
    public void PresetsHaveTenBandsWithinRange() =>
        Assert.All(Equalizer.Presets, p =>
        {
            Assert.Equal(Equalizer.Frequencies.Count, p.Gains.Length);
            Assert.All(p.Gains, g => Assert.InRange(g, -Equalizer.MaxGain, Equalizer.MaxGain));
        });

    [Fact]
    public void PreampMakesRoomForTheHighestBoost()
    {
        Assert.Equal(-6, Equalizer.Preamp([6, 5, 4, 2, 0, 0, 0, 0, 0, 0]));
        Assert.Equal(0, Equalizer.Preamp([-3, -2, 0, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void RecognisesPresetsAndCustomValues()
    {
        Assert.Equal("Rock", Equalizer.PresetName([5, 4, 3, 1, -1, -1, 1, 3, 4, 5]));
        Assert.Null(Equalizer.PresetName([1, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
    }
}
