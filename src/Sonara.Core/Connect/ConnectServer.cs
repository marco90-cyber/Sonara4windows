using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sonara.Core.Data;

namespace Sonara.Core.Connect;

/// <summary>Una richiesta di riproduzione: brani nell'ordine in cui suonano, da quale partire e da che secondo.</summary>
public sealed record PlayRequest(List<Track> Tracks, int Index, long PositionMs, bool Playing, bool Shuffle);

/// <summary>Ciò che il server comanda: il lettore e i dati dell'app. I metodi si chiamano dentro <see cref="RunAsync{T}"/>.</summary>
public interface IConnectHost
{
    /// <summary>Esegue sul thread dell'interfaccia.</summary>
    Task<T> RunAsync<T>(Func<T> action);
    JsonObject State();
    JsonObject Queue();
    void Command(string name, double value, List<Track> tracks);
    void Play(PlayRequest request);
    /// <summary>Mette in pausa e restituisce quello che stava suonando, per riprenderlo sul telefono.</summary>
    PlayRequest Take();
    SyncData Capture();
    void Apply(SyncData data);
}

/// <summary>Un telefono abbinato.</summary>
public sealed class PairedPhone
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    /// <summary>L'ultima sincronizzazione conclusa: se il telefono ne ricorda un'altra si riparte unendo soltanto.</summary>
    public string SyncId { get; set; } = "";
    public long PairedAt { get; set; }
}

/// <summary>
/// Sonara Connect: un piccolo server HTTP per la rete di casa, con la risposta alla ricerca dei telefoni (UDP).
/// Si abbina una volta con un codice di 6 cifre; poi ogni richiesta porta il codice segreto del telefono.
/// </summary>
public sealed class ConnectServer : IDisposable
{
    public const int DiscoveryPort = 47810;
    public const int DefaultPort = 47811;
    public const string Hello = "SONARA?";
    private const int MaxBody = 30 * 1024 * 1024;
    private const int CodeTries = 5;
    private static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5);

    private sealed class Config
    {
        public string PcId { get; set; } = "";
        public List<PairedPhone> Phones { get; set; } = new();
    }

    private sealed record Pending(string Id, string Mode, SyncData PcBefore, SyncData Result);

    private readonly IConnectHost _host;
    private readonly string _dir;
    private readonly Config _config;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Dictionary<string, Pending> _pending = new();
    private TcpListener? _listener;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private string? _code;
    private DateTime _codeUntil;
    private int _codeTries;

    public ConnectServer(IConnectHost host, string? dir = null, string? pcName = null)
    {
        _host = host;
        _dir = dir ?? Path.Combine(Persist.Root, "connect");
        Directory.CreateDirectory(_dir);
        PcName = pcName ?? Environment.MachineName;
        _config = Persist.Read<Config>(ConfigPath) ?? new Config();
        if (_config.PcId.Length == 0) { _config.PcId = Guid.NewGuid().ToString("N"); SaveConfig(); }
    }

    public string PcName { get; }
    public bool Running => _listener != null;
    public int Port { get; private set; }
    /// <summary>La ricerca automatica dal telefono è attiva (la porta UDP era libera).</summary>
    public bool Discoverable => _udp != null;
    public Action<string> Log { get; set; } = Diag.Log;

    /// <summary>Cambiano i telefoni abbinati (anche da un thread secondario).</summary>
    public event Action? PhonesChanged;
    /// <summary>Una sincronizzazione ha cambiato i dati del PC (testo da mostrare).</summary>
    public event Action<string>? Synced;

    public IReadOnlyList<PairedPhone> Phones { get { lock (_gate) return _config.Phones.ToList(); } }

    private string ConfigPath => Path.Combine(_dir, "connect.json");
    private string BasePath(string phoneId) => Path.Combine(_dir, "base-" + Hash(phoneId)[..16] + ".json");
    private void SaveConfig() => Persist.WriteAtomic(ConfigPath, JsonSerializer.Serialize(_config, Persist.Options));

    // ------------------------------------------------------------------ accensione

    public void Start(int port = DefaultPort, int discoveryPort = DiscoveryPort)
    {
        if (Running) return;
        TcpListener? l = null;
        SocketException? last = null;
        // se la porta è occupata si provano le successive: il telefono la scopre con la ricerca
        for (var p = port; p < port + 10 && l == null; p++)
        {
            var t = new TcpListener(IPAddress.Any, p);
            try { t.Start(); l = t; }
            catch (SocketException e) { last = e; }
        }
        if (l == null) throw last!;
        _listener = l;
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _ = AcceptAsync(l, _cts.Token);
        if (discoveryPort >= 0)
        {
            try
            {
                var u = new UdpClient(new IPEndPoint(IPAddress.Any, discoveryPort));
                _udp = u;
                _ = DiscoveryAsync(u, _cts.Token);
            }
            catch (SocketException e) { Log($"Connect: ricerca automatica non disponibile: {e.Message}"); }
        }
        Log($"Connect: in ascolto sulla porta {Port}");
    }

    public void Stop()
    {
        if (!Running) return;
        _cts?.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _udp?.Dispose();
        _listener = null; _udp = null; _code = null;
        lock (_gate) _pending.Clear();
        Log("Connect: spento");
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ abbinamento

    /// <summary>Un nuovo codice di 6 cifre, valido 5 minuti.</summary>
    public string NewCode()
    {
        lock (_gate)
        {
            _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
            _codeUntil = DateTime.UtcNow + CodeLife;
            _codeTries = 0;
            return _code;
        }
    }

    public void CancelCode() { lock (_gate) _code = null; }

    public void Remove(string phoneId)
    {
        lock (_gate)
        {
            _config.Phones.RemoveAll(p => p.Id == phoneId);
            _pending.Remove(phoneId);
            SaveConfig();
        }
        try { File.Delete(BasePath(phoneId)); } catch (IOException) { }
        PhonesChanged?.Invoke();
    }

    /// <summary>Dopo un ripristino dei dati sul PC: la prossima sincronizzazione unisce e basta, sul telefono non si cancella niente.</summary>
    public void ForgetSync()
    {
        lock (_gate)
        {
            foreach (var p in _config.Phones) p.SyncId = "";
            _pending.Clear();
            SaveConfig();
        }
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private (int, JsonObject) Pair(JsonObject body)
    {
        var code = Wire.Str(body, "code").Trim();
        var id = Wire.Str(body, "deviceId");
        var name = Wire.Str(body, "deviceName");
        if (id.Length is 0 or > 100) return Fail(400, "Richiesta non valida");
        string token;
        lock (_gate)
        {
            if (_code == null || DateTime.UtcNow > _codeUntil) return Fail(403, "Sul PC non c'è un codice valido: tocca «Abbina telefono»");
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_code)))
            {
                if (++_codeTries >= CodeTries) { _code = null; return Fail(403, "Troppi tentativi: genera un nuovo codice sul PC"); }
                return Fail(403, "Codice sbagliato");
            }
            _code = null;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            _config.Phones.RemoveAll(p => p.Id == id);
            _config.Phones.Add(new PairedPhone
            {
                Id = id, Name = name.Length == 0 ? "Telefono" : name[..Math.Min(name.Length, 60)],
                TokenHash = Hash(token), PairedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });
            SaveConfig();
        }
        try { File.Delete(BasePath(id)); } catch (IOException) { }
        Log($"Connect: abbinato «{name}»");
        PhonesChanged?.Invoke();
        return (200, new JsonObject { ["token"] = token, ["pcId"] = _config.PcId, ["pcName"] = PcName });
    }

    private PairedPhone? Authorized(string? header)
    {
        const string prefix = "Bearer ";
        if (header == null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var h = Hash(header[prefix.Length..].Trim());
        lock (_gate) return _config.Phones.FirstOrDefault(p => p.TokenHash == h);
    }

    // ------------------------------------------------------------------ richieste

    private static (int, JsonObject) Fail(int status, string error) => (status, new JsonObject { ["error"] = error });
    private static (int, JsonObject) Ok(JsonObject? o = null) => (200, o ?? new JsonObject { ["ok"] = true });

    private async Task<(int, JsonObject)> HandleAsync(string method, string path, string? auth, JsonObject body)
    {
        if (method == "GET" && path == "/ping") return Ok(Identity());
        if (method == "POST" && path == "/pair") return Pair(body);
        var phone = Authorized(auth);
        if (phone == null) return Fail(401, "Telefono non abbinato");
        switch (method, path)
        {
            case ("GET", "/state"): return Ok(await _host.RunAsync(_host.State));
            case ("GET", "/queue"): return Ok(await _host.RunAsync(_host.Queue));
            case ("POST", "/cmd"):
            {
                var name = Wire.Str(body, "cmd");
                var value = body["value"] is JsonValue v && v.TryGetValue<double>(out var x) ? x : 0;
                var tracks = Wire.ReadTracks(Wire.Arr(body, "tracks"));
                return Ok(await _host.RunAsync(() => { _host.Command(name, value, tracks); return _host.State(); }));
            }
            case ("POST", "/play"):
            {
                var tracks = Wire.ReadTracks(Wire.Arr(body, "tracks"));
                if (tracks.Count == 0) return Fail(400, "Nessun brano");
                var r = new PlayRequest(tracks, (int)Math.Clamp(Wire.Num(body, "index"), 0, tracks.Count - 1),
                    Math.Max(0, Wire.Num(body, "positionMs")), body["playing"] == null || Wire.Bool(body, "playing"), Wire.Bool(body, "shuffle"));
                return Ok(await _host.RunAsync(() => { _host.Play(r); return _host.State(); }));
            }
            case ("POST", "/take"):
            {
                var r = await _host.RunAsync(_host.Take);
                return Ok(new JsonObject { ["tracks"] = Wire.Tracks(r.Tracks), ["index"] = r.Index, ["positionMs"] = r.PositionMs, ["playing"] = r.Playing, ["shuffle"] = r.Shuffle });
            }
            case ("POST", "/sync"): return await SyncAsync(phone, body);
            case ("POST", "/commit"): return await CommitAsync(phone, Wire.Str(body, "id"));
            case ("POST", "/unpair"): Remove(phone.Id); return Ok();
            default: return Fail(404, "Richiesta sconosciuta: serve aggiornare Sonara sul PC");
        }
    }

    private JsonObject Identity() => new() { ["app"] = "sonara", ["id"] = _config.PcId, ["name"] = PcName, ["port"] = Port, ["proto"] = 2 };

    // ------------------------------------------------------------------ sincronizzazione

    /// <summary>
    /// Primo passo: calcola il risultato senza toccare niente. Il telefono lo applica (dopo l'eventuale conferma)
    /// e chiama /commit, solo allora cambia anche il PC.
    /// </summary>
    private async Task<(int, JsonObject)> SyncAsync(PairedPhone phone, JsonObject body)
    {
        var mode = Wire.Str(body, "mode");
        if (mode is not ("sync" or "push" or "pull")) return Fail(400, "Richiesta non valida");
        if (Wire.Obj(body, "data") is not { } json || Wire.Obj(json, "library") == null) return Fail(400, "Dati mancanti");
        var mine = SyncData.FromJson(json);
        await _syncGate.WaitAsync();
        try
        {
            var pc = await _host.RunAsync(_host.Capture);
            var since = Wire.Str(body, "since");
            SyncData? origin = null;
            if (since.Length > 0 && since == phone.SyncId && File.Exists(BasePath(phone.Id)))
            {
                try { if (JsonNode.Parse(await File.ReadAllTextAsync(BasePath(phone.Id))) is JsonObject b) origin = SyncData.FromJson(b); }
                catch (JsonException) { }
            }
            // il telefono può mandare solo certe parti (e chiedere di tenere o sostituire quelle che ci sono)
            var select = Wire.Obj(body, "select") is { } s ? Selection.FromJson(s) : null;
            var result = mode switch
            {
                "push" => select != null ? SyncMerge.Overlay(pc, mine, select, Wire.Bool(body, "replace")) : mine,
                "pull" => pc,
                _ => SyncMerge.Merge(origin, mine, pc),
            };
            var id = Guid.NewGuid().ToString("N");
            lock (_gate) _pending[phone.Id] = new Pending(id, mode, pc, result);
            var onPhone = SyncMerge.Count(mine, result);
            var onPc = SyncMerge.Count(pc, result);
            Log($"Connect: {mode} con «{phone.Name}» (prima volta: {origin == null}): telefono +{onPhone.Added} -{onPhone.Removed}, PC +{onPc.Added} -{onPc.Removed}");
            return Ok(new JsonObject
            {
                ["id"] = id, ["data"] = result.ToJson(), ["first"] = origin == null, ["proto"] = 2,
                ["phone"] = new JsonObject { ["added"] = onPhone.Added, ["removed"] = onPhone.Removed },
                ["pc"] = new JsonObject { ["added"] = onPc.Added, ["removed"] = onPc.Removed },
            });
        }
        finally { _syncGate.Release(); }
    }

    private async Task<(int, JsonObject)> CommitAsync(PairedPhone phone, string id)
    {
        await _syncGate.WaitAsync();
        try
        {
            Pending? p;
            lock (_gate) _pending.TryGetValue(phone.Id, out p);
            if (p == null || p.Id != id) return Fail(409, "Sincronizzazione scaduta: riprova");
            if (p.Mode != "pull")
            {
                var change = await _host.RunAsync(() =>
                {
                    var now = _host.Capture();
                    // quello che nel frattempo è cambiato sul PC resta: si riapplicano solo le differenze calcolate
                    var final = SyncMerge.Merge(p.PcBefore, p.Result, now);
                    _host.Apply(final);
                    return SyncMerge.Count(now, final);
                });
                if (change.Added + change.Removed > 0) Synced?.Invoke($"Sincronizzato con «{phone.Name}»: +{change.Added}, −{change.Removed}");
            }
            // solo «Sincronizza» lascia un punto di partenza per capire cosa è stato tolto: un trasferimento parziale no
            if (p.Mode == "sync") Persist.WriteAtomic(BasePath(phone.Id), p.Result.ToJson().ToJsonString());
            lock (_gate)
            {
                _pending.Remove(phone.Id);
                var stored = _config.Phones.FirstOrDefault(x => x.Id == phone.Id);
                if (stored != null && p.Mode == "sync") { stored.SyncId = p.Id; SaveConfig(); }
            }
            return Ok();
        }
        finally { _syncGate.Release(); }
    }

    // ------------------------------------------------------------------ rete

    /// <summary>Si risponde solo a chi sta sulla rete locale.</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
            return a.IsIPv6LinkLocal || (a.GetAddressBytes()[0] & 0xfe) == 0xfc;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    private async Task DiscoveryAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var m = await udp.ReceiveAsync(ct);
                if (!IsLocal(m.RemoteEndPoint.Address) || Encoding.UTF8.GetString(m.Buffer) != Hello) continue;
                var reply = Encoding.UTF8.GetBytes(Identity().ToJsonString());
                await udp.SendAsync(reply, m.RemoteEndPoint, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            // su Windows un «porta irraggiungibile» di una risposta precedente arriva qui: si continua
            catch (SocketException) { await Task.Delay(200, CancellationToken.None); }
        }
    }

    private async Task AcceptAsync(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var c = await l.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => ServeAsync(c, ct), CancellationToken.None);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException e)
            {
                if (ct.IsCancellationRequested) return;
                Log($"Connect: {e.Message}");
                await Task.Delay(500, CancellationToken.None);
            }
        }
    }

    /// <summary>Una richiesta HTTP per connessione.</summary>
    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using var _ = client;
        try
        {
            if (client.Client.RemoteEndPoint is not IPEndPoint from || !IsLocal(from.Address)) return;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var s = client.GetStream();
            var head = new List<byte>(512);
            var one = new byte[1];
            while (!EndsHead(head))
            {
                if (head.Count > 16 * 1024 || await s.ReadAsync(one, limit.Token) == 0) return;
                head.Add(one[0]);
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) return;
            string? auth = null; long length = 0;
            foreach (var line in lines.Skip(1))
            {
                var i = line.IndexOf(':');
                if (i < 0) continue;
                var key = line[..i].Trim();
                var value = line[(i + 1)..].Trim();
                if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) auth = value;
                else if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) long.TryParse(value, out length);
            }
            (int Status, JsonObject Body) answer;
            // i corpi grandi servono solo alla sincronizzazione, e solo a chi è abbinato
            var max = Authorized(auth) != null ? MaxBody : 4096;
            if (length < 0 || length > max) answer = Fail(413, "Richiesta troppo grande");
            else
            {
                var data = new byte[length];
                await s.ReadExactlyAsync(data, limit.Token);
                try
                {
                    var body = length == 0 ? new JsonObject() : JsonNode.Parse(data) as JsonObject;
                    answer = body == null ? Fail(400, "Richiesta non valida") : await HandleAsync(first[0], first[1].Split('?')[0], auth, body);
                }
                catch (JsonException) { answer = Fail(400, "Richiesta non valida"); }
                catch (Exception e)
                {
                    Log($"Connect: {first[0]} {first[1]} non riuscita: {e}");
                    answer = Fail(500, "Errore sul PC (dettagli nel log di Sonara)");
                }
            }
            var payload = Encoding.UTF8.GetBytes(answer.Body.ToJsonString());
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {answer.Status} X\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(header, limit.Token);
            await s.WriteAsync(payload, limit.Token);
            await s.FlushAsync(limit.Token);
            client.Client.Shutdown(SocketShutdown.Send);
            // si aspetta che il telefono chiuda: chiudere subito con dati non letti può troncare la risposta
            while (await s.ReadAsync(one, limit.Token) > 0) { }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or EndOfStreamException) { }
    }

    private static bool EndsHead(List<byte> h) => h.Count >= 4 && h[^4] == '\r' && h[^3] == '\n' && h[^2] == '\r' && h[^1] == '\n';

    /// <summary>Gli indirizzi di questo PC sulla rete locale, da scrivere a mano se la ricerca automatica non lo trova.</summary>
    public static List<string> LocalAddresses()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                            && n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsLocal(a))
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (Exception) { return new(); }
    }
}
