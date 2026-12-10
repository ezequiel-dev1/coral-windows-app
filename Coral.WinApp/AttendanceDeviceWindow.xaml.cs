using System.Windows;
using System.Windows.Threading;
using Coral.WinApp.Bridge;
using Coral.WinApp.Infrastructure;

namespace Coral.WinApp;

public partial class AttendanceDeviceWindow : Window
{
    private readonly DispatcherTimer _udpStatusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public AttendanceDeviceWindow(BridgeHost bridge)
    {
        InitializeComponent();
        var viewModel = new AttendanceDeviceViewModel(bridge);
        DataContext = viewModel;
        _udpStatusTimer.Tick += async (_, _) => await viewModel.RefreshUdpStatusAsync();
        Loaded += async (_, _) =>
        {
            await viewModel.RefreshUdpStatusAsync();
            _udpStatusTimer.Start();
        };
    }

    private void Window_Closed(object? sender, EventArgs e) => _udpStatusTimer.Stop();
}

internal sealed class AttendanceDeviceViewModel : ObservableObject
{
    private readonly BridgeHost _bridge;
    private bool _enabled;
    private string _name = "Reloj de asistencia", _ip = "192.168.86.102", _port = "5500", _udpListenPort = "5055", _status = "Configura la IP del lector y el puerto UDP donde Coral recibirá los eventos.", _packetLog = "Aún no hay paquetes UDP recibidos.";
    private bool _listenForRealtimeEvents;

    public AttendanceDeviceViewModel(BridgeHost bridge)
    {
        _bridge = bridge;
        var settings = bridge.GetAttendanceDeviceOptions();
        _enabled = settings.Enabled;
        _name = settings.Name;
        _ip = string.IsNullOrWhiteSpace(settings.Ip) ? "192.168.86.102" : settings.Ip;
        _port = settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _listenForRealtimeEvents = settings.ListenForRealtimeEvents;
        _udpListenPort = settings.UdpListenPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => Enabled);
        RefreshUdpStatusCommand = new AsyncRelayCommand(RefreshUdpStatusAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
    }

    public bool Enabled { get => _enabled; set { if (SetProperty(ref _enabled, value)) TestConnectionCommand.NotifyCanExecuteChanged(); } }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Ip { get => _ip; set => SetProperty(ref _ip, value); }
    public string Port { get => _port; set => SetProperty(ref _port, value); }
    public bool ListenForRealtimeEvents { get => _listenForRealtimeEvents; set => SetProperty(ref _listenForRealtimeEvents, value); }
    public string UdpListenPort { get => _udpListenPort; set => SetProperty(ref _udpListenPort, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string PacketLog { get => _packetLog; private set => SetProperty(ref _packetLog, value); }
    public AsyncRelayCommand TestConnectionCommand { get; }
    public AsyncRelayCommand RefreshUdpStatusCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }

    private bool TryGetEndpoint(out int port)
    {
        if (!int.TryParse(Port, out port) || port is < 1 or > 65535 || !System.Net.IPAddress.TryParse(Ip, out _))
        {
            Status = "Ingresa una dirección IPv4 o IPv6 y un puerto TCP válidos.";
            return false;
        }
        return true;
    }

    private async Task TestConnectionAsync()
    {
        if (!TryGetEndpoint(out var port)) return;
        Status = "Probando conexión TCP…";
        try { await BridgeHost.TestAttendanceDeviceConnectionAsync(Ip, port); Status = $"Conectado a {Ip}:{port}. No se envió ningún comando al lector."; }
        catch (Exception ex) { Status = $"No se pudo conectar a {Ip}:{port}. {ex.Message}"; }
    }

    public Task RefreshUdpStatusAsync()
    {
        var listener = _bridge.GetAttendanceUdpListenerStatus();
        var packets = _bridge.GetAttendanceUdpPackets();
        PacketLog = packets.Count == 0
            ? "Aún no hay paquetes UDP recibidos."
            : string.Join("\n\n", packets.Select(packet => $"{packet.ReceivedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}  {packet.Source}  ({packet.Length} bytes)\n{packet.Payload}"));
        Status = listener.IsListening
            ? $"Escuchando UDP en el puerto {listener.Port}. Paquetes recibidos: {listener.ReceivedPacketCount}. Último origen: {listener.LastSource ?? "ninguno"}."
            : listener.Error is null
                ? $"El receptor UDP no está activo. Guarda la configuración y reinicia Coral para escuchar en el puerto {listener.Port}."
                : $"El receptor UDP no pudo iniciarse: {listener.Error}";
        return Task.CompletedTask;
    }

    private Task SaveAsync()
    {
        if (Enabled && !TryGetEndpoint(out _)) return Task.CompletedTask;
        try
        {
            _bridge.SaveAttendanceDeviceOptions(new AttendanceDeviceOptions { Enabled = Enabled, Name = Name.Trim() is { Length: > 0 } name ? name : "Reloj de asistencia", Ip = Ip.Trim(), Port = int.TryParse(Port, out var port) ? port : 5500, ListenForRealtimeEvents = ListenForRealtimeEvents, UdpListenPort = int.TryParse(UdpListenPort, out var udpPort) ? udpPort : 5055 });
            Status = "Configuración guardada. Reinicia Coral para aplicar el receptor UDP.";
        }
        catch (Exception ex) { Status = $"No se pudo guardar la configuración. {ex.Message}"; }
        return Task.CompletedTask;
    }
}
