using System.Text;
using System.Windows;
using System.Windows.Threading;
using Coral.WinApp.Bridge;
using Coral.WinApp.Infrastructure;
using Microsoft.Win32;

namespace Coral.WinApp;

public partial class AttendanceDeviceWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    public AttendanceDeviceWindow(BridgeHost bridge)
    {
        InitializeComponent();
        var vm = new AttendanceDeviceViewModel(bridge); DataContext = vm;
        _timer.Tick += async (_, _) => await vm.RefreshAsync();
        Loaded += async (_, _) => { await vm.RefreshAsync(); _timer.Start(); };
    }
    private void Window_Closed(object? sender, EventArgs e) => _timer.Stop();
}

internal sealed class AttendanceDeviceViewModel : ObservableObject
{
    private readonly BridgeHost _bridge;
    private bool _enabled, _listen;
    private string _name="Reloj de asistencia", _ip="192.168.86.102", _port="5500", _number="1", _key="", _udpPort="5055", _apiKey="", _status="Configura el lector para empezar.", _packetLog="Aún no hay eventos UDP decodificados.", _sdkLog="Las acciones del SDK son de solo lectura, excepto sincronizar la hora.";
    public AttendanceDeviceViewModel(BridgeHost bridge)
    {
        _bridge=bridge; var s=bridge.GetAttendanceDeviceOptions();
        _enabled=s.Enabled; _name=s.Name; _ip=s.Ip; _port=s.Port.ToString(); _number=s.DeviceNumber.ToString(); _key=s.CommunicationKey; _listen=s.ListenForRealtimeEvents; _udpPort=s.UdpListenPort.ToString(); _apiKey=bridge.GetAttendanceApiKey();
        TestCommand=new AsyncRelayCommand(TestAsync); SaveCommand=new AsyncRelayCommand(SaveAsync); DashboardCommand=new AsyncRelayCommand(DashboardAsync); SyncTimeCommand=new AsyncRelayCommand(SyncTimeAsync); HistoryCommand=new AsyncRelayCommand(HistoryAsync); UsersCommand=new AsyncRelayCommand(UsersAsync); AuditCommand=new AsyncRelayCommand(AuditAsync); ExportCommand=new AsyncRelayCommand(ExportAsync);
    }
    public bool Enabled { get=>_enabled; set=>SetProperty(ref _enabled,value); } public string Name {get=>_name;set=>SetProperty(ref _name,value);} public string Ip {get=>_ip;set=>SetProperty(ref _ip,value);} public string Port {get=>_port;set=>SetProperty(ref _port,value);} public string DeviceNumber {get=>_number;set=>SetProperty(ref _number,value);} public string CommunicationKey {get=>_key;set=>SetProperty(ref _key,value);} public bool ListenForRealtimeEvents {get=>_listen;set=>SetProperty(ref _listen,value);} public string UdpListenPort {get=>_udpPort;set=>SetProperty(ref _udpPort,value);} public string ApiKey {get=>_apiKey;private set=>SetProperty(ref _apiKey,value);} public string DeviceConfigurationSummary => $"{(Enabled ? "Habilitado" : "Deshabilitado")} · {Ip}:{Port} · Dispositivo {DeviceNumber} · UDP {(ListenForRealtimeEvents ? UdpListenPort : "desactivado")} · Clave de comunicación configurada: {(string.IsNullOrWhiteSpace(CommunicationKey) ? "no" : "sí")}"; public string Status {get=>_status;private set=>SetProperty(ref _status,value);} public string PacketLog {get=>_packetLog;private set=>SetProperty(ref _packetLog,value);} public string SdkLog {get=>_sdkLog;private set=>SetProperty(ref _sdkLog,value);}
    public AsyncRelayCommand TestCommand {get;} public AsyncRelayCommand SaveCommand {get;} public AsyncRelayCommand DashboardCommand {get;} public AsyncRelayCommand SyncTimeCommand {get;} public AsyncRelayCommand HistoryCommand {get;} public AsyncRelayCommand UsersCommand {get;} public AsyncRelayCommand AuditCommand {get;} public AsyncRelayCommand ExportCommand {get;}
    private bool Options(out AttendanceDeviceOptions o)
    {
        o=default!;
        if(!System.Net.IPAddress.TryParse(Ip,out _) || !int.TryParse(Port,out var port) || port is <1 or >65535 || !int.TryParse(DeviceNumber,out var number) || number<1 || !int.TryParse(UdpListenPort,out var udp) || udp is <1 or >65535) { Status="Revisa IP, puertos y número de dispositivo."; return false; }
        o=new AttendanceDeviceOptions { Enabled=Enabled, Name=string.IsNullOrWhiteSpace(Name)?"Reloj de asistencia":Name.Trim(), Ip=Ip.Trim(), Port=port, DeviceNumber=number, CommunicationKey=CommunicationKey, ListenForRealtimeEvents=ListenForRealtimeEvents, UdpListenPort=udp }; return true;
    }
    public Task RefreshAsync()
    {
        var l=_bridge.GetAttendanceUdpListenerStatus(); var p=_bridge.GetAttendanceUdpPackets();
        PacketLog=p.Count==0?"Aún no hay eventos UDP decodificados.":string.Join("\n\n",p.Select(x=>$"{x.ReceivedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}  {x.Source}\n{x.Payload}"));
        Status=l.IsListening?$"Escuchando UDP en {l.Port}. Datagramas: {l.ReceivedPacketCount}. Eventos únicos: {p.Count}.":l.Error is null?$"UDP no está activo. Guarda y reinicia Coral para escuchar en {l.Port}.":$"Error UDP: {l.Error}"; return Task.CompletedTask;
    }
    private async Task TestAsync() { if(!Options(out var o))return; try { await BridgeHost.TestAttendanceDeviceConnectionAsync(o.Ip,o.Port); Status=$"Conectado a {o.Ip}:{o.Port}. No se envió ningún comando."; } catch(Exception ex) { Status=$"No se pudo conectar: {ex.Message}"; } }
    private Task SaveAsync() { if(!Options(out var o))return Task.CompletedTask; try {_bridge.SaveAttendanceDeviceOptions(o);Status="Configuración guardada. Reinicia Coral para aplicar cambios de UDP.";}catch(Exception ex){Status=$"No se pudo guardar: {ex.Message}";} return Task.CompletedTask; }
    private AttendanceDeviceSdkClient? Client() => Options(out var o)?new AttendanceDeviceSdkClient(o):null;
    private async Task DashboardAsync() { var c=Client();if(c is null)return;try{var d=await c.GetDashboardAsync();SdkLog=$"Resumen del dispositivo\nHora: {d.DeviceTime:yyyy-MM-dd HH:mm:ss}\nRegistros de asistencia: {d.AttendanceRecordCount}\nRegistros administrativos: {d.AuditRecordCount}\nUsuarios: {d.UserCount}";}catch(Exception ex){SdkLog=$"No se pudo leer el resumen: {ex.Message}";} }
    private async Task SyncTimeAsync() { var c=Client();if(c is null)return;try{var t=await c.SynchronizeTimeAsync();SdkLog=$"Hora sincronizada: {t:yyyy-MM-dd HH:mm:ss}";}catch(Exception ex){SdkLog=$"No se pudo sincronizar: {ex.Message}";} }
    private async Task HistoryAsync() { var c=Client();if(c is null)return;try{var r=await c.GetAttendanceHistoryAsync(new DateTime(2010,1,1),new DateTime(2099,12,31,23,59,59));SdkLog="Historial de asistencia (solo lectura)\n"+string.Join("\n",r.Select(x=>$"{x.DeviceTime:yyyy-MM-dd HH:mm:ss}\t{x.UserId}\t{x.Status}\t{x.Verification}"));}catch(Exception ex){SdkLog=$"No se pudo descargar el historial: {ex.Message}";} }
    private async Task UsersAsync() { var c=Client();if(c is null)return;try{var r=await c.GetUsersAsync();SdkLog="Usuarios (solo lectura; sin huellas)\n"+string.Join("\n",r.Select(x=>$"{x.UserId}\t{x.Name}"));}catch(Exception ex){SdkLog=$"No se pudo leer usuarios: {ex.Message}";} }
    private async Task AuditAsync() { var c=Client();if(c is null)return;try{var r=await c.GetAuditHistoryAsync(new DateTime(2010,1,1),new DateTime(2099,12,31,23,59,59));SdkLog="Auditoría administrativa\n"+string.Join("\n",r.Select(x=>$"{x.DeviceTime:yyyy-MM-dd HH:mm:ss}\tAdmin {x.AdministratorId}\tUsuario {x.UserId}\tOperación {x.Operation}\tVerificación {x.Verification}"));}catch(Exception ex){SdkLog=$"No se pudo descargar auditoría: {ex.Message}";} }
    private Task ExportAsync() { var d=new Microsoft.Win32.SaveFileDialog{Filter="CSV (*.csv)|*.csv",FileName=$"asistencia-{DateTime.Now:yyyyMMdd-HHmm}.csv"};if(d.ShowDialog()==true){var rows=_bridge.GetAttendanceUdpPackets().Select(x=>$"{x.ReceivedAt:O},\"{x.Payload.Replace("\n"," | ").Replace("\"","\"\"")}\"");File.WriteAllText(d.FileName,"Fecha de recepción,Evento\r\n"+string.Join("\r\n",rows),new UTF8Encoding(true));Status=$"CSV exportado: {d.FileName}";}return Task.CompletedTask;}
}
