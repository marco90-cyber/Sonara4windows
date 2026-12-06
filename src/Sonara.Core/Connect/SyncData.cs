using System.Text.Json.Nodes;
using Sonara.Core.Data;
using Sonara.Core.Yt;

namespace Sonara.Core.Connect;

/// <summary>Tutto ciò che si può passare tra PC e telefono: libreria e playlist, gusti e cronologia, sorgenti cambiate.</summary>
public sealed class SyncData
{
    public List<Track> Favorites { get; set; } = new();
    public List<Track> History { get; set; } = new();
    public List<string> Searches { get; set; } = new();
    public List<Entry> Saved { get; set; } = new();
    public List<Track> Dislikes { get; set; } = new();
    public List<Play> Plays { get; set; } = new();
    public Dictionary<string, int> Skips { get; set; } = new();
    public Dictionary<string, string> TrackGenres { get; set; } = new();
    public Dictionary<string, string> ArtistGenres { get; set; } = new();
    public List<MyPlaylist> Playlists { get; set; } = new();
    public List<ImportStore.Imp> Imports { get; set; } = new();
    public List<YtOverrides.Over> Overrides { get; set; } = new();
    /// <summary>Id dei generi preferiti.</summary>
    public List<string> FavGenres { get; set; } = new();
    public List<Entry> FavArtists { get; set; } = new();

    /// <summary>Solo le parti scelte; il resto è vuoto.</summary>
    public SyncData Filter(Selection s) => new()
    {
        Favorites = s.Favorites ? Favorites.ToList() : new(),
        Saved = s.Saved ? Saved.ToList() : new(),
        Overrides = s.Sources ? Overrides.ToList() : new(),
        Playlists = Playlists.Where(p => s.Playlists.Contains(p.Id)).ToList(),
        Imports = Imports.Where(i => s.Imports.Contains(i.Entry.BrowseId)).ToList(),
        Dislikes = s.Taste ? Dislikes.ToList() : new(),
        History = s.Taste ? History.ToList() : new(),
        Searches = s.Taste ? Searches.ToList() : new(),
        Plays = s.Taste ? Plays.ToList() : new(),
        Skips = s.Taste ? new(Skips) : new(),
        TrackGenres = s.Taste ? new(TrackGenres) : new(),
        ArtistGenres = s.Taste ? new(ArtistGenres) : new(),
        FavGenres = s.Taste ? FavGenres.ToList() : new(),
        FavArtists = s.Taste ? FavArtists.ToList() : new(),
    };

    public JsonObject ToJson()
    {
        var byId = Index();
        return new JsonObject
        {
            ["library"] = Wire.Library(this),
            ["imports"] = Wire.Imports(Imports),
            ["sources"] = Wire.Overrides(Overrides, id => byId.GetValueOrDefault(id)),
            ["favGenres"] = string.Join(",", FavGenres),
            ["favArtists"] = Wire.Entries(FavArtists),
        };
    }

    public static SyncData FromJson(JsonObject o)
    {
        var d = new SyncData();
        if (Wire.Obj(o, "library") is { } lib) Wire.ReadLibrary(lib, d);
        if (Wire.Obj(o, "imports") is { } imp) d.Imports = Wire.ReadImports(imp);
        d.Overrides = Wire.ReadOverrides(Wire.Obj(o, "sources"));
        d.FavGenres = SplitGenres(Wire.Str(o, "favGenres"));
        d.FavArtists = Wire.ReadEntries(Wire.Arr(o, "favArtists"));
        return d;
    }

    public static List<string> SplitGenres(string csv) => csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    /// <summary>I brani conosciuti, per id video.</summary>
    private Dictionary<string, Track> Index()
    {
        var m = new Dictionary<string, Track>();
        foreach (var t in Favorites.Concat(History).Concat(Dislikes).Concat(Plays.Select(p => p.Item))
                     .Concat(Playlists.SelectMany(p => p.Items)).Concat(Imports.SelectMany(i => i.Tracks)))
            m.TryAdd(t.VideoId, t);
        return m;
    }

    public static SyncData Capture(YtStore store, ImportStore imports, YtOverrides overrides, AppSettings settings)
    {
        var d = new SyncData
        {
            Imports = imports.All.ToList(),
            Overrides = overrides.All.ToList(),
            FavGenres = SplitGenres(settings.FavGenres),
            FavArtists = settings.FavArtists.ToList(),
        };
        store.CopyTo(d);
        return d;
    }

    /// <summary>Sostituisce i dati di questo computer con questi.</summary>
    public void Apply(YtStore store, ImportStore imports, YtOverrides overrides, AppSettings settings)
    {
        store.Replace(this);
        imports.Replace(Imports);
        overrides.Replace(Overrides);
        var genres = string.Join(",", FavGenres);
        if (genres != settings.FavGenres || !FavArtists.SequenceEqual(settings.FavArtists))
        {
            settings.FavGenres = genres;
            settings.FavArtists = FavArtists.ToList();
            settings.Save();
        }
    }
}
