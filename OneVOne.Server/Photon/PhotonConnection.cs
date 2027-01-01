using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;

namespace OneVOne.Photon;

/// <summary>One client socket. The game opens a new one for the name server, the master server and each room.</summary>
sealed class Peer(ConnectionContext connection)
{
    readonly Channel<byte[]> _outbox = Channel.CreateBounded<byte[]>(4096);

    public int Port { get; } = ((IPEndPoint)connection.LocalEndPoint!).Port;
    public IPAddress LocalAddress { get; } = ((IPEndPoint)connection.LocalEndPoint!).Address;
    public IPAddress RemoteAddress { get; } = ((IPEndPoint)connection.RemoteEndPoint!).Address;
    public PhotonCipher? Cipher;
    public string? UserId;
    public Room? Room;
    public int ActorNr;
    public (string Name, byte Type) Lobby = ("", 0);
    public readonly HashSet<byte> Groups = [];
    public ChannelReader<byte[]> Outbox => _outbox.Reader;

    // A client that can't drain 4096 messages is gone, and letting it lag would hold stale state for everyone.
    public void Send(byte[] data) { if (!_outbox.Writer.TryWrite(data)) connection.Abort(); }
    public void Close() => _outbox.Writer.TryComplete();

    public void SendMessage(byte type, ReadOnlySpan<byte> body, bool encrypt = false, byte channel = 0)
    {
        var payload = encrypt ? Cipher!.Encrypt(body) : body;
        var frame = new byte[9 + payload.Length];
        frame[0] = 0xFB;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), frame.Length);
        frame[5] = channel;
        frame[6] = 1;
        frame[7] = 0xF3;
        frame[8] = encrypt ? (byte)(type | 0x80) : type;
        payload.CopyTo(frame.AsSpan(9));
        Send(frame);
    }

    public void Respond(Operation op, Dictionary<byte, object?>? parameters = null, short code = 0, string? message = null)
    {
        var body = new GpWriter().Byte(op.Code).Byte((byte)code).Byte((byte)(code >> 8)).Value(message).Params(parameters ?? []).ToArray();
        SendMessage(op.Internal ? (byte)7 : (byte)3, body, op.Encrypted);
    }

    public void SendEvent(byte code, Dictionary<byte, object?> parameters, byte channel = 0) =>
        SendMessage(4, EventBody(code, parameters), channel: channel);

    public static byte[] EventBody(byte code, Dictionary<byte, object?> parameters) =>
        new GpWriter().Byte(code).Params(parameters).ToArray();
}

sealed record Operation(byte Code, Dictionary<byte, object?> Params, bool Internal, bool Encrypted, byte Channel)
{
    public T? Get<T>(byte key) => Params.TryGetValue(key, out var value) && value is T typed ? typed : default;
}

/// <summary>TCP framing: 0xFB + length + channel + delivery mode, except pings, which are a bare 0xF0 + timestamp.</summary>
sealed class PhotonHandler(PhotonServer server, ILogger<PhotonHandler> log) : ConnectionHandler
{
    const int MaxFrame = 1 << 20;
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    public override async Task OnConnectedAsync(ConnectionContext connection)
    {
        var peer = new Peer(connection);
        var sending = SendLoop(connection, peer);
        try
        {
            await ReceiveLoop(connection, peer);
        }
        catch (Exception e) when (e is FormatException or System.Security.Cryptography.CryptographicException)
        {
            log.LogWarning("Dropped a Photon client on port {Port}: {Reason}", peer.Port, e.Message);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ConnectionAbortedException) { }
        finally
        {
            server.Disconnected(peer);
            peer.Close();
            await sending;
        }
    }

    static async Task SendLoop(ConnectionContext connection, Peer peer)
    {
        try
        {
            await foreach (var data in peer.Outbox.ReadAllAsync())
                await connection.Transport.Output.WriteAsync(data, connection.ConnectionClosed);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ConnectionAbortedException) { }
    }

    async Task ReceiveLoop(ConnectionContext connection, Peer peer)
    {
        var input = connection.Transport.Input;
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
            idle.CancelAfter(IdleTimeout);
            var result = await input.ReadAsync(idle.Token);
            var buffer = result.Buffer;
            while (TryReadFrame(ref buffer, out var frame)) Handle(peer, frame);
            input.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted) return;
        }
    }

    static bool TryReadFrame(ref ReadOnlySequence<byte> buffer, out byte[] frame)
    {
        frame = [];
        if (buffer.Length < 5) return false;
        Span<byte> head = stackalloc byte[5];
        buffer.Slice(0, 5).CopyTo(head);
        var length = head[0] switch
        {
            0xF0 => 5,
            0xFB => BinaryPrimitives.ReadInt32BigEndian(head[1..]),
            _ => throw new FormatException("not Photon traffic")
        };
        if (head[0] == 0xFB && length is < 9 or > MaxFrame) throw new FormatException("bad frame length");
        if (buffer.Length < length) return false;
        frame = buffer.Slice(0, length).ToArray();
        buffer = buffer.Slice(length);
        return true;
    }

    void Handle(Peer peer, byte[] frame)
    {
        if (frame[0] == 0xF0)
        {
            var pong = new byte[9];
            pong[0] = 0xF0;
            BinaryPrimitives.WriteInt32BigEndian(pong.AsSpan(1), Environment.TickCount);
            frame.AsSpan(1, 4).CopyTo(pong.AsSpan(5));
            peer.Send(pong);
            return;
        }

        if (frame[7] != 0xF3) throw new FormatException("bad message header");
        var encrypted = (frame[8] & 0x80) != 0;
        var type = frame[8] & 0x7F;
        ReadOnlySpan<byte> body = frame.AsSpan(9);
        if (encrypted) body = (peer.Cipher ?? throw new FormatException("encrypted message before key exchange")).Decrypt(body);

        switch (type)
        {
            case 0:
                peer.SendMessage(1, [0]);
                break;
            case 2 or 6:
                var reader = new GpReader(body);
                var code = reader.Byte();
                // Event payloads (245) are only forwarded, so they stay as the sender's bytes.
                var op = new Operation(code, reader.Params(rawKey: code == 253 ? (byte)245 : null), type == 6, encrypted, frame[5]);
                if (type == 2) server.Handle(peer, op);
                else if (code == 0)
                {
                    peer.Cipher = new PhotonCipher(op.Get<byte[]>(1) ?? throw new FormatException("key exchange without a key"));
                    peer.Respond(op, new() { [1] = peer.Cipher.PublicKey });
                }
                break;
            default:
                throw new FormatException($"unexpected message type {type}");
        }
    }
}
