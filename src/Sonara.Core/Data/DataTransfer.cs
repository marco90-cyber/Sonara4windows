using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sonara.Core.Data;

/// <summary>
/// Tutto in un solo file per cambiare computer: libreria e gusti, playlist importate, sorgenti cambiate e impostazioni.
/// I brani scaricati restano fuori: si ritrovano scegliendo la stessa cartella dei download. Porting di DataTransfer.kt.
/// </summary>
public static class DataTransfer
{
    public const string FileName = "sonara-backup.json";
    private const string Kind = "sonara-backup";

    public static string Export(YtStore store, ImportStore imports, YtOverrides overrides, AppSettings settings)
    {
        // stesso formato di Android: il file va bene su tutti e due
        var data = Connect.SyncData.Capture(store, imports, overrides, settings);
        var prefs = JsonNode.Parse(JsonSerializer.Serialize(settings, Persist.Options))!.AsObject();
        // vuoti non si scrivono: sul telefono cancellerebbero quelli scelti là
        if (settings.FavGenres.Length > 0) prefs["fav_genres"] = settings.FavGenres;
        if (settings.FavArtists.Count > 0) prefs["fav_artists"] = Connect.Wire.Entries(settings.FavArtists).ToJsonString();
        return Pack(data, prefs);
    }

    private static string Pack(Connect.SyncData data, JsonObject prefs)
    {
        var json = data.ToJson();
        return new JsonObject
        {
            ["kind"] = Kind,
            ["version"] = 1,
            ["library"] = json["library"]!.ToJsonString(),
            ["imports"] = json["imports"]!.ToJsonString(),
            ["sources"] = json["sources"]!.ToJsonString(),
            ["settings"] = prefs,
        }.ToJsonString();
    }

    /// <summary>Un file con solo le parti scelte (e, se ci sono i gusti, generi e artisti preferiti).</summary>
    public static string ExportSelected(Connect.SyncData all, Connect.Selection sel)
    {
        var part = all.Filter(sel);
        var prefs = new JsonObject();
        if (part.FavGenres.Count > 0) prefs["fav_genres"] = string.Join(",", part.FavGenres);
        if (part.FavArtists.Count > 0) prefs["fav_artists"] = Connect.Wire.Entries(part.FavArtists).ToJsonString();
        return Pack(part, prefs);
    }

    /// <summary>Il contenuto di un file di backup (di Android o di Windows) da scegliere pezzo per pezzo; null se non è un backup di Sonara.</summary>
    public static Connect.SyncData? Read(string text)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
        if (o == null || o["kind"]?.GetValue<string>() != Kind) return null;
        static JsonNode? Part(JsonObject o, string name) =>
            o[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? JsonNode.Parse(s) : o[name];
        var d = new Connect.SyncData();
        try
        {
            if (Part(o, "library") is JsonObject lib) Connect.Wire.ReadLibrary(lib, d);
            if (Part(o, "imports") is JsonObject imp) d.Imports = Connect.Wire.ReadImports(imp);
            d.Overrides = Connect.Wire.ReadOverrides(Part(o, "sources"));
            if (o["settings"] is JsonObject so)
            {
                d.FavGenres = Connect.SyncData.SplitGenres(Connect.Wire.Str(so, "fav_genres", "FavGenres"));
                var fa = Part(so, "fav_artists") ?? Part(so, "FavArtists");
                if (fa is JsonArray arr) d.FavArtists = Connect.Wire.ReadEntries(arr);
            }
        }
        catch (JsonException) { return null; }
        return d;
    }

    /// <summary>Unisce il file a quanto c'è già. Restituisce il messaggio da mostrare, o null se il file non è un backup di Sonara.</summary>
    public static string? Import(YtStore store, ImportStore imports, YtOverrides overrides, AppSettings settings, string text)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
        if (o == null || o["kind"]?.GetValue<string>() != Kind) return null;
        var n = 0;
        var lib = o["library"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(lib)) n += store.MergeFrom(lib);
        var imp = o["imports"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(imp)) n += imports.MergeFrom(imp);
        var src = o["sources"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(src)) n += overrides.MergeFrom(src);
        if (o["settings"] is JsonObject so) settings.ImportFrom(so.ToJsonString());
        return n > 0 ? $"Importati {n} elementi e le impostazioni" : "Impostazioni importate (il resto c'era già)";
    }
}
