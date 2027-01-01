using System.Security.Cryptography;

namespace OneVOne.Photon;

/// <summary>Stands in for Photon Chat: who's online, plus friend and party invites. Runs inside PhotonServer's lock.</summary>
sealed class ChatServer(Players players)
{
    const byte SendPrivate = 3, UpdateStatus = 5, AddFriends = 6, RemoveFriends = 7;
    const byte PrivateMessage = 2, StatusUpdate = 4;
    const byte Message = 3, Sender = 5, MessageId = 8, Status = 10, Friends = 11, SkipMessage = 12;

    sealed class User(Peer peer)
    {
        public Peer Peer => peer;
        public int Status;
        public object? Message;
        public readonly HashSet<string> Watching = [];
    }

    readonly Dictionary<string, string> _tokens = [];
    readonly Dictionary<string, User> _users = [];
    int _lastMessage;

    public void Handle(Peer peer, Operation op, string address)
    {
        if (op.Code == 230) Authenticate(peer, op, address);
        else if (!_users.TryGetValue(peer.UserId!, out var user) || user.Peer != peer) peer.Respond(op, code: -2, message: "Authenticate first");
        else
        {
            switch (op.Code)
            {
                case SendPrivate when op.Get<string>(225) is { } target && op.Params.TryGetValue(Message, out var message):
                    Dictionary<byte, object?> letter = new() { [Message] = message, [Sender] = peer.UserId, [MessageId] = ++_lastMessage, [225] = target };
                    // The sender gets a copy too, that's how the client knows it went out.
                    peer.SendEvent(PrivateMessage, letter);
                    if (target != peer.UserId && _users.TryGetValue(target, out var receiver)) receiver.Peer.SendEvent(PrivateMessage, letter);
                    break;
                case UpdateStatus:
                    user.Status = op.Get<int>(Status);
                    if (!op.Get<bool>(SkipMessage)) user.Message = op.Params.GetValueOrDefault(Message);
                    Announce(peer.UserId!, user);
                    break;
                case AddFriends:
                    foreach (var id in (op.Get<string[]>(Friends) ?? []).Take(1000))
                        if (user.Watching.Add(id) && _users.TryGetValue(id, out var friend)) SendStatus(peer, id, friend);
                    break;
                case RemoveFriends:
                    user.Watching.ExceptWith(op.Get<string[]>(Friends) ?? []);
                    break;
            }
            peer.Respond(op);
        }
    }

    void Authenticate(Peer peer, Operation op, string address)
    {
        if (op.Get<string>(221) is { } token)
        {
            if (!_tokens.Remove(token, out var id)) { peer.Respond(op, code: 32767, message: "Unknown player"); return; }
            peer.UserId = id;
            _users[id] = new User(peer);
            peer.Respond(op);
            return;
        }
        var claimed = op.Get<string>(225);
        if (claimed == null || !players.LastAddress.TryGetValue(claimed, out var seen) || !seen.Equals(peer.RemoteAddress))
        {
            peer.Respond(op, code: 32767, message: "Log in to the game first");
            return;
        }
        foreach (var old in _tokens.Where(t => t.Value == claimed).Select(t => t.Key).ToList()) _tokens.Remove(old);
        var fresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _tokens[fresh] = claimed;
        peer.Respond(op, new() { [230] = address, [221] = fresh, [225] = claimed });
    }

    public void Disconnected(Peer peer)
    {
        if (peer.UserId is not { } id || !_users.TryGetValue(id, out var user) || user.Peer != peer) return;
        _users.Remove(id);
        user.Status = 0;
        user.Message = null;
        Announce(id, user);
    }

    void Announce(string id, User user)
    {
        foreach (var other in _users.Values.Where(u => u.Watching.Contains(id))) SendStatus(other.Peer, id, user);
    }

    static void SendStatus(Peer to, string id, User user)
    {
        Dictionary<byte, object?> status = new() { [Sender] = id, [Status] = user.Status };
        if (user.Message != null) status[Message] = user.Message;
        to.SendEvent(StatusUpdate, status);
    }
}
