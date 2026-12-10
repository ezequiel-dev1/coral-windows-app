using System.Net;
using Riss.Devices;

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
/// Receives and decodes Realand ZDC2911 real-time attendance datagrams with the vendor SDK.
/// It retains attendance metadata only; fingerprint templates are never requested or retained.
/// </summary>
public sealed class AttendanceUdpListener : IAsyncDisposable
{
    private const int MaximumRetainedPackets = 200;
    private readonly object _gate = new();
    private readonly Queue<AttendanceUdpPacket> _packets = new();
    private Zd2911Monitor? _monitor;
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
            if (_monitor is not null) return;
            try
            {
                var monitorOptions = new Riss.Devices.Monitor
                {
                    UDPAddress = GetLocalIPv4Address(),
                    UDPPort = port,
                    Mode = 0
                };
                _monitor = Zd2911Monitor.CreateZd2911Monitor(monitorOptions);
                _monitor.ReceiveHandler += OnRecordReceived;
                _monitor.OpenListen();
                _status = new AttendanceUdpListenerStatus(true, port, 0, null, null, null);
            }
            catch (Exception ex)
            {
                _status = new AttendanceUdpListenerStatus(false, port, 0, null, null, ex.Message);
            }
        }
    }

    private void OnRecordReceived(object? sender, ReceiveEventArg eventArgs)
    {
        var record = eventArgs.record;
        var receivedAt = DateTimeOffset.UtcNow;
        var payload = $"Dispositivo: {record.DN}\nUsuario: {record.DIN}\nEstado: {DescribeStatus(record.Verify)}\nVerificación: {DescribeVerification(record.Action)}\nFecha del lector: {record.Clock:yyyy-MM-dd HH:mm:ss}";
        lock (_gate)
        {
            _packets.Enqueue(new AttendanceUdpPacket(receivedAt, record.DN.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, payload));
            while (_packets.Count > MaximumRetainedPackets) _packets.Dequeue();
            _status = _status with
            {
                ReceivedPacketCount = _status.ReceivedPacketCount + 1,
                LastPacketAt = receivedAt,
                LastSource = $"Dispositivo {record.DN}",
                Error = null
            };
        }
    }

    private static string GetLocalIPv4Address()
    {
        var address = Dns.GetHostAddresses(Dns.GetHostName()).FirstOrDefault(value => value.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(value));
        return address?.ToString() ?? throw new InvalidOperationException("No se encontró una dirección IPv4 LAN para escuchar los eventos UDP.");
    }

    private static string DescribeStatus(int value) => value switch
    {
        0 => "Registro",
        1 => "Entrada",
        2 => "Salida",
        3 => "Entrada de cliente",
        4 => "Salida de cliente",
        5 => "Salida",
        6 => "Regreso",
        _ => $"Código {value}"
    };

    private static string DescribeVerification(int value)
    {
        var methods = new List<string>();
        if ((value & 1) != 0) methods.Add("Huella");
        if ((value & 2) != 0) methods.Add("Contraseña");
        if ((value & 4) != 0) methods.Add("Tarjeta");
        if ((value & 8) != 0) methods.Add("Identificación");
        return methods.Count == 0 ? $"Código {value}" : string.Join(" + ", methods);
    }

    public async ValueTask DisposeAsync()
    {
        Zd2911Monitor? monitor;
        lock (_gate)
        {
            monitor = _monitor;
            _monitor = null;
            _status = _status with { IsListening = false };
        }

        if (monitor is not null)
        {
            monitor.ReceiveHandler -= OnRecordReceived;
            monitor.CloseListen();
        }
        await ValueTask.CompletedTask;
    }
}
