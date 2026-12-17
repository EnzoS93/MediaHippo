using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public sealed class MediaMonkeySmartConverterTests
{
    private static string? Names(long id) => id switch { 1 => "Tutti", 9 => "Anime", _ => null };

    private static SmartPlaylist Convert(string json, int skipped = 0)
    {
        var result = MediaMonkeySmartConverter.Convert(json, null, Names);
        Assert.NotNull(result);
        Assert.Equal(skipped, result.SkippedRules);
        return result.Smart;
    }

    private static string Rules(SmartPlaylist smart) =>
        string.Join(" | ", smart.Rules.Select(r => $"{r.Field} {r.Operator} {r.Value}"));

    [Fact]
    public void ConvertsGenreGroupToMultipleValues()
    {
        var smart = Convert("""
            {"conditions":{"data":[{"field":"","operator":"=","value":"1"}, {"isOperator":true,"nestOperator":"or"},
              {"nestLevel":1,"field":"genre","operator":"contains","value":"vocaloid"},
              {"nestLevel":1,"field":"genre","operator":"contains","value":"anime"}]},
             "matchAllCriteria":true,"sortOrders":[{"field":"title","ascending":true}]}
            """);
        Assert.True(smart.MatchAll);
        Assert.Equal("Playlist Is Tutti | Genre Contains vocaloid;anime", Rules(smart));
        Assert.Equal(SmartField.Title, smart.SortBy);
        Assert.False(smart.SortDescending);
    }

    [Fact]
    public void ConvertsRatingsHalfStarsAndUnrated()
    {
        Assert.Equal("Rating AtLeast 4", Rules(Convert("""{"conditions":{"data":[{"field":"rating","operator":">=","value":"70"}]}}""")));
        Assert.Equal("Rating Equals 1", Rules(Convert("""{"conditions":{"data":[{"field":"rating","operator":"=","value":"20"}]}}""")));
        Assert.Equal("Rating Equals 0;2;3;4;5", Rules(Convert("""{"conditions":{"data":[{"field":"rating","operator":"!=","value":"20"}]}}""")));
        Assert.Equal("Rating Equals 0", Rules(Convert("""{"conditions":{"data":[{"field":"rating","operator":"=","value":"10,0,-1"}]}}""")));
    }

    [Fact]
    public void ConvertsLimitsDatesYearsAndPlaylistExclusion()
    {
        var random = Convert("""
            {"conditions":{"data":[{"field":"year","operator":">=","value":"01/01/2023"}, {"field":"","operator":"!=","value":"9"}]},
             "limit":"files","limitValue":100,"limitOrder":"always random track","matchAllCriteria":false}
            """);
        Assert.False(random.MatchAll);
        Assert.Equal("Year AtLeast 2023 | Playlist IsNot Anime", Rules(random));
        Assert.True(random.Random);
        Assert.Equal(100, random.Limit);

        var recent = Convert("""
            {"conditions":{"data":[{"field":"dateAdded","operator":"< (days ago)","value":"1"}, {"field":"title","operator":"is unknown","value":""}]},
             "limit":"files","limitValue":50,"limitOrder":"most recently added"}
            """);
        Assert.Equal("Added InLastDays 1 | Title Is ", Rules(recent));
        Assert.Equal(SmartField.Added, recent.SortBy);
        Assert.True(recent.SortDescending);
    }

    [Fact]
    public void SkipsWhatItCannotConvert()
    {
        var smart = Convert("""
            {"conditions":{"data":[{"field":"status","operator":"is accessible","value":""}, {"field":"mood","operator":"=","value":"x"},
              {"field":"","operator":"=","value":"77"}]}}
            """, skipped: 2);
        Assert.Empty(smart.Rules);
    }

    [Fact]
    public void ReadsOldIniFormat()
    {
        const string ini = """
            [Common]
            QueryType=2
            [Adv]
            ConditionsCount=2
            OrdersCount=1
            LimitTop=1
            Top=50
            LimitLen=1
            MaxLen=360
            LimitOrderIndex=1
            UseORcon=0
            [AdvCond1]
            DBField=Songs.Rating
            Condition=40
            Value=80
            [AdvCond2]
            DBField=Genres.GenreName
            Condition=2
            Value=rock
            [AdvSO1]
            Order=%RANDOM%
            Asc=1
            """;
        var result = MediaMonkeySmartConverter.Convert(null, ini, Names);
        Assert.NotNull(result);
        Assert.Equal(1, result.SkippedRules); // il limite di durata non esiste in MediaHippo
        Assert.Equal("Rating AtLeast 4 | Genre Contains rock", Rules(result.Smart));
        Assert.True(result.Smart.Random);
        Assert.Equal(50, result.Smart.Limit);
    }
}
