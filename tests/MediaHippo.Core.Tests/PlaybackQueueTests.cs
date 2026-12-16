using MediaHippo.Core.Library;
using MediaHippo.Core.Playback;

namespace MediaHippo.Core.Tests;

public class PlaybackQueueTests
{
    private static List<Track> Tracks(int n) => Enumerable.Range(1, n).Select(i => new Track { Id = i, Title = $"T{i}" }).ToList();

    [Fact]
    public void PlaysInOrderAndStopsAtEnd()
    {
        var q = new PlaybackQueue();
        q.Replace(Tracks(3), 0);
        Assert.Equal(1, q.Current!.Id);
        Assert.Equal(2, q.MoveNext()!.Id);
        Assert.Equal(3, q.MoveNext()!.Id);
        Assert.Null(q.MoveNext());
        Assert.Null(q.PeekNext());
    }

    [Fact]
    public void RepeatAllWraps()
    {
        var q = new PlaybackQueue { Repeat = RepeatMode.All };
        q.Replace(Tracks(2), 1);
        Assert.Equal(1, q.MoveNext()!.Id);
    }

    [Fact]
    public void RepeatOneRepeatsOnlyAutomatically()
    {
        var q = new PlaybackQueue { Repeat = RepeatMode.One };
        q.Replace(Tracks(2), 0);
        Assert.Equal(1, q.PeekNext()!.Id);
        Assert.Equal(1, q.MoveNext(userRequested: false)!.Id);
        Assert.Equal(2, q.MoveNext(userRequested: true)!.Id);
    }

    [Fact]
    public void ShuffleKeepsCurrentAndVisitsAll()
    {
        var q = new PlaybackQueue(new Random(42));
        q.Replace(Tracks(20), 5);
        q.Shuffle = true;
        Assert.Equal(6, q.Current!.Id);
        var seen = new HashSet<long> { q.Current.Id };
        while (q.MoveNext() is { } t) seen.Add(t.Id);
        Assert.Equal(20, seen.Count);
    }

    [Fact]
    public void PlayNextInsertsAfterCurrent()
    {
        var q = new PlaybackQueue();
        q.Replace(Tracks(3), 0);
        q.PlayNext([new Track { Id = 99 }]);
        Assert.Equal(99, q.MoveNext()!.Id);
        Assert.Equal(2, q.MoveNext()!.Id);
    }
}
