namespace Sonara.Core.Yt;

/// <summary>
/// Filtro «nascondi i brani lunghi»: oltre la durata scelta nelle impostazioni i brani spariscono da ricerche,
/// Home, radio ed elenchi. Solo visivo: i dati salvati non vengono toccati. Durata sconosciuta = mai nascosto.
/// </summary>
public static class TrackFilter
{
    /// <summary>Minuti massimi (0 = nessun limite); letto al volo dalle impostazioni.</summary>
    public static Func<int> Minutes { get; set; } = () => 0;

    public static bool Hides(long durationSec, int limitMin) =>
        limitMin > 0 && durationSec > 0 && durationSec > limitMin * 60L;

    public static List<Track> Limit(IEnumerable<Track> tracks, int? limitMin = null)
    {
        var m = limitMin ?? Minutes();
        return m <= 0 ? tracks.ToList() : tracks.Where(t => !Hides(t.DurationSec, m)).ToList();
    }

    public static List<Shelf> Limit(List<Shelf> shelves, int? limitMin = null)
    {
        var m = limitMin ?? Minutes();
        if (m <= 0) return shelves;
        var res = new List<Shelf>();
        foreach (var s in shelves)
        {
            var c = s.Cards.Where(k => k.Song == null || !Hides(k.Song.DurationSec, m)).ToList();
            if (c.Count == 0 && s.Cards.Count > 0) continue;
            res.Add(s with { Cards = c });
        }
        return res;
    }
}
