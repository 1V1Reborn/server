using System.Net;
using System.Security.Cryptography;

namespace OneVOne.Photon;

/// <summary>Stands in for Photon Cloud's name, master and game servers.</summary>
sealed class PhotonServer(Players players, IConfiguration config, ILogger<PhotonServer> log)
{
    public const int NamePort = 4533, MasterPort = 4530, GamePort = 4531, ChatPort = 4532;
    public static readonly TimeSpan JoinWindow = TimeSpan.FromSeconds(30);
    const int MaxCachedEvents = 10_000;
    const string Region = "eu";

    const short InvalidOperation = -2, UnknownOperation = -1, InvalidAuthentication = 32767, NoMatchFound = 32760,
        GameDoesNotExist = 32758, GameClosed = 32764, GameFull = 32765, GameIdAlreadyExists = 32766, AlreadyJoined = 32746;

    // shortcut: one lock for every room, move to a lock per room if hundreds of players start lagging each other.
    readonly Lock _lock = new();
    readonly Dictionary<string, Room> _rooms = [];
    readonly Dictionary<string, string> _tokens = [];
    readonly HashSet<Peer> _online = [];
    readonly ChatServer _chat = new(players);

    public (int Players, int Rooms) Count()
    {
        lock (_lock) return (_online.Select(p => p.UserId).Distinct().Count(), _rooms.Count);
    }

    public void Handle(Peer peer, Operation op)
    {
        lock (_lock)
        {
            if (op.Code != 230 && op.Code != 220 && peer.UserId == null)
            {
                peer.Respond(op, code: InvalidOperation, message: "Authenticate first");
                return;
            }
            switch (peer.Port)
            {
                case NamePort: HandleName(peer, op); break;
                case MasterPort: HandleMaster(peer, op); break;
                case ChatPort: _chat.Handle(peer, op, Address(peer, ChatPort)); break;
                default: HandleGame(peer, op); break;
            }
        }
    }

    public void Disconnected(Peer peer)
    {
        lock (_lock)
        {
            Leave(peer);
            _online.Remove(peer);
            _chat.Disconnected(peer);
        }
    }

    string Address(Peer peer, int port)
    {
        var local = peer.LocalAddress.IsIPv4MappedToIPv6 ? peer.LocalAddress.MapToIPv4() : peer.LocalAddress;
        return $"{config["PublicHost"] ?? local.ToString()}:{port}";
    }

    bool Authenticate(Peer peer, Operation op)
    {
        peer.UserId = op.Get<string>(221) is { } token
            ? _tokens.GetValueOrDefault(token)
            : players.FromPhotonAuth(op.Get<string>(216));
        if (peer.UserId == null) peer.Respond(op, code: InvalidAuthentication, message: "Unknown player");
        return peer.UserId != null;
    }

    void HandleName(Peer peer, Operation op)
    {
        if (op.Code == 220)
            peer.Respond(op, new() { [210] = new[] { Region }, [230] = new[] { Address(peer, MasterPort) } });
        else if (op.Code != 230)
            peer.Respond(op, code: UnknownOperation, message: "Unknown operation");
        else if (Authenticate(peer, op))
        {
            // One live token per player, so this can't grow past the number of accounts.
            foreach (var old in _tokens.Where(t => t.Value == peer.UserId).Select(t => t.Key).ToList()) _tokens.Remove(old);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            _tokens[token] = peer.UserId!;
            peer.Respond(op, new() { [230] = Address(peer, MasterPort), [221] = token, [225] = peer.UserId });
        }
    }

    void HandleMaster(Peer peer, Operation op)
    {
        switch (op.Code)
        {
            case 230:
                if (!Authenticate(peer, op)) break;
                _online.Add(peer);
                peer.Respond(op, new() { [225] = peer.UserId });
                var inRooms = _rooms.Values.Sum(r => r.Actors.Count);
                peer.SendEvent(226, new() { [229] = inRooms, [228] = _rooms.Count, [227] = _online.Count(p => p.Port == MasterPort) });
                break;
            case 229:
                peer.Lobby = (op.Get<string>(213) ?? "", op.Get<byte>(212));
                peer.Respond(op);
                break;
            case 228:
                peer.Lobby = ("", 0);
                peer.Respond(op);
                break;
            case 218:
                peer.Respond(op);
                break;
            case 222:
                var friends = op.Get<string[]>(1) ?? [];
                peer.Respond(op, new()
                {
                    [1] = friends.Select(f => _online.Any(p => p.UserId == f)).ToArray(),
                    [2] = friends.Select(f => _online.FirstOrDefault(p => p.UserId == f && p.Room != null)?.Room!.Name ?? "").ToArray()
                });
                break;
            case 225: JoinRandom(peer, op); break;
            case 226:
                var wanted = op.Get<string>(255) ?? "";
                var room = FindRoom(wanted);
                if (room == null && op.Get<byte>(215) == 1 && wanted != "") room = AddRoom(wanted, LobbyOf(peer, op));
                if (room == null) peer.Respond(op, code: GameDoesNotExist, message: "Game does not exist");
                else if (!Reject(peer, op, room)) SendToRoom(peer, op, room);
                break;
            case 227:
                var name = op.Get<string>(255) ?? Guid.NewGuid().ToString();
                if (FindRoom(name) != null) peer.Respond(op, code: GameIdAlreadyExists, message: "A game with that name already exists");
                else SendToRoom(peer, op, AddRoom(name, LobbyOf(peer, op)));
                break;
            default:
                log.LogWarning("Unhandled Photon master operation {Code}", op.Code);
                peer.Respond(op, code: UnknownOperation, message: "Unknown operation");
                break;
        }
    }

    static (string, byte) LobbyOf(Peer peer, Operation op) => op.Get<string>(213) is { } name ? (name, op.Get<byte>(212)) : peer.Lobby;

    Room AddRoom(string name, (string, byte) lobby) => _rooms[name] = new Room(name, lobby);

    Room? FindRoom(string name)
    {
        foreach (var dead in _rooms.Values.Where(r => r.Actors.Count == 0 && r.Expires < DateTime.UtcNow).ToList()) _rooms.Remove(dead.Name);
        return _rooms.GetValueOrDefault(name);
    }

    void SendToRoom(Peer peer, Operation op, Room room)
    {
        // Holds the seat while the client reconnects to the game port, so a second player can't be matched into it.
        room.Joining[peer.UserId!] = DateTime.UtcNow + JoinWindow;
        peer.Respond(op, new() { [230] = Address(peer, GamePort), [255] = room.Name });
    }

    void JoinRandom(Peer peer, Operation op)
    {
        Func<Table, bool> filter;
        try { filter = LobbyFilter.Parse(op.Get<string>(245) ?? ""); }
        catch (FormatException e)
        {
            log.LogWarning("Unsupported lobby filter: {Reason}", e.Message);
            peer.Respond(op, code: InvalidOperation, message: e.Message);
            return;
        }
        var expected = op.Get<Table>(248) ?? [];
        var party = (op.Get<string[]>(238) ?? []).Append(peer.UserId!).ToArray();
        var lobby = LobbyOf(peer, op);
        // C1 and C2 are the trophy range. The game searches once and then waits in its own room, so with few players it only keeps friends apart.
        var room = _rooms.Values
            .Where(r => r.Listed && r.Lobby == lobby && filter(new Table(r.Props) { ["C1"] = int.MinValue, ["C2"] = int.MaxValue }) && r.Fits(party))
            .Where(r => r.Actors.Values.All(a => a.UserId != peer.UserId))
            .Where(r => expected.All(e => Same(r.Props.GetValueOrDefault(e.Key), e.Value)))
            .MaxBy(r => r.Actors.Count);
        if (room != null) SendToRoom(peer, op, room);
        else if (_rooms.Values.Any(r => !r.Created && r.Lobby == lobby && r.Expires > DateTime.UtcNow)) _ = SearchAgain(peer, op);
        else peer.Respond(op, code: NoMatchFound, message: "No match found");
    }

    /// <summary>Someone is still on their way into a new room, and its mode isn't known until they're in.</summary>
    async Task SearchAgain(Peer peer, Operation op)
    {
        await Task.Delay(100);
        lock (_lock) if (_online.Contains(peer)) JoinRandom(peer, op);
    }

    static bool Reject(Peer peer, Operation op, Room room)
    {
        var party = (op.Get<string[]>(238) ?? []).Append(peer.UserId!);
        var (code, message) =
            room.Actors.Values.Any(a => a.UserId == peer.UserId) ? (AlreadyJoined, "This player is already in the room") :
            !room.Open ? (GameClosed, "Game closed") :
            !room.Fits(party) ? (GameFull, "Game full") : ((short)0, "");
        if (code != 0) peer.Respond(op, code: code, message: message);
        return code != 0;
    }

    void HandleGame(Peer peer, Operation op)
    {
        switch (op.Code)
        {
            case 230:
                if (!Authenticate(peer, op)) break;
                _online.Add(peer);
                peer.Respond(op);
                break;
            case 226 or 227: Enter(peer, op); break;
            case 254:
                peer.Respond(op);
                Leave(peer);
                break;
            case 252 when peer.Room != null: SetProperties(peer, peer.Room, op); break;
            case 253 when peer.Room != null: RaiseEvent(peer, peer.Room, op); break;
            case 248 when peer.Room != null:
                // An empty list means every group, a missing one means no change.
                if (op.Get<byte[]>(239) is { } remove) { if (remove.Length == 0) peer.Groups.Clear(); else peer.Groups.ExceptWith(remove); }
                if (op.Get<byte[]>(238) is { } add) peer.Groups.UnionWith(add.Length == 0 ? Enumerable.Range(1, 255).Select(g => (byte)g) : add);
                break;
            case 252 or 253 or 248:
                peer.Respond(op, code: InvalidOperation, message: "Join a room first");
                break;
            default:
                log.LogWarning("Unhandled Photon game operation {Code}", op.Code);
                peer.Respond(op, code: UnknownOperation, message: "Unknown operation");
                break;
        }
    }

    void Enter(Peer peer, Operation op)
    {
        var name = op.Get<string>(255) ?? "";
        var room = FindRoom(name);
        var mayCreate = op.Code == 227 || op.Get<byte>(215) == 1;
        if (peer.Room != null || name == "")
        {
            peer.Respond(op, code: InvalidOperation, message: "Can't join that room from here");
            return;
        }
        if (op.Code == 227 && room is { Created: true })
        {
            peer.Respond(op, code: GameIdAlreadyExists, message: "A game with that name already exists");
            return;
        }
        if (room is not { Created: true } && !mayCreate)
        {
            peer.Respond(op, code: GameDoesNotExist, message: "Game does not exist");
            return;
        }
        room ??= AddRoom(name, LobbyOf(peer, op));
        if (!room.Created)
        {
            room.Created = true;
            room.Props = new Table(op.Get<Table>(248) ?? []);
            room.Flags = (RoomFlags)op.Get<int>(191);
            room.EmptyTtl = Math.Clamp(op.Get<int>(236), 0, 300_000);
            if (op.Get<string[]>(238) is { } party) room.Props[Room.ExpectedUsers] = party;
        }
        else if (Reject(peer, op, room)) return;

        var props = new Table(op.Get<Table>(249) ?? []);
        if (room.Flags.HasFlag(RoomFlags.PublishUserId)) props[(byte)253] = peer.UserId;
        var others = new Table();
        foreach (var other in room.Actors.Values) others[other.Nr] = other.Props;

        var actor = new Actor(++room.LastActorNr, peer.UserId!, peer, props);
        room.Actors[actor.Nr] = actor;
        room.Joining.Remove(peer.UserId!);
        if (room.Actors.Count == 1) room.Props[Room.MasterClientId] = actor.Nr;
        peer.Room = room;
        peer.ActorNr = actor.Nr;

        var numbers = room.Actors.Keys.ToArray();
        peer.Respond(op, new() { [254] = actor.Nr, [252] = numbers, [249] = others, [248] = room.Props, [191] = (int)room.Flags });
        if (!room.Flags.HasFlag(RoomFlags.SuppressRoomEvents))
            room.Broadcast(255, new() { [254] = actor.Nr, [249] = props, [252] = numbers });
        foreach (var cached in room.Cache) peer.SendEvent(cached.Code, EventParams(cached.Sender, cached.Data));
        log.LogInformation("{User} joined room {Room} ({Count} in room)", peer.UserId, room.Name, numbers.Length);
    }

    static void LeaveRoom(Peer peer, Room room)
    {
        room.Actors.Remove(peer.ActorNr);
        if (room.Flags.HasFlag(RoomFlags.DeleteCacheOnLeave)) room.Cache.RemoveAll(e => e.Sender == peer.ActorNr);
        peer.Room = null;
        if (room.Actors.Count == 0) return;

        var left = new Dictionary<byte, object?> { [254] = peer.ActorNr, [252] = room.Actors.Keys.ToArray(), [233] = false };
        if (room.MasterId == peer.ActorNr) left[203] = room.Props[Room.MasterClientId] = room.Actors.Keys.First();
        if (!room.Flags.HasFlag(RoomFlags.SuppressRoomEvents)) room.Broadcast(254, left);
    }

    void Leave(Peer peer)
    {
        if (peer.Room is not { } room) return;
        LeaveRoom(peer, room);
        log.LogInformation("{User} left room {Room}", peer.UserId, room.Name);
        if (room.Actors.Count > 0) return;
        if (room.EmptyTtl == 0) _rooms.Remove(room.Name);
        else room.Expires = DateTime.UtcNow.AddMilliseconds(room.EmptyTtl);
    }

    static void SetProperties(Peer peer, Room room, Operation op)
    {
        var target = op.Get<int>(254);
        var props = target == 0 ? room.Props : room.Actors.GetValueOrDefault(target)?.Props;
        if (props == null || op.Get<Table>(251) is not { } changes)
        {
            peer.Respond(op, code: InvalidOperation, message: "Nothing to set");
            return;
        }
        if (op.Get<Table>(231) is { } expected && !expected.All(e => Same(props.GetValueOrDefault(e.Key), e.Value)))
        {
            peer.Respond(op, code: InvalidOperation, message: "Properties changed since you read them");
            return;
        }
        foreach (var (key, value) in changes)
            if (value == null && room.Flags.HasFlag(RoomFlags.DeleteNullProps)) props.Remove(key);
            else props[key] = value;
        peer.Respond(op);
        if (op.Get<bool>(250))
            room.Broadcast(253, new() { [254] = peer.ActorNr, [253] = target, [251] = changes },
                except: room.Flags.HasFlag(RoomFlags.BroadcastPropsToAll) ? 0 : peer.ActorNr);
    }

    static Dictionary<byte, object?> EventParams(int sender, Raw? data)
    {
        var parameters = new Dictionary<byte, object?> { [254] = sender };
        if (data != null) parameters[245] = data;
        return parameters;
    }

    void RaiseEvent(Peer peer, Room room, Operation op)
    {
        var code = op.Get<byte>(244);
        var data = op.Get<Raw>(245);
        var targets = op.Get<int[]>(252);
        switch (op.Get<byte>(247))
        {
            case 0: break;
            case 4 or 5 when room.Cache.Count >= MaxCachedEvents:
                log.LogWarning("Room {Room} hit the cached event limit", room.Name);
                break;
            case 4: room.Cache.Add(new(code, peer.ActorNr, data)); break;
            case 5: room.Cache.Add(new(code, 0, data)); break;
            case 6:
                var filter = data == null ? null : new GpReader(data.Bytes).Read() as Table;
                room.Cache.RemoveAll(e => (code == 0 || e.Code == code) && (targets == null || targets.Contains(e.Sender)) && Matches(e.Data, filter));
                return;
            case 7:
                room.Cache.RemoveAll(e => e.Sender != 0 && !room.Actors.ContainsKey(e.Sender));
                return;
            default:
                log.LogWarning("Unhandled Photon cache option {Option}", op.Get<byte>(247));
                return;
        }

        var group = op.Get<byte>(240);
        var receivers = op.Get<byte>(246);
        var body = Peer.EventBody(code, EventParams(peer.ActorNr, data));
        foreach (var actor in room.Actors.Values)
        {
            var wanted = targets != null ? targets.Contains(actor.Nr)
                : group != 0 ? actor.Nr != peer.ActorNr && actor.Peer.Groups.Contains(group)
                : receivers switch { 1 => true, 2 => actor.Nr == room.MasterId, _ => actor.Nr != peer.ActorNr };
            if (wanted) actor.Peer.SendMessage(4, body, channel: op.Channel);
        }
    }

    static bool Matches(Raw? data, Table? filter) =>
        filter == null || (data != null && new GpReader(data.Bytes).Read() is Table table && filter.All(f => Same(table.GetValueOrDefault(f.Key), f.Value)));

    static bool Same(object? a, object? b) =>
        new GpWriter().Value(a).ToArray().AsSpan().SequenceEqual(new GpWriter().Value(b).ToArray());
}
