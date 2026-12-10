using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Coral.WinApp.Bridge;

public readonly record struct AttendanceUdpListenerStatus(
    bool IsListening,
    int Port,
    long ReceivedPacketCount,
    DateTimeOffset? LastPacketAt,
    string? LastSource,
    string? Error);

public readonly record struct AttendanceUdpPacket(DateTimeOffset ReceivedAt, string Source, int Length, string Payload);

/// <summary>
/// Receives Realand real-time attendance datagrams. Packet contents are deliberately not retained
/// until the vendor protocol is validated, preventing accidental collection of biometric data.
/// </summary>
public sealed class AttendanceUdpListener : IAsyncDisposable
{
    private const int MaximumRetainedPackets = 200;
    private readonly object _gate = new();
    private readonly Queue<AttendanceUdpPacket> _packets = new();
    private UdpClient? _client;
    private CancellationTokenSource? _cancellation;
    private Task? _receiveTask;
    private AttendanceUdpListenerStatus _status = new(false, 0, 0, null, null, null);

    public AttendanceUdpListenerStatus Status
    {
        get { lock (_gate) return _status; }
    }

    public IReadOnlyList<AttendanceUdpPacket> Packets
    {
        get { lock (_gate) return _packets.ToArray(); }
    }

    public void Start(int port)
    {
        lock (_gate)
        {
            if (_client is not null) return;
            try
            {
                _client = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                _cancellation = new CancellationTokenSource();
                _status = new AttendanceUdpListenerStatus(true, port, 0, null, null, null);
                _receiveTask = ReceiveLoopAsync(_client, _cancellation.Token);
            }
            catch (SocketException ex)
            {
                _status = new AttendanceUdpListenerStatus(false, port, 0, null, null, ex.Message);
            }
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var received = await client.ReceiveAsync(cancellationToken);
                lock (_gate)
                {
                    _packets.Enqueue(new AttendanceUdpPacket(DateTimeOffset.UtcNow, received.RemoteEndPoint.ToString(), received.Buffer.Length, FormatPayload(received.Buffer)));
                    while (_packets.Count > MaximumRetainedPackets) _packets.Dequeue();
                    _status = _status with
                    {
                        ReceivedPacketCount = _status.ReceivedPacketCount + 1,
                        LastPacketAt = DateTimeOffset.UtcNow,
                        LastSource = received.RemoteEndPoint.ToString(),
                        Error = null
                    };
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { }
        catch (SocketException ex)
        {
            lock (_gate) _status = _status with { IsListening = false, Error = ex.Message };
        }
    }

    private static string FormatPayload(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        if (text.All(character => !char.IsControl(character) || character is '\r' or '\n' or '\t')) return text;
        return Convert.ToHexString(payload);
    }

    public async ValueTask DisposeAsync()
    {
        UdpClient? client;
        CancellationTokenSource? cancellation;
        Task? receiveTask;
        lock (_gate)
        {
            client = _client;
            cancellation = _cancellation;
            receiveTask = _receiveTask;
            _client = null;
            _cancellation = null;
            _receiveTask = null;
            _status = _status with { IsListening = false };
        }

        cancellation?.Cancel();
        client?.Dispose();
        if (receiveTask is not null)
        {
            try { await receiveTask; }
            catch (OperationCanceledException) { }
        }
        cancellation?.Dispose();
    }
}
