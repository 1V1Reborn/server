namespace OneVOne.Photon;

sealed record Actor(int Nr, string UserId, Peer Peer, Table Props);

sealed record CachedEvent(byte Code, int Sender, Raw? Data);

[Flags]
enum RoomFlags { DeleteCacheOnLeave = 2, SuppressRoomEvents = 4, PublishUserId = 8, DeleteNullProps = 16, BroadcastPropsToAll = 32 }

sealed class Room(string name, (string Name, byte Type) lobby)
{
    public const byte MaxPlayers = 255, IsVisible = 254, IsOpen = 253, MasterClientId = 248, ExpectedUsers = 247;

    public readonly string Name = name;
    public readonly (string Name, byte Type) Lobby = lobby;
    public readonly SortedDictionary<int, Actor> Actors = [];
    public readonly Dictionary<string, DateTime> Joining = [];
    public readonly List<CachedEvent> Cache = [];
    public Table Props = [];
    public RoomFlags Flags;
    public int EmptyTtl;
    public DateTime Expires = DateTime.UtcNow + PhotonServer.JoinWindow;
    public int LastActorNr;
    public bool Created;

    public bool Open => Props.GetValueOrDefault(IsOpen) is not false;
    public bool Listed => Created && Actors.Count > 0 && Open && Props.GetValueOrDefault(IsVisible) is not false;
    public int MasterId => Props.GetValueOrDefault(MasterClientId) as int? ?? 0;

    /// <summary>Counts players in the room, on their way in, and holding a reserved (party) slot.</summary>
    public bool Fits(IEnumerable<string> users)
    {
        var max = Props.GetValueOrDefault(MaxPlayers) as byte? ?? 0;
        if (max == 0) return true;
        var now = DateTime.UtcNow;
        return Actors.Values.Select(a => a.UserId)
            .Concat(Joining.Where(j => j.Value > now).Select(j => j.Key))
            .Concat(Props.GetValueOrDefault(ExpectedUsers) as string[] ?? [])
            .Concat(users).Distinct().Count() <= max;
    }

    public void Broadcast(byte code, Dictionary<byte, object?> parameters, int except = 0, byte channel = 0)
    {
        var body = Peer.EventBody(code, parameters);
        foreach (var actor in Actors.Values)
            if (actor.Nr != except) actor.Peer.SendMessage(4, body, channel: channel);
    }
}
