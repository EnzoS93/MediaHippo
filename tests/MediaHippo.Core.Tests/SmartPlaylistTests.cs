using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public sealed class SmartPlaylistTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Track T(string title, string genre, int year, int rating, int plays = 0, int lastPlayedDaysAgo = -1) => new()
    {
        Title = title, Artist = "Artista " + title, Genre = genre, Year = year, Rating = rating * 2, PlayCount = plays,
        LastPlayedTicks = lastPlayedDaysAgo < 0 ? 0 : Now.AddDays(-lastPlayedDaysAgo).Ticks,
    };

    private static readonly List<Track> Library =
    [
        T("Uno", "Rock", 1994, 5, 10, 3),
        T("Due", "Rock", 2005, 4, 2, 60),
        T("Tre", "Pop", 2010, 2, 0),
        T("Quattro", "Indie Rock", 2021, 5, 1, 40),
    ];

    [Fact]
    public void AllRulesMustMatch()
    {
        var smart = new SmartPlaylist
        {
            Rules =
            [
                new() { Field = SmartField.Rating, Operator = SmartOperator.AtLeast, Value = "4" },
                new() { Field = SmartField.LastPlayed, Operator = SmartOperator.NotInLastDays, Value = "30" },
            ],
        };
        var titles = smart.Evaluate(Library, Now).Select(t => t.Title).ToList();
        Assert.Equal(["Due", "Quattro"], titles.Order());
    }

    [Fact]
    public void AnyRuleCanMatch()
    {
        var smart = new SmartPlaylist
        {
            MatchAll = false,
            Rules =
            [
                new() { Field = SmartField.Genre, Operator = SmartOperator.Is, Value = "pop" },
                new() { Field = SmartField.Year, Operator = SmartOperator.AtMost, Value = "1999" },
            ],
        };
        Assert.Equal(["Tre", "Uno"], smart.Evaluate(Library, Now).Select(t => t.Title).Order());
    }

    [Fact]
    public void TextContainsSortAndLimit()
    {
        var smart = new SmartPlaylist
        {
            Rules = [new() { Field = SmartField.Genre, Operator = SmartOperator.Contains, Value = "rock" }],
            SortBy = SmartField.PlayCount,
            SortDescending = true,
            Limit = 2,
        };
        Assert.Equal(["Uno", "Due"], smart.Evaluate(Library, Now).Select(t => t.Title));
    }

    [Fact]
    public void InvalidValuesAreIgnoredAndJsonRoundTrips()
    {
        var smart = new SmartPlaylist
        {
            Rules = [new() { Field = SmartField.Year, Operator = SmartOperator.AtLeast, Value = "abc" }],
            SortBy = SmartField.Title,
        };
        Assert.Equal(4, smart.Evaluate(Library, Now).Count);

        var back = SmartPlaylist.FromJson(smart.ToJson())!;
        Assert.Equal(SmartField.Year, back.Rules[0].Field);
        Assert.Equal(SmartOperator.AtLeast, back.Rules[0].Operator);
        Assert.Equal(SmartField.Title, back.SortBy);
        Assert.Contains("\"AtLeast\"", smart.ToJson());
    }

    [Fact]
    public void DatabaseStoresRules()
    {
        using var db = LibraryDatabase.InMemory();
        var normal = db.CreatePlaylist("Normale");
        var auto = db.CreatePlaylist("Auto");
        db.SavePlaylistRules(auto, new SmartPlaylist().ToJson());

        var all = db.LoadAllPlaylists();
        Assert.Null(all.Single(p => p.Id == normal).Rules);
        Assert.NotNull(all.Single(p => p.Id == auto).Rules);
    }

    [Fact]
    public void MultipleValuesMeanAnyOf()
    {
        var smart = new SmartPlaylist { Rules = [new() { Field = SmartField.Genre, Operator = SmartOperator.Is, Value = "pop; indie rock" }] };
        Assert.Equal(["Quattro", "Tre"], smart.Evaluate(Library, Now).Select(t => t.Title).Order());

        var none = new SmartPlaylist { Rules = [new() { Field = SmartField.Rating, Operator = SmartOperator.NotEquals, Value = "5;2" }] };
        Assert.Equal(["Due"], none.Evaluate(Library, Now).Select(t => t.Title));
    }

    [Fact]
    public void PlaylistRuleUsesLookup()
    {
        var tracks = Library.Select((t, i) => { t.Id = i + 1; return t; }).ToList();
        var set = new HashSet<long> { 1, 3 };
        var smart = new SmartPlaylist { Rules = [new() { Field = SmartField.Playlist, Operator = SmartOperator.IsNot, Value = "Preferite" }] };
        var titles = smart.Evaluate(tracks, Now, name => name == "Preferite" ? set : null).Select(t => t.Title);
        Assert.Equal(["Due", "Quattro"], titles.Order());
    }

    [Fact]
    public void RandomIsStableWithinTheDay()
    {
        var smart = new SmartPlaylist { Random = true, Limit = 2 };
        var first = smart.Evaluate(Library, Now).Select(t => t.Title).ToList();
        Assert.Equal(2, first.Count);
        Assert.Equal(first, smart.Evaluate(Library, Now.AddHours(3)).Select(t => t.Title).ToList());
    }

    [Fact]
    public void RatingRulesAcceptHalfStars()
    {
        var tracks = Library.Select(t => new Track { Title = t.Title, Rating = t.Rating }).ToList();
        tracks[2].Rating = 7; // 3 stelle e mezza
        var smart = new SmartPlaylist { Rules = [new() { Field = SmartField.Rating, Operator = SmartOperator.AtLeast, Value = "3,5" }] };
        Assert.Equal(["Due", "Quattro", "Tre", "Uno"], smart.Evaluate(tracks, Now).Select(t => t.Title).Order());
        var exact = new SmartPlaylist { Rules = [new() { Field = SmartField.Rating, Operator = SmartOperator.Equals, Value = "3.5" }] };
        Assert.Equal(["Tre"], exact.Evaluate(tracks, Now).Select(t => t.Title));
    }
}
