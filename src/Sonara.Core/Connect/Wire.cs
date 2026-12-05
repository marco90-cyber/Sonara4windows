using System.Text.Json.Nodes;
using Sonara.Core.Data;
using Sonara.Core.Yt;

namespace Sonara.Core.Connect;

/// <summary>
/// Il formato dei dati scambiati con Sonara per Android (Connect e «Esporta / Importa»): è quello di Android.
/// In lettura si accetta anche il vecchio formato di Windows.
/// </summary>
public static class Wire
{
    // ------------------------------------------------------------------ lettura di base

    private static JsonNode? Get(JsonObject o, params string[] names)
    {
        foreach (var n in names)
            foreach (var kv in o)
                if (string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    public static string Str(JsonObject o, params string[] names) =>
        Get(o, names) is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static long Num(JsonObject o, params string[] names)
    {
        if (Get(o, names) is not JsonValue v) return 0;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        return 0;
    }

    public static bool Bool(JsonObject o, params string[] names) =>
        Get(o, names) is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static JsonArray Arr(JsonObject o, params string[] names) => Get(o, names) as JsonArray ?? new JsonArray();

    public static JsonObject? Obj(JsonObject o, params string[] names) => Get(o, names) as JsonObject;

    private static IEnumerable<JsonObject> Objects(JsonArray a) => a.OfType<JsonObject>();

    // ------------------------------------------------------------------ brani e voci

    public static JsonObject Track(Track t) => new()
    {
        ["id"] = t.VideoId, ["title"] = t.Title, ["artist"] = t.Artist, ["dur"] = t.DurationSec, ["thumb"] = t.Thumb,
    };

    public static Track? ReadTrack(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        var id = Str(o, "id", "videoId");
        return id.Length == 0 ? null : new Track(id, Str(o, "title"), Str(o, "artist"), Num(o, "dur", "durationSec"), Str(o, "thumb"));
    }

    public static JsonArray Tracks(IEnumerable<Track> l) => new(l.Select(t => (JsonNode?)Track(t)).ToArray());

    public static List<Track> ReadTracks(JsonArray a) => a.Select(ReadTrack).OfType<Track>().ToList();

    public static JsonObject Entry(Entry e) => new()
    {
        ["kind"] = e.Kind.ToString(), ["id"] = e.BrowseId, ["title"] = e.Title, ["sub"] = e.Subtitle, ["thumb"] = e.Thumb,
    };

    public static Entry? ReadEntry(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        var id = Str(o, "id", "browseId");
        if (id.Length == 0 || !Enum.TryParse<Kind>(Str(o, "kind"), true, out var k)) return null;
        return new Entry(k, id, Str(o, "title"), Str(o, "sub", "subtitle"), Str(o, "thumb"));
    }

    public static JsonArray Entries(IEnumerable<Entry> l) => new(l.Select(e => (JsonNode?)Entry(e)).ToArray());

    public static List<Entry> ReadEntries(JsonArray a) => a.Select(ReadEntry).OfType<Entry>().ToList();

    // ------------------------------------------------------------------ libreria (yt_store)

    public static JsonObject Library(SyncData d) => new()
    {
        ["favorites"] = Tracks(d.Favorites),
        ["history"] = Tracks(d.History),
        ["searches"] = new JsonArray(d.Searches.Select(s => (JsonNode?)s).ToArray()),
        ["saved"] = Entries(d.Saved),
        ["dislikes"] = Tracks(d.Dislikes),
        ["playlists"] = new JsonArray(d.Playlists.Select(p => (JsonNode?)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["items"] = Tracks(p.Items) }).ToArray()),
        ["skips"] = Map(d.Skips, v => v),
        ["trackGenres"] = Map(d.TrackGenres, v => v),
        ["artistGenres"] = Map(d.ArtistGenres, v => v),
        ["plays"] = new JsonArray(d.Plays.Select(p =>
        {
            var o = Track(p.Item);
            o["n"] = p.Count; o["first"] = p.FirstAt; o["last"] = p.LastAt;
            return (JsonNode?)o;
        }).ToArray()),
    };

    private static JsonObject Map<T>(IReadOnlyDictionary<string, T> m, Func<T, JsonNode?> value)
    {
        var o = new JsonObject();
        foreach (var (k, v) in m) o[k] = value(v);
        return o;
    }

    public static void ReadLibrary(JsonObject o, SyncData d)
    {
        d.Favorites = ReadTracks(Arr(o, "favorites"));
        d.History = ReadTracks(Arr(o, "history"));
        d.Searches = Arr(o, "searches").OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToList();
        d.Saved = ReadEntries(Arr(o, "saved"));
        d.Dislikes = ReadTracks(Arr(o, "dislikes"));
        d.Playlists = Objects(Arr(o, "playlists"))
            .Where(p => Str(p, "id").Length > 0)
            .Select(p => new MyPlaylist(Str(p, "id"), Str(p, "name"), ReadTracks(Arr(p, "items"))))
            .ToList();
        var skips = new Dictionary<string, int>();
        if (Obj(o, "skips") is { } sk)
            foreach (var kv in sk)
                if (kv.Value is JsonValue v && v.TryGetValue<int>(out var n) && n > 0) skips[kv.Key] = n;
        d.Skips = skips;
        d.TrackGenres = ReadStrings(Obj(o, "trackGenres"));
        d.ArtistGenres = ReadStrings(Obj(o, "artistGenres"));
        var plays = new List<Play>();
        foreach (var p in Objects(Arr(o, "plays")))
        {
            // Android mette i campi del brano accanto ai contatori; il vecchio formato di Windows li teneva in «Item»
            var item = ReadTrack(Obj(p, "item") ?? p);
            if (item != null) plays.Add(new Play(item, (int)Math.Max(1, Num(p, "n", "count")), Num(p, "first", "firstAt"), Num(p, "last", "lastAt")));
        }
        d.Plays = plays;
    }

    private static Dictionary<string, string> ReadStrings(JsonObject? o)
    {
        var m = new Dictionary<string, string>();
        if (o == null) return m;
        foreach (var kv in o) if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s)) m[kv.Key] = s;
        return m;
    }

    // ------------------------------------------------------------------ playlist importate

    public static JsonObject Imports(IEnumerable<ImportStore.Imp> l) => new()
    {
        ["items"] = new JsonArray(l.Select(i =>
        {
            var keys = new JsonObject();
            foreach (var (k, v) in i.Keys) keys[k] = v;
            return (JsonNode?)new JsonObject { ["entry"] = Entry(i.Entry), ["tracks"] = Tracks(i.Tracks), ["keys"] = keys, ["total"] = i.Total, ["at"] = i.CheckedAt };
        }).ToArray()),
    };

    public static List<ImportStore.Imp> ReadImports(JsonObject o)
    {
        var l = new List<ImportStore.Imp>();
        foreach (var x in Objects(Arr(o, "items")))
        {
            var e = ReadEntry(Obj(x, "entry"));
            if (e == null) continue;
            var tracks = ReadTracks(Arr(x, "tracks"));
            var total = (int)Num(x, "total");
            l.Add(new ImportStore.Imp(e, tracks, ReadStrings(Obj(x, "keys")), total > 0 ? total : tracks.Count, Num(x, "at", "checkedAt")));
        }
        return l;
    }

    // ------------------------------------------------------------------ sorgenti cambiate

    public static JsonObject Overrides(IEnumerable<YtOverrides.Over> l, Func<string, Track?>? find = null) => new()
    {
        ["overrides"] = new JsonArray(l.Select(o =>
        {
            // Android tiene il brano originale intero: se qui non c'è lo si cerca in libreria, altrimenti lo si ricostruisce
            var orig = o.Orig ?? find?.Invoke(o.From) ?? o.To with { VideoId = o.From, Thumb = "" };
            return (JsonNode?)new JsonObject { ["orig"] = Track(orig), ["target"] = Track(o.To), ["meta"] = !o.KeepOriginalMeta };
        }).ToArray()),
    };

    /// <summary>Accetta il formato di Android ({"overrides":[…]}) e il vecchio elenco di Windows.</summary>
    public static List<YtOverrides.Over> ReadOverrides(JsonNode? n)
    {
        var l = new List<YtOverrides.Over>();
        var a = n as JsonArray ?? (n is JsonObject root ? Arr(root, "overrides") : new JsonArray());
        foreach (var x in Objects(a))
        {
            var target = ReadTrack(Obj(x, "target", "to"));
            if (target == null) continue;
            var orig = ReadTrack(Obj(x, "orig"));
            var from = orig?.VideoId ?? Str(x, "from");
            if (from.Length == 0) continue;
            var keep = Get(x, "meta") != null ? !Bool(x, "meta") : Bool(x, "keepOriginalMeta");
            l.Add(new YtOverrides.Over(from, target, keep, orig));
        }
        return l;
    }
}
