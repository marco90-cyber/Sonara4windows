using System.Text.Json.Nodes;
using Sonara.Core;
using Sonara.Core.Connect;

namespace Sonara.App.Services;

/// <summary>Quello che Sonara Connect può fare su questo PC: comandare il lettore e leggere o sostituire i dati.</summary>
public sealed class ConnectHost : IConnectHost
{
    private readonly AppServices _a;
    private int _queueVersion;
    private int _errorSeq;
    private string _error = "";

    public ConnectHost(AppServices a)
    {
        _a = a;
        a.Player.QueueChanged += () => _queueVersion++;
        a.Player.Error += m => { _error = m; _errorSeq++; };
    }

    /// <summary>I dati sono cambiati da una sincronizzazione: le pagine aperte vanno ridisegnate.</summary>
    public event Action? Applied;

    public Task<T> RunAsync<T>(Func<T> action)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_a.UI.TryEnqueue(() =>
            {
                try { done.SetResult(action()); }
                catch (Exception e) { done.SetException(e); }
            }))
            done.SetException(new InvalidOperationException("Sonara si sta chiudendo"));
        return done.Task;
    }

    public JsonObject State()
    {
        var p = _a.Player;
        var t = p.Current;
        return new JsonObject
        {
            ["track"] = t == null ? null : Wire.Track(t),
            ["positionMs"] = (long)p.Position.TotalMilliseconds,
            ["durationMs"] = t == null ? 0 : (long)p.Duration.TotalMilliseconds,
            ["playing"] = p.WantsPlay,
            ["loading"] = p.Loading,
            ["volume"] = p.Volume,
            ["shuffle"] = p.Shuffle,
            ["repeat"] = p.Repeat.ToString().ToLowerInvariant(),
            ["index"] = p.Index,
            ["queueVersion"] = _queueVersion,
            ["error"] = _error,
            ["errorSeq"] = _errorSeq,
        };
    }

    public JsonObject Queue() => new() { ["tracks"] = Wire.Tracks(_a.Player.Queue), ["index"] = _a.Player.Index, ["queueVersion"] = _queueVersion };

    public void Command(string name, double value, List<Track> tracks)
    {
        var p = _a.Player;
        switch (name)
        {
            case "toggle": p.TogglePlay(); break;
            case "play": if (!p.WantsPlay) p.TogglePlay(); break;
            case "pause": p.Pause(); break;
            case "next": p.Next(); break;
            case "prev": p.Previous(); break;
            case "seek": p.Seek(TimeSpan.FromMilliseconds(value)); break;
            case "volume": p.Volume = value; break;
            case "shuffle": p.SetShuffle(value > 0.5); break;
            case "repeat": p.CycleRepeat(); break;
            case "jump": p.JumpTo((int)value); break;
            case "remove": p.RemoveFromQueue((int)value); break;
            case "add": if (tracks.Count > 0) { if (p.Current == null) p.PlayList(tracks); else p.AddRange(tracks); } break;
            case "playnext": for (var i = tracks.Count - 1; i >= 0; i--) p.PlayNext(tracks[i]); break;
            default: throw new InvalidOperationException("Comando sconosciuto: " + name);
        }
    }

    public void Play(PlayRequest r)
    {
        Diag.Log($"Connect: dal telefono {r.Tracks.Count} brani, parto dal numero {r.Index + 1} a {r.PositionMs / 1000} s");
        _a.Player.PlayAt(r.Tracks, r.Index, TimeSpan.FromMilliseconds(r.PositionMs), r.Playing, r.Shuffle);
    }

    public PlayRequest Take()
    {
        var p = _a.Player;
        var r = new PlayRequest(p.Queue.ToList(), Math.Max(0, p.Index), (long)p.ResumePosition.TotalMilliseconds, p.WantsPlay, p.Shuffle);
        p.Pause();
        return r;
    }

    public SyncData Capture() => SyncData.Capture(_a.Store, _a.Imports, _a.Overrides, _a.Settings);

    public void Apply(SyncData data)
    {
        data.Apply(_a.Store, _a.Imports, _a.Overrides, _a.Settings);
        Applied?.Invoke();
    }
}
