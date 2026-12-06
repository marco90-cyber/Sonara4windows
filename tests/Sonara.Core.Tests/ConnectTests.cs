using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Sonara.Core;
using Sonara.Core.Connect;
using Sonara.Core.Data;
using Sonara.Core.Yt;
using Xunit;

public class ConnectTests
{
    private static Track T(string id) => new(id, "titolo " + id, "artista", 200, "");
    private static string Ids(IEnumerable<Track> l) => string.Join(",", l.Select(t => t.VideoId));
    private static SyncData Fav(params string[] ids) => new() { Favorites = ids.Select(T).ToList() };
    private static string TempDir() => Directory.CreateTempSubdirectory("sonara-connect").FullName;

    [Fact]
    public void FirstMergeOnlyAdds()
    {
        var m = SyncMerge.Merge(null, Fav("n", "a", "b"), Fav("a", "c"));
        Assert.Equal("n,a,c,b", Ids(m.Favorites));
    }

    [Fact]
    public void DeletionsPropagateAfterFirstSync()
    {
        var origin = Fav("a", "b", "c");
        var m = SyncMerge.Merge(origin, Fav("x", "a", "c"), Fav("y", "a", "b"));
        Assert.Equal(new[] { "a", "x", "y" }, m.Favorites.Select(t => t.VideoId).OrderBy(s => s));
    }

    [Fact]
    public void PlaylistsMergeSongsAndNames()
    {
        var origin = new SyncData { Playlists = new() { new("p1", "Estate", new() { T("a"), T("b") }) } };
        var phone = new SyncData { Playlists = new() { new("p1", "Estate", new() { T("a"), T("b"), T("c") }) } };
        var pc = new SyncData { Playlists = new() { new("p1", "Mare", new() { T("b"), T("d") }), new("p2", "Nuova", new()) } };
        var m = SyncMerge.Merge(origin, phone, pc);
        var p1 = m.Playlists.Single(p => p.Id == "p1");
        Assert.Equal("Mare", p1.Name);
        Assert.Equal(new[] { "b", "c", "d" }, p1.Items.Select(t => t.VideoId).OrderBy(s => s));
        Assert.Contains(m.Playlists, p => p.Id == "p2");
    }

    [Fact]
    public void ListensAreSummed()
    {
        SyncData D(int n) => new() { Plays = new() { new Play(T("a"), n, 1, n) } };
        Assert.Equal(5, SyncMerge.Merge(null, D(5), D(3)).Plays[0].Count);
        Assert.Equal(9, SyncMerge.Merge(D(4), D(6), D(7)).Plays[0].Count);
    }

    [Fact]
    public void ReadsTheAndroidFormat()
    {
        var json = """
        {"favorites":[{"id":"a","title":"A","artist":"X","dur":100,"thumb":""}],
         "saved":[{"kind":"Albums","id":"MP1","title":"Disco","sub":"X","thumb":"t"}],
         "playlists":[{"id":"p1","name":"Mia","items":[{"id":"b","title":"B","artist":"Y","dur":90,"thumb":""}]}],
         "plays":[{"id":"a","title":"A","artist":"X","dur":100,"thumb":"","n":3,"first":10,"last":20}],
         "skips":{"a":2}}
        """;
        var store = new YtStore(Path.Combine(TempDir(), "s.json"));
        store.MergeFrom(json);
        Assert.Equal("a", store.Favorites.Single().VideoId);
        Assert.Equal(Kind.Albums, store.Saved.Single().Kind);
        Assert.Equal("b", store.MyPlaylists.Single().Items.Single().VideoId);
        Assert.Equal(3, store.Plays["a"].Count);
        Assert.Equal(2, store.Skips["a"]);
        var o = new YtOverrides(Path.Combine(TempDir(), "o.json"));
        o.MergeFrom("""{"overrides":[{"orig":{"id":"a","title":"A","artist":"X","dur":100,"thumb":""},"target":{"id":"z","title":"Z","artist":"X","dur":99,"thumb":""},"meta":false}]}""");
        Assert.Equal("z", o.Target("a"));
        Assert.True(o.All.Single().KeepOriginalMeta);
    }

    [Fact]
    public void ReadsTheOldWindowsFormat()
    {
        var store = new YtStore(Path.Combine(TempDir(), "s.json"));
        store.MergeFrom("""{"Favorites":[{"VideoId":"a","Title":"A","Artist":"X","DurationSec":100,"Thumb":""}],"Plays":[{"Item":{"VideoId":"a","Title":"A","Artist":"X","DurationSec":100,"Thumb":""},"Count":4,"FirstAt":1,"LastAt":2}]}""");
        Assert.Equal("a", store.Favorites.Single().VideoId);
        Assert.Equal(4, store.Plays["a"].Count);
    }

    [Fact]
    public void DataSurvivesTheTrip()
    {
        var d = Fav("a");
        d.Saved.Add(new Entry(Kind.Artists, "UC1", "Nome", "", ""));
        d.Imports.Add(new ImportStore.Imp(new Entry(Kind.Playlists, "imp1", "P", "", ""), new() { T("b") }, new() { ["k"] = "b" }, 2, 7));
        d.Overrides.Add(new YtOverrides.Over("a", T("z"), true, T("a")));
        d.FavGenres.Add("rock");
        var back = SyncData.FromJson(JsonNode.Parse(d.ToJson().ToJsonString())!.AsObject());
        Assert.Equal(d.ToJson().ToJsonString(), back.ToJson().ToJsonString());
        Assert.Equal(new SyncCount(0, 0), SyncMerge.Count(d, back));
    }

    private sealed class FakeHost : IConnectHost
    {
        public SyncData Data = new();
        public PlayRequest? Played;
        public Task<T> RunAsync<T>(Func<T> action) => Task.FromResult(action());
        public JsonObject State() => new() { ["playing"] = Played != null };
        public JsonObject Queue() => new();
        public void Command(string name, double value, List<Track> tracks) { }
        public void Play(PlayRequest request) => Played = request;
        public PlayRequest Take() => Played!;
        public SyncData Capture() => SyncData.FromJson(Data.ToJson());
        public void Apply(SyncData data) => Data = data;
    }

    private static async Task<(int Status, JsonObject Body)> Send(HttpClient h, string url, JsonObject? body, string? token = null)
    {
        var m = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (token != null) m.Headers.Add("Authorization", "Bearer " + token);
        if (body != null) m.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        var r = await h.SendAsync(m);
        return ((int)r.StatusCode, JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsObject());
    }

    [Fact]
    public async Task PairPlayAndSyncOverTheNetwork()
    {
        var host = new FakeHost { Data = Fav("pc") };
        using var server = new ConnectServer(host, TempDir(), "PC di prova") { Log = _ => { } };
        server.Start(0, -1);
        using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var url = $"http://127.0.0.1:{server.Port}";

        Assert.Equal(401, (await Send(h, url + "/state", null)).Status);
        var code = server.NewCode();
        var wrong = code == "000000" ? "000001" : "000000";
        Assert.Equal(403, (await Send(h, url + "/pair", new() { ["code"] = wrong, ["deviceId"] = "d1" })).Status);
        var paired = await Send(h, url + "/pair", new() { ["code"] = code, ["deviceId"] = "d1", ["deviceName"] = "Pixel" });
        Assert.Equal(200, paired.Status);
        var token = paired.Body["token"]!.GetValue<string>();
        // il codice vale una volta sola
        Assert.Equal(403, (await Send(h, url + "/pair", new() { ["code"] = code, ["deviceId"] = "d2" })).Status);

        var played = await Send(h, url + "/play", new() { ["tracks"] = Wire.Tracks(new[] { T("a"), T("b") }), ["index"] = 1, ["positionMs"] = 42000 }, token);
        Assert.Equal(200, played.Status);
        Assert.Equal(1, host.Played!.Index);
        Assert.Equal(42000, host.Played.PositionMs);
        Assert.True(host.Played.Playing);

        async Task<JsonObject> Sync(SyncData phone, string since)
        {
            var r = await Send(h, url + "/sync", new() { ["mode"] = "sync", ["since"] = since, ["data"] = phone.ToJson() }, token);
            Assert.Equal(200, r.Status);
            Assert.Equal(200, (await Send(h, url + "/commit", new() { ["id"] = r.Body["id"]!.GetValue<string>() }, token)).Status);
            return r.Body;
        }

        var first = await Sync(Fav("tel"), "");
        Assert.Equal(new[] { "pc", "tel" }, host.Data.Favorites.Select(t => t.VideoId).OrderBy(s => s));
        // il telefono toglie «pc»: si toglie anche qui
        await Sync(Fav("tel"), first["id"]!.GetValue<string>());
        Assert.Equal("tel", Ids(host.Data.Favorites));
        // un telefono che non ricorda l'ultima sincronizzazione (reinstallato) non cancella niente
        await Sync(new SyncData(), "");
        Assert.Equal("tel", Ids(host.Data.Favorites));
    }

    private static SyncData Lists(params (string id, string[] songs)[] l) =>
        new() { Playlists = l.Select(x => new MyPlaylist(x.id, "Nome " + x.id, x.songs.Select(T).ToList())).ToList() };

    [Fact]
    public void OverlayKeepsWhatIHaveAndAdds()
    {
        var mine = Fav("a", "b");
        mine.Playlists = Lists(("p1", new[] { "x" })).Playlists;
        var theirs = Fav("c");
        theirs.Playlists = Lists(("p1", new[] { "y" }), ("p2", new[] { "z" })).Playlists;
        // scelgo solo la playlist p2: i preferiti restano come sono e p1 non cambia
        var sel = new Selection { Playlists = { "p2" } };
        var r = SyncMerge.Overlay(mine, theirs, sel, false);
        Assert.Equal("a,b", Ids(r.Favorites));
        Assert.Equal(new[] { "p1", "p2" }, r.Playlists.Select(p => p.Id).OrderBy(s => s));
        Assert.Equal("x", Ids(r.Playlists.Single(p => p.Id == "p1").Items));
        // scelgo anche p1 tenendo le mie: i brani si uniscono
        r = SyncMerge.Overlay(mine, theirs, new Selection { Playlists = { "p1" } }, false);
        Assert.Equal(new[] { "x", "y" }, r.Playlists.Single(p => p.Id == "p1").Items.Select(t => t.VideoId).OrderBy(s => s));
        Assert.Equal(1, r.Playlists.Count);
    }

    [Fact]
    public void OverlayReplacesOnlyTheChosenParts()
    {
        var mine = Fav("a", "b");
        mine.Saved.Add(new Entry(Kind.Albums, "al1", "Disco", "", ""));
        var theirs = Fav("c");
        var r = SyncMerge.Overlay(mine, theirs, new Selection { Favorites = true }, true);
        Assert.Equal("c", Ids(r.Favorites));
        Assert.Equal(1, r.Saved.Count);
        r = SyncMerge.Overlay(mine, theirs, new Selection { Favorites = true }, false);
        Assert.Equal(new[] { "a", "b", "c" }, r.Favorites.Select(t => t.VideoId).OrderBy(s => s));
    }

    [Fact]
    public void FilterKeepsOnlyWhatIsChosen()
    {
        var d = Fav("a");
        d.Dislikes.Add(T("d"));
        d.Playlists = Lists(("p1", new[] { "x" }), ("p2", new[] { "y" })).Playlists;
        var f = d.Filter(new Selection { Playlists = { "p2" } });
        Assert.Equal(0, f.Favorites.Count);
        Assert.Equal(0, f.Dislikes.Count);
        Assert.Equal("p2", f.Playlists.Single().Id);
    }

    [Fact]
    public void BackupFileCanBeChosenPieceByPiece()
    {
        var d = Fav("a", "b");
        d.Playlists = Lists(("p1", new[] { "x" }), ("p2", new[] { "y" })).Playlists;
        d.FavGenres.Add("rock");
        var text = DataTransfer.ExportSelected(d, new Selection { Favorites = true, Taste = true, Playlists = { "p2" } });
        var back = DataTransfer.Read(text)!;
        Assert.Equal("a,b", Ids(back.Favorites));
        Assert.Equal("p2", back.Playlists.Single().Id);
        Assert.Equal("rock", back.FavGenres.Single());
        Assert.True(DataTransfer.Read("{}") == null);
    }

    [Fact]
    public async Task PushOfSomePlaylistsLeavesTheRestOfThePc()
    {
        var pc = new FakeHost { Data = Fav("pc") };
        pc.Data.Playlists = Lists(("p1", new[] { "x" })).Playlists;
        using var server = new ConnectServer(pc, TempDir(), "PC") { Log = _ => { } };
        server.Start(0, -1);
        using var h = new HttpClient();
        var url = $"http://127.0.0.1:{server.Port}";
        var code = server.NewCode();
        var token = (await Send(h, url + "/pair", new() { ["code"] = code, ["deviceId"] = "d1" })).Body["token"]!.GetValue<string>();
        var phone = Fav("tel");
        phone.Playlists = Lists(("p9", new[] { "n" })).Playlists;
        var sel = new Selection { Playlists = { "p9" } };
        var r = await Send(h, url + "/sync", new() { ["mode"] = "push", ["select"] = sel.ToJson(), ["replace"] = false, ["data"] = phone.Filter(sel).ToJson() }, token);
        Assert.Equal(2, (int)r.Body["proto"]!.GetValue<long>());
        await Send(h, url + "/commit", new() { ["id"] = r.Body["id"]!.GetValue<string>() }, token);
        Assert.Equal("pc", Ids(pc.Data.Favorites));
        Assert.Equal(new[] { "p1", "p9" }, pc.Data.Playlists.Select(p => p.Id).OrderBy(s => s));
    }

    [Fact]
    public void AnswersOnlyTheLocalNetwork()
    {
        Assert.True(ConnectServer.IsLocal(System.Net.IPAddress.Parse("192.168.1.20")));
        Assert.True(ConnectServer.IsLocal(System.Net.IPAddress.Parse("::ffff:10.0.0.4")));
        Assert.False(ConnectServer.IsLocal(System.Net.IPAddress.Parse("8.8.8.8")));
        Assert.False(ConnectServer.IsLocal(System.Net.IPAddress.Parse("172.32.0.1")));
    }
}
