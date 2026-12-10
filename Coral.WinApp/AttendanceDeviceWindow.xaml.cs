using System.Windows;
using Coral.WinApp.Bridge;
using Coral.WinApp.Infrastructure;

namespace Coral.WinApp;

public partial class AttendanceDeviceWindow : Window
{
    public AttendanceDeviceWindow(BridgeHost bridge)
    {
        InitializeComponent();
        DataContext = new AttendanceDeviceViewModel(bridge);
    }
}

internal sealed class AttendanceDeviceViewModel : ObservableObject
{
    private readonly BridgeHost _bridge;
    private bool _enabled;
    private string _name = "Reloj de asistencia", _ip = "", _port = "4370", _status = "Configura la dirección IP que aparece en el menú de red del lector.";

    public AttendanceDeviceViewModel(BridgeHost bridge)
    {
        _bridge = bridge;
        var settings = bridge.GetAttendanceDeviceOptions();
        _enabled = settings.Enabled;
        _name = settings.Name;
        _ip = settings.Ip;
        _port = settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => Enabled);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
    }

    public bool Enabled { get => _enabled; set { if (SetProperty(ref _enabled, value)) TestConnectionCommand.NotifyCanExecuteChanged(); } }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Ip { get => _ip; set => SetProperty(ref _ip, value); }
    public string Port { get => _port; set => SetProperty(ref _port, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public AsyncRelayCommand TestConnectionCommand { get; }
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

    private Task SaveAsync()
    {
        if (Enabled && !TryGetEndpoint(out _)) return Task.CompletedTask;
        try
        {
            _bridge.SaveAttendanceDeviceOptions(new AttendanceDeviceOptions { Enabled = Enabled, Name = Name.Trim() is { Length: > 0 } name ? name : "Reloj de asistencia", Ip = Ip.Trim(), Port = int.TryParse(Port, out var port) ? port : 4370 });
            Status = "Configuración guardada. Se aplicará al reiniciar Coral.";
        }
        catch (Exception ex) { Status = $"No se pudo guardar la configuración. {ex.Message}"; }
        return Task.CompletedTask;
    }
}
