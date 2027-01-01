using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using OneVOne;
using OneVOne.Pages;
using OneVOne.Photon;
using Xunit;

/// <summary>Takes "test-anna" as a login. Everything else goes through the real Steam check.</summary>
sealed class TestPlayers(IConfiguration config, ILogger<Players> log) : Players(config, log)
{
    protected override string? VerifySteamId(string? token, out string? problem)
    {
        if (token?.StartsWith("test-") != true) return base.VerifySteamId(token, out problem);
        problem = null;
        return token;
    }
}

public sealed class ServerTests : IAsyncLifetime
{
    // Not 127.0.0.1, so a server you have running doesn't get in the way.
    const string Host = "127.0.0.2";
    readonly string _database = Path.Combine(Path.GetTempPath(), $"1v1-test-{Guid.NewGuid():N}.db");
    WebApplication _app = null!;

    async Task Start()
    {
        _app = Server.Build([$"--Listen={Host}", $"--Database={_database}", "--Logging:LogLevel:Default=Warning"], s => s.AddSingleton<Players, TestPlayers>());
        await _app.StartAsync();
    }

    async Task Stop() { await _app.StopAsync(); await _app.DisposeAsync(); }
    public Task InitializeAsync() => Start();
    public async Task DisposeAsync()
    {
        await Stop();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_database);
    }

    static async Task<(HttpStatusCode Status, JsonNode? Body)> Call(string user, string path, Dictionary<string, string>? form = null, string version = "v4720")
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(form == null ? HttpMethod.Get : HttpMethod.Post, $"http://{Host}:{GameApi.Port}/{version}_{path}");
        request.Headers.Add("auth-token", user);
        if (form != null) request.Content = new FormUrlEncodedContent(form);
        using var response = await http.SendAsync(request);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync()));
    }

    static async Task<string> Login(string user, string version = "v4720") => (await Call(user, "player/login", version: version)).Body!["GeneralData"]!.Str("ID")!;

    /// <summary>The bare minimum of a Photon client.</summary>
    sealed class Client : IDisposable
    {
        readonly TcpClient _tcp = new();
        public Client(int port)
        {
            _tcp.Connect(Host, port);
            _tcp.ReceiveTimeout = 5000;
        }
        public void Dispose() => _tcp.Dispose();

        public void Send(byte code, Dictionary<byte, object?> parameters)
        {
            var body = new GpWriter().Byte(code).Params(parameters).ToArray();
            var frame = new byte[9 + body.Length];
            frame[0] = 0xFB;
            BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), frame.Length);
            (frame[6], frame[7], frame[8]) = (1, 0xF3, 2);
            body.CopyTo(frame, 9);
            _tcp.GetStream().Write(frame);
        }

        /// <summary>Reads until the response (type 3) or event (type 4) with this code turns up.</summary>
        public (short Result, Dictionary<byte, object?> Params) Wait(byte type, byte code)
        {
            while (true)
            {
                var head = new byte[9];
                _tcp.GetStream().ReadExactly(head);
                var body = new byte[BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(1)) - 9];
                _tcp.GetStream().ReadExactly(body);
                if (head[8] != type || body[0] != code) continue;
                var reader = new GpReader(body.AsSpan(type == 3 ? 3 : 1));
                if (type == 3) reader.Read();
                return (type == 3 ? BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1)) : (short)0, reader.Params());
            }
        }

        public (short Result, Dictionary<byte, object?> Params) Ask(byte code, Dictionary<byte, object?> parameters) { Send(code, parameters); return Wait(3, code); }
    }

    /// <summary>Name server, then master. Returns the token for the game server too.</summary>
    static (Client Master, string Token) Connect(string user)
    {
        using var name = new Client(PhotonServer.NamePort);
        var (result, answer) = name.Ask(230, new() { [216] = "auth-token=" + user });
        Assert.Equal(0, result);
        Assert.Equal($"{Host}:{PhotonServer.MasterPort}", answer[230]);
        var master = new Client(PhotonServer.MasterPort);
        Assert.Equal(0, master.Ask(230, new() { [221] = answer[221] }).Result);
        return (master, (string)answer[221]!);
    }

    [Fact]
    public async Task A_bad_ticket_gets_nowhere()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call("14000000deadbeef", "player/login")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call("", "player")).Status);
        using var name = new Client(PhotonServer.NamePort);
        Assert.NotEqual(0, name.Ask(230, new() { [216] = "auth-token=nope" }).Result);
        using var master = new Client(PhotonServer.MasterPort);
        Assert.NotEqual(0, master.Ask(227, new() { [255] = "sneaky" }).Result);
    }

    [Theory]
    [InlineData("v4630")]
    [InlineData("v4720")]
    public async Task Every_game_version_gets_in(string version)
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"http://{Host}:{GameApi.Port}/{version}_userSettings/time");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Switching_versions_switches_champions_off_and_on()
    {
        foreach (var (version, old) in new[] { ("v4720", false), ("v4630", true), ("v4720", false) })
            Assert.Equal(old, (await Call("test-anna", "player/login", version: version)).Body!.Flag("NoChampions"));
    }

    [Fact]
    public async Task Neko_Nova_only_exists_in_the_old_version()
    {
        const string nova = "lol.1v1.playerskins.pack.nekonova";
        Task<(HttpStatusCode Status, JsonNode? Body)> Equip(string version) =>
            Call("test-anna", "player/skins/character/equip/list", new() { ["skinId"] = nova }, version);
        async Task<string> AsFriend(string version) => (await Call("test-ben", "friends/friendData", new() { ["ids"] = $"[\"{await Login("test-anna", "v4630")}\"]" }, version)).Body!.ToJsonString();

        Assert.Equal(HttpStatusCode.OK, (await Equip("v4630")).Status);
        var old = (await Call("test-anna", "player/login", version: "v4630")).Body!["Skins"]!;
        Assert.Equal((nova, 1), (old.Str("EquippedCharacterSkin"), old.List("CharacterSkins").Count(id => (string?)id == nova)));
        Assert.Contains(nova, await AsFriend("v4630"));
        Assert.DoesNotContain(nova, await AsFriend("v4720"));
        Assert.DoesNotContain(nova, (await Call("test-anna", "player/login")).Body!.ToJsonString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Equip("v4720")).Status);

        var config = (await Call("test-anna", "remoteConfig/fetch")).Body!;
        Assert.Contains(nova, (string)config["ProductsV8"]!);
        Assert.DoesNotContain(nova, (string)config["ProductsV9"]!);
    }

    [Fact]
    public async Task The_old_version_gets_the_season_that_is_running()
    {
        var config = (await Call("test-anna", "remoteConfig/fetch")).Body!;
        var pass = JsonNode.Parse((string)config["BattlePassV3"]!)!["Configs"]![(string)config["BattlePassID"]!]!;
        var running = (await Call("test-anna", "battlePass/getActivePassConfig")).Body!;
        Assert.Equal(running.ToJsonString(), pass.ToJsonString());
    }

    [Fact]
    public async Task Accounts_survive_a_restart()
    {
        var id = await Login("test-anna");
        Assert.Equal(HttpStatusCode.OK, (await Call("test-anna", "player/nickname", new() { ["nickname"] = "Anna" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Call("test-anna", "player/nickname", new() { ["nickname"] = "<size=99>" })).Status);
        await Stop();
        await Start();
        var (_, player) = await Call("test-anna", "player/login");
        Assert.Equal((id, "Anna"), (player!["GeneralData"]!.Str("ID"), player["GeneralData"]!.Str("Nickname")));
    }

    /// <summary>The game shows a new name even when it's refused, so a name its box allows has to be saved.</summary>
    [Theory]
    [InlineData("x")]
    [InlineData(":3")]
    [InlineData("twelve chars")]
    public async Task Any_name_the_game_lets_you_type_is_kept(string name)
    {
        await Login("test-anna");
        Assert.Equal(HttpStatusCode.OK, (await Call("test-anna", "player/nickname", new() { ["nickname"] = name })).Status);
        Assert.Equal(name, (await Call("test-anna", "player/login")).Body!["GeneralData"]!.Str("Nickname"));
    }

    [Fact]
    public async Task The_admin_panel_saves_for_you_and_refuses_everyone_else()
    {
        var id = await Login("test-anna");
        using var http = new HttpClient { BaseAddress = new($"http://{Host}:{GameApi.Port}") };
        Assert.Contains("1V1Reborn", await http.GetStringAsync("/"));

        // Through a tunnel every visitor looks local, so the headers have to give them away.
        foreach (var (header, value) in new[] { ("X-Forwarded-For", "203.0.113.9"), ("CF-Connecting-IP", "203.0.113.9"), ("Host", "evil.example") })
        {
            using var outside = new HttpRequestMessage(HttpMethod.Get, "/admin");
            outside.Headers.Add(header, value);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(outside)).StatusCode);
        }
        Assert.False(AdminModel.IsLocal(new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse("192.168.1.9") }, Request = { Host = new("127.0.0.1") } }));

        // Another website can make your browser send this, but it can't know the token.
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/admin?handler=Everything", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = id }))).StatusCode);

        async Task<string> Press(string button, Dictionary<string, string> form)
        {
            var token = System.Text.RegularExpressions.Regex.Match(await http.GetStringAsync("/admin"), "__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)").Groups[1].Value;
            var answer = await http.PostAsync("/admin?handler=" + button, new FormUrlEncodedContent(new Dictionary<string, string>(form) { ["id"] = id, ["__RequestVerificationToken"] = token }));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return await answer.Content.ReadAsStringAsync();
        }
        await Press("Everything", []);
        await Press("Name", new() { ["name"] = "A & B" });
        Assert.Contains("A &amp; B", await http.GetStringAsync("/"));
        await Press("Money", new() { ["coins"] = "5", ["tokens"] = "7" });
        foreach (var bad in new[] { "", "-1", "lots", "99999999999" }) Assert.Contains("role=\"alert\"", await Press("Money", new() { ["coins"] = bad, ["tokens"] = "7" }));

        var player = (await Call("test-anna", "player/login")).Body!;
        Assert.Equal(("A & B", 5, 7), (player["GeneralData"]!.Str("Nickname"), player["GeneralData"]!.Int("HardCurrency"), player["GeneralData"]!.Int("LoLTokens")));
        Assert.NotNull(player["Equipment"]!["Equipment"]!["lol.1v1.weapons.rpg"]);
    }

    [Fact]
    public async Task You_can_only_equip_what_you_own()
    {
        await Login("test-anna");
        Task<(HttpStatusCode Status, JsonNode?)> Equip(string id, int type, int slot) =>
            Call("test-anna", "equipment/equipItem", new() { ["item"] = $$"""{"ItemId":"{{id}}","Type":{{type}},"Slot":{{slot}}}""" });
        Assert.Equal(HttpStatusCode.OK, (await Equip("lol.1v1.weapons.scar", 0, 2)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Equip("lol.1v1.weapons.rpg", 0, 0)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Equip("lol.1v1.weapons.scar", 1, 0)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Equip("lol.1v1.weapons.scar", 0, 99)).Status);
    }

    [Fact]
    public async Task Friends_need_both_sides()
    {
        string anna = await Login("test-anna"), ben = await Login("test-ben");
        Assert.Equal(HttpStatusCode.BadRequest, (await Call("test-anna", "friends/accept", new() { ["friendId"] = ben })).Status);
        await Call("test-anna", "friends/invite", new() { ["friendId"] = ben });
        Assert.Equal(anna, (await Call("test-ben", "friends")).Body!.List("PendingInvites")[0]!.Str("UserId"));
        await Call("test-ben", "friends/accept", new() { ["friendId"] = anna });
        foreach (var (user, other) in new[] { ("test-anna", ben), ("test-ben", anna) })
        {
            var list = (await Call(user, "friends")).Body!;
            Assert.Equal(other, Assert.Single(list.List("Friends"))!.Str("UserId"));
            Assert.Empty(list.List("PendingInvites").Concat(list.List("SentInvites")));
        }
    }

    [Fact]
    public async Task Two_players_get_matched_and_hear_each_other()
    {
        await Login("test-anna");
        await Login("test-ben");
        var (annaMaster, annaToken) = Connect("test-anna");
        var (benMaster, benToken) = Connect("test-ben");
        using var _ = annaMaster;
        using var __ = benMaster;
        Dictionary<byte, object?> search = new() { [245] = "R >= 900 AND R <= 1100 AND C0 = '1v1'", [213] = "sql", [212] = (byte)2 };
        Assert.Equal(32760, annaMaster.Ask(225, search).Result);

        // Anna makes the room. Like the game, she only names the lobby when she joins it.
        annaMaster.Ask(229, new() { [213] = "sql", [212] = (byte)2 });
        var created = annaMaster.Ask(227, new() { [255] = "duel" });
        Assert.Equal($"{Host}:{PhotonServer.GamePort}", created.Params[230]);
        using var anna = new Client(PhotonServer.GamePort);
        anna.Ask(230, new() { [221] = annaToken });
        var props = new Table { [(byte)255] = (byte)2, [(byte)253] = true, [(byte)254] = true, ["C0"] = "1v1", ["R"] = 1000, [(byte)250] = new[] { "C0", "R" } };
        Assert.Equal(1, anna.Ask(227, new() { [255] = "duel", [248] = props, [249] = new Table { [(byte)255] = "Anna" } }).Params[254]);

        // A different mode doesn't find it, the right one does.
        Assert.Equal(32760, benMaster.Ask(225, new(search) { [245] = "C0 = 'Showdown'" }).Result);
        Assert.Equal("duel", benMaster.Ask(225, search).Params[255]);
        using var ben = new Client(PhotonServer.GamePort);
        ben.Ask(230, new() { [221] = benToken });
        Assert.Equal(2, ben.Ask(226, new() { [255] = "duel", [249] = new Table { [(byte)255] = "Ben" } }).Params[254]);
        Assert.Equal(1, anna.Wait(4, 255).Params[254]);
        Assert.Equal(2, anna.Wait(4, 255).Params[254]);

        ben.Send(253, new() { [244] = (byte)42, [245] = "bang" });
        var heard = anna.Wait(4, 42).Params;
        Assert.Equal((2, "bang"), (heard[254], heard[245]));
        anna.Send(252, new() { [251] = new Table { ["score"] = 1 }, [250] = true });
        Assert.Equal(1, ((Table)ben.Wait(4, 253).Params[251]!)["score"]);

        anna.Dispose();
        var left = ben.Wait(4, 254).Params;
        Assert.Equal((1, 2), (left[254], left[203]));
    }

    [Fact]
    public async Task Players_with_different_trophies_get_matched_while_the_room_is_still_being_made()
    {
        await Login("test-anna");
        await Login("test-ben");
        var (annaMaster, annaToken) = Connect("test-anna");
        var (benMaster, _) = Connect("test-ben");
        using var a = annaMaster;
        using var b = benMaster;
        Dictionary<byte, object?> lobby = new() { [213] = "sql", [212] = (byte)2 };
        annaMaster.Ask(229, lobby);
        annaMaster.Ask(227, new() { [255] = "trophies" });

        // Ben has 0 trophies and searches before Anna, who has 20, is in her room.
        benMaster.Send(225, new(lobby) { [245] = "0 >= C1 AND 0 <= C2 AND C0 = '1v1_Clash'" });
        benMaster.Ask(218, new());
        using var anna = new Client(PhotonServer.GamePort);
        anna.Ask(230, new() { [221] = annaToken });
        var props = new Table { [(byte)255] = (byte)2, ["C0"] = "1v1_Clash", ["C1"] = 10, ["C2"] = 30 };
        Assert.Equal(0, anna.Ask(227, new() { [255] = "trophies", [248] = props }).Result);

        var found = benMaster.Wait(3, 225);
        Assert.Equal(0, found.Result);
        Assert.Equal("trophies", found.Params[255]);
    }

    [Fact]
    public async Task Chat_shows_friends_online_and_delivers_invites()
    {
        string anna = await Login("test-anna"), ben = await Login("test-ben");
        Client Chat(string id)
        {
            using var name = new Client(PhotonServer.ChatPort);
            var token = name.Ask(230, new() { [225] = id }).Params[221];
            var client = new Client(PhotonServer.ChatPort);
            Assert.Equal(0, client.Ask(230, new() { [221] = token }).Result);
            return client;
        }
        using (var stranger = new Client(PhotonServer.ChatPort)) Assert.NotEqual(0, stranger.Ask(230, new() { [225] = "someone-else" }).Result);
        using var annaChat = Chat(anna);
        annaChat.Ask(6, new() { [11] = new[] { ben } });
        var benChat = Chat(ben);
        benChat.Ask(5, new() { [10] = 2, [12] = true });
        var status = annaChat.Wait(4, 4).Params;
        Assert.Equal((ben, 2), (status[5], status[10]));
        benChat.Send(3, new() { [225] = anna, [3] = "join my party" });
        var letter = annaChat.Wait(4, 2).Params;
        Assert.Equal((ben, "join my party"), (letter[5], letter[3]));
        benChat.Dispose();
        Assert.Equal(0, annaChat.Wait(4, 4).Params[10]);
    }

    [Fact]
    public void Broken_packets_dont_take_the_server_down()
    {
        foreach (var junk in new byte[][] { [1, 2, 3, 4, 5, 6], [0xFB, 0x7F, 0xFF, 0xFF, 0xFF, 0, 0], [0xFB, 0, 0, 0, 12, 0, 1, 0xF3, 2, 230, 200, 200] })
        {
            using var tcp = new TcpClient(Host, PhotonServer.NamePort) { ReceiveTimeout = 5000 };
            tcp.GetStream().Write(junk);
            Assert.Equal(0, tcp.GetStream().Read(new byte[16]));
        }
        using var name = new Client(PhotonServer.NamePort);
        Assert.Equal(0, name.Ask(220, []).Result);
    }
}
