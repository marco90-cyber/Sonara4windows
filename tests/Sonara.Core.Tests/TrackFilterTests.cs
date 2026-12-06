using Sonara.Core;
using Sonara.Core.Yt;
using Xunit;

public class TrackFilterTests
{
    private static Track T(string id, long sec) => new(id, id, "a", sec, "");

    [Fact]
    public void NoLimitKeepsEverything() =>
        Assert.Equal(2, TrackFilter.Limit(new[] { T("a", 100), T("b", 5000) }, 0).Count);

    [Fact]
    public void HidesOnlyOverTheLimit() =>
        Assert.Equal(new[] { "a", "b" }, TrackFilter.Limit(new[] { T("a", 599), T("b", 600), T("c", 601) }, 10).Select(t => t.VideoId));

    [Fact]
    public void UnknownDurationIsNeverHidden()
    {
        Assert.False(TrackFilter.Hides(0, 5));
        Assert.True(TrackFilter.Hides(301, 5));
    }

    [Fact]
    public void ShelvesLoseLongSongsAndEmptyShelves()
    {
        var shelves = new List<Shelf>
        {
            new("A", new List<Card> { new(T("x", 60), null), new(T("y", 900), null) }),
            new("B", new List<Card> { new(T("z", 900), null) }),
        };
        var r = TrackFilter.Limit(shelves, 10);
        Assert.Single(r);
        Assert.Single(r[0].Cards);
    }
}
