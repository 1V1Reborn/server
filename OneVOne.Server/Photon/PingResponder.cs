using System.Net;
using System.Net.Sockets;

namespace OneVOne.Photon;

/// <summary>The game pings each region over UDP before connecting. It only wants its packet back.</summary>
sealed class PingResponder(IPAddress listen, ILogger<PingResponder> log) : BackgroundService
{
    const int PacketLength = 13;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var socket = new UdpClient(new IPEndPoint(listen, 5055));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var ping = await socket.ReceiveAsync(stop);
                if (ping.Buffer.Length == PacketLength) await socket.SendAsync(ping.Buffer, ping.RemoteEndPoint, stop);
            }
            // Windows reports a client that closed its socket early as an error on our next receive.
            catch (SocketException e) { log.LogDebug("Ping failed: {Reason}", e.Message); }
        }
    }
}
