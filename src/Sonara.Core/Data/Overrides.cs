using System.Text.Json;

namespace Sonara.Core.Data;

/// <summary>«Cambia sorgente»: l'audio di un brano sostituito con un altro video, valido ovunque (file yt_overrides.json).</summary>
public sealed class YtOverrides
{
    /// <param name="KeepOriginalMeta">tiene titolo, artista e copertina del brano originale</param>
    /// <param name="Orig">il brano com'era prima del cambio (serve ad Android per ripristinarlo)</param>
    public sealed record Over(string From, Track To, bool KeepOriginalMeta, Track? Orig = null);

    private readonly string _path;
    private readonly object _gate = new();
    public List<Over> All { get; private set; } = new();
    public event Action? Changed;

    public YtOverrides(string? path = null)
    {
        _path = path ?? Path.Combine(Persist.Root, "yt_overrides.json");
        All = Persist.Read<List<Over>>(_path) ?? new();
    }

    public bool Has(string videoId) => All.Any(o => o.From == videoId);

    /// <summary>L'id del video da suonare davvero per questo brano.</summary>
    public string Target(string videoId) => All.FirstOrDefault(o => o.From == videoId)?.To.VideoId ?? videoId;

    /// <summary>Il brano come va mostrato dopo l'eventuale sostituzione.</summary>
    public Track Apply(Track t)
    {
        var o = All.FirstOrDefault(x => x.From == t.VideoId);
        if (o == null) return t;
        return o.KeepOriginalMeta
            ? t with { DurationSec = o.To.DurationSec > 0 ? o.To.DurationSec : t.DurationSec }
            : o.To with { VideoId = t.VideoId };
    }

    public void Set(string from, Track to, bool keepMeta, Track? orig = null)
    {
        lock (_gate)
        {
            orig = All.FirstOrDefault(o => o.From == from)?.Orig ?? orig;
            All = All.Where(o => o.From != from).Append(new Over(from, to, keepMeta, orig)).ToList();
            Save();
        }
    }

    /// <summary>Sostituisce l'elenco (sincronizzazione).</summary>
    public void Replace(IEnumerable<Over> items) { lock (_gate) { All = items.ToList(); Save(); } }

    public void Remove(string from) { lock (_gate) { All = All.Where(o => o.From != from).ToList(); Save(); } }
    public void ClearAll() { lock (_gate) { All = new(); Save(); } }

    /// <summary>Unisce le sorgenti di un backup (quelle già presenti restano); restituisce quante sono nuove.</summary>
    public int MergeFrom(string text)
    {
        var d = Connect.Wire.ReadOverrides(System.Text.Json.Nodes.JsonNode.Parse(text));
        lock (_gate)
        {
            var add = d.Where(n => All.All(o => o.From != n.From)).ToList();
            if (add.Count == 0) return 0;
            All = All.Concat(add).ToList();
            Save();
            return add.Count;
        }
    }

    private void Save()
    {
        try { Persist.WriteAtomic(_path, JsonSerializer.Serialize(All, Persist.Options)); } catch (IOException) { }
        Changed?.Invoke();
    }
}
