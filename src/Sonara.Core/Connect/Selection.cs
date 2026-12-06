using System.Text.Json.Nodes;

namespace Sonara.Core.Connect;

/// <summary>Cosa passare da un dispositivo all'altro (o in un file): voci intere, e le playlist una per una.</summary>
public sealed class Selection
{
    public bool Favorites { get; set; }
    public bool Saved { get; set; }
    /// <summary>Non mi piace, ascolti, cronologia, ricerche, generi e artisti preferiti.</summary>
    public bool Taste { get; set; }
    public bool Sources { get; set; }
    /// <summary>Id delle playlist tue.</summary>
    public HashSet<string> Playlists { get; set; } = new();
    /// <summary>Id (browseId) delle playlist importate.</summary>
    public HashSet<string> Imports { get; set; } = new();

    public bool IsEmpty => !Favorites && !Saved && !Taste && !Sources && Playlists.Count == 0 && Imports.Count == 0;

    public static Selection All(SyncData d) => new()
    {
        Favorites = true, Saved = true, Taste = true, Sources = true,
        Playlists = d.Playlists.Select(p => p.Id).ToHashSet(),
        Imports = d.Imports.Select(i => i.Entry.BrowseId).ToHashSet(),
    };

    public JsonObject ToJson() => new()
    {
        ["favorites"] = Favorites, ["saved"] = Saved, ["taste"] = Taste, ["sources"] = Sources,
        ["playlists"] = new JsonArray(Playlists.Select(p => (JsonNode?)p).ToArray()),
        ["imports"] = new JsonArray(Imports.Select(p => (JsonNode?)p).ToArray()),
    };

    public static Selection FromJson(JsonObject o)
    {
        static HashSet<string> Ids(JsonArray a) => a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToHashSet();
        return new Selection
        {
            Favorites = Wire.Bool(o, "favorites"), Saved = Wire.Bool(o, "saved"), Taste = Wire.Bool(o, "taste"), Sources = Wire.Bool(o, "sources"),
            Playlists = Ids(Wire.Arr(o, "playlists")), Imports = Ids(Wire.Arr(o, "imports")),
        };
    }
}
