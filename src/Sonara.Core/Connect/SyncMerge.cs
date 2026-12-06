using Sonara.Core.Data;

namespace Sonara.Core.Connect;

/// <summary>Quanti elementi cambiano su un dispositivo (cronologia, ricerche e contatori non si contano).</summary>
public sealed record SyncCount(int Added, int Removed);

/// <summary>
/// Unione di due librerie. Con <c>origin</c> (com'erano l'ultima volta che coincidevano) le cancellazioni si propagano:
/// un elemento che c'era e che da una parte manca è stato tolto. Senza, si unisce soltanto.
/// </summary>
public static class SyncMerge
{
    public static SyncData Merge(SyncData? origin, SyncData first, SyncData second)
    {
        var o = origin;
        var d = new SyncData
        {
            Favorites = List(o?.Favorites, first.Favorites, second.Favorites, t => t.VideoId),
            Dislikes = List(o?.Dislikes, first.Dislikes, second.Dislikes, t => t.VideoId),
            History = List(o?.History, first.History, second.History, t => t.VideoId).Take(300).ToList(),
            Searches = List(o?.Searches, first.Searches, second.Searches, s => s.ToLowerInvariant()).Take(15).ToList(),
            Saved = List(o?.Saved, first.Saved, second.Saved, e => e.BrowseId),
            Playlists = List(o?.Playlists, first.Playlists, second.Playlists, p => p.Id, Playlist),
            Imports = List(o?.Imports, first.Imports, second.Imports, i => i.Entry.BrowseId, (was, a, b) =>
                was != null && a.CheckedAt == was.CheckedAt ? b : was != null && b.CheckedAt == was.CheckedAt ? a : b.CheckedAt > a.CheckedAt ? b : a),
            Overrides = List(o?.Overrides, first.Overrides, second.Overrides, x => x.From,
                (b, x, y) => b != null && x.To.VideoId == b.To.VideoId && x.KeepOriginalMeta == b.KeepOriginalMeta ? y : x),
            FavGenres = List(o?.FavGenres, first.FavGenres, second.FavGenres, g => g),
            FavArtists = List(o?.FavArtists, first.FavArtists, second.FavArtists, e => e.BrowseId),
            Plays = List(o?.Plays, first.Plays, second.Plays, p => p.Item.VideoId, (b, x, y) => new Play(
                    x.Item,
                    Counter(b?.Count, x.Count, y.Count),
                    x.FirstAt > 0 && y.FirstAt > 0 ? Math.Min(x.FirstAt, y.FirstAt) : Math.Max(x.FirstAt, y.FirstAt),
                    Math.Max(x.LastAt, y.LastAt)))
                .OrderByDescending(p => p.LastAt).Take(2000).ToList(),
            Skips = Skips(o, first, second),
            TrackGenres = Union(first.TrackGenres, second.TrackGenres),
            ArtistGenres = Union(first.ArtistGenres, second.ArtistGenres),
        };
        // «mi piace» e «non mi piace» dati allo stesso brano sui due dispositivi: resta il «mi piace»
        var liked = d.Favorites.Select(t => t.VideoId).ToHashSet();
        d.Dislikes = d.Dislikes.Where(t => !liked.Contains(t.VideoId)).ToList();
        return d;
    }

    /// <summary>
    /// Elenco unito, nell'ordine del primo; gli elementi che ha solo il secondo si infilano dopo quello che là li precede.
    /// </summary>
    private static List<T> List<T>(List<T>? origin, List<T> first, List<T> second, Func<T, string> key, Func<T?, T, T, T>? both = null) where T : class
    {
        var o = Dict(origin, key);
        var a = Dict(first, key)!;
        var b = Dict(second, key)!;
        var result = new List<(string Key, T Item)>();
        var seen = new HashSet<string>();
        foreach (var x in first)
        {
            var k = key(x);
            if (!seen.Add(k)) continue;
            T? was = null;
            var existed = o != null && o.TryGetValue(k, out was);
            if (b.TryGetValue(k, out var y)) result.Add((k, both == null ? x : both(was, x, y)));
            else if (!existed) result.Add((k, x));
        }
        string? previous = null;
        foreach (var y in second)
        {
            var k = key(y);
            if (!a.ContainsKey(k) && !(o?.ContainsKey(k) ?? false) && seen.Add(k))
            {
                var at = previous == null ? 0 : result.FindIndex(r => r.Key == previous) + 1;
                result.Insert(at, (k, y));
            }
            if (seen.Contains(k) && result.Any(r => r.Key == k)) previous = k;
        }
        return result.Select(r => r.Item).ToList();
    }

    private static Dictionary<string, T>? Dict<T>(List<T>? l, Func<T, string> key)
    {
        if (l == null) return null;
        var m = new Dictionary<string, T>();
        foreach (var x in l) m.TryAdd(key(x), x);
        return m;
    }

    private static MyPlaylist Playlist(MyPlaylist? was, MyPlaylist a, MyPlaylist b)
    {
        var name = was != null && a.Name == was.Name ? b.Name : a.Name;
        return new MyPlaylist(a.Id, name, List(was?.Items, a.Items, b.Items, t => t.VideoId));
    }

    /// <summary>Contatore cresciuto sui due dispositivi: si sommano le novità; la prima volta vale il più alto.</summary>
    private static int Counter(int? origin, int a, int b)
    {
        if (origin is not int o) return Math.Max(a, b);
        if (a == o) return b;
        if (b == o) return a;
        return a > o && b > o ? a + b - o : Math.Max(a, b);
    }

    private static Dictionary<string, int> Skips(SyncData? o, SyncData a, SyncData b)
    {
        var m = new Dictionary<string, int>();
        foreach (var k in a.Skips.Keys.Union(b.Skips.Keys))
        {
            var inA = a.Skips.TryGetValue(k, out var x);
            var inB = b.Skips.TryGetValue(k, out var y);
            var was = 0;
            var existed = o != null && o.Skips.TryGetValue(k, out was);
            if (inA && inB) m[k] = Math.Min(50, Counter(existed ? was : null, x, y));
            else if (!existed) m[k] = inA ? x : y;
        }
        return m;
    }

    private static Dictionary<string, string> Union(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var m = new Dictionary<string, string>(b);
        foreach (var (k, v) in a) if (v.Length > 0 || !m.ContainsKey(k)) m[k] = v;
        return m;
    }

    /// <summary>
    /// Mette in <paramref name="current"/> le parti scelte di <paramref name="incoming"/>: con <paramref name="replace"/> al posto di quelle
    /// che ci sono, altrimenti aggiungendole (quello che c'è già resta). Le parti non scelte non cambiano.
    /// </summary>
    public static SyncData Overlay(SyncData current, SyncData incoming, Selection sel, bool replace)
    {
        var union = Merge(null, current, incoming);
        var d = current.Filter(Selection.All(current));
        d.Skips = new(current.Skips); d.TrackGenres = new(current.TrackGenres); d.ArtistGenres = new(current.ArtistGenres);
        if (sel.Favorites) d.Favorites = replace ? incoming.Favorites.ToList() : union.Favorites;
        if (sel.Saved) d.Saved = replace ? incoming.Saved.ToList() : union.Saved;
        if (sel.Sources) d.Overrides = replace ? incoming.Overrides.ToList() : union.Overrides;
        if (sel.Taste)
        {
            var src = replace ? incoming : union;
            d.Dislikes = src.Dislikes.ToList(); d.History = src.History.ToList(); d.Searches = src.Searches.ToList(); d.Plays = src.Plays.ToList();
            d.Skips = new(src.Skips); d.TrackGenres = new(src.TrackGenres); d.ArtistGenres = new(src.ArtistGenres);
            d.FavGenres = src.FavGenres.ToList(); d.FavArtists = src.FavArtists.ToList();
        }
        d.Playlists = PutById(current.Playlists, sel.Playlists, replace ? incoming.Playlists : union.Playlists, incoming.Playlists, p => p.Id);
        d.Imports = PutById(current.Imports, sel.Imports, replace ? incoming.Imports : union.Imports, incoming.Imports, i => i.Entry.BrowseId);
        var liked = d.Favorites.Select(t => t.VideoId).ToHashSet();
        d.Dislikes = d.Dislikes.Where(t => !liked.Contains(t.VideoId)).ToList();
        return d;
    }

    /// <summary>Gli elementi scelti (per id) presi da <paramref name="source"/> al posto di quelli di <paramref name="current"/>; i nuovi vanno in cima.</summary>
    private static List<T> PutById<T>(List<T> current, HashSet<string> ids, List<T> source, List<T> incoming, Func<T, string> key)
    {
        var fresh = source.Where(x => ids.Contains(key(x))).ToDictionary(key);
        var have = incoming.Select(key).ToHashSet();
        var result = current.Select(x => ids.Contains(key(x)) && fresh.TryGetValue(key(x), out var n) ? n : x).ToList();
        var known = current.Select(key).ToHashSet();
        var added = incoming.Where(x => ids.Contains(key(x)) && !known.Contains(key(x)) && fresh.ContainsKey(key(x))).Select(x => fresh[key(x)]);
        return added.Concat(result).ToList();
    }

    /// <summary>Cosa cambia passando da <paramref name="from"/> a <paramref name="to"/>.</summary>
    public static SyncCount Count(SyncData from, SyncData to)
    {
        var a = Keys(from);
        var b = Keys(to);
        return new SyncCount(b.Count(k => !a.Contains(k)), a.Count(k => !b.Contains(k)));
    }

    private static HashSet<string> Keys(SyncData d)
    {
        var s = new HashSet<string>();
        s.UnionWith(d.Favorites.Select(t => "f " + t.VideoId));
        s.UnionWith(d.Dislikes.Select(t => "d " + t.VideoId));
        s.UnionWith(d.Saved.Select(e => "s " + e.BrowseId));
        s.UnionWith(d.Playlists.Select(p => "p " + p.Id));
        s.UnionWith(d.Playlists.SelectMany(p => p.Items.Select(t => "pt " + p.Id + " " + t.VideoId)));
        s.UnionWith(d.Imports.Select(i => "i " + i.Entry.BrowseId));
        s.UnionWith(d.Overrides.Select(o => "o " + o.From));
        s.UnionWith(d.FavGenres.Select(g => "g " + g));
        s.UnionWith(d.FavArtists.Select(e => "a " + e.BrowseId));
        return s;
    }
}
