using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Coral.WinApp.Bridge;

public sealed class BridgeHost : IAsyncDisposable
{
    private const string ProductionAdminOrigin = "https://admin.coral.restaurant";
    private const string UatAdminOrigin = "https://admin-uat.coral.restaurant";
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private WebApplication? _application;
    private AttendanceUdpListener? _attendanceUdpListener;
    public bool IsRunning => _application is not null;
    public UpdateOptions UpdateOptions => Options().Updates;
    public string SettingsPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Coral", "PrinterBridge", "settings.json");

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_application is not null) return;
        EnsureSettingsFile();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddJsonFile(SettingsPath, optional: false, reloadOnChange: false);
        var options = builder.Configuration.Get<BridgeOptions>() ?? throw new InvalidOperationException("Falta la configuración del puente de impresión.");
        if (BridgeOptionsValidator.Validate(options) is { } error) throw new InvalidOperationException(error);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new RollingFileLoggerProvider(Path.Combine(Path.GetDirectoryName(SettingsPath)!, "logs")));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IPrinterClient, TcpPrinterClient>();
        builder.Services.AddSingleton<PrintCoordinator>();
        builder.WebHost.ConfigureKestrel(server => { server.Listen(IPAddress.Loopback, options.Http.Port); server.Limits.MaxRequestBodySize = 64 * 1024; server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10); });
        var application = builder.Build();
        ConfigureRoutes(application, options, this);
        await application.StartAsync(cancellationToken);
        _application = application;
        if (options.AttendanceDevice.Enabled && options.AttendanceDevice.ListenForRealtimeEvents)
        {
            _attendanceUdpListener = new AttendanceUdpListener();
            _attendanceUdpListener.Start(options.AttendanceDevice.UdpListenPort);
        }
    }

    public async Task TestConnectionAsync(PrinterTarget target, CancellationToken cancellationToken = default) => await Coordinator().ExecuteAsync(target, ReadOnlyMemory<byte>.Empty, cancellationToken);
    public async Task TestPrintAsync(PrinterTarget target, CancellationToken cancellationToken = default) => await Coordinator().ExecuteAsync(target, EscPosRenderer.TestReceipt(target.ToString()), cancellationToken);
    public async Task OpenDrawerAsync(CancellationToken cancellationToken = default) => await Coordinator().ExecuteAsync(PrinterTarget.Register, EscPosRenderer.DrawerPulse(Options().Printers.Register.DrawerPin), cancellationToken);

    public async Task<PrinterConnectivity> CheckPrinterConnectivityAsync(CancellationToken cancellationToken = default)
    {
        var printers = Options().Printers;
        var kitchenPing = PingAsync(printers.Kitchen.Ip, cancellationToken);
        var registerPing = PingAsync(printers.Register.Ip, cancellationToken);
        await Task.WhenAll(kitchenPing, registerPing);
        return new PrinterConnectivity(await kitchenPing, await registerPing);
    }

    public AttendanceDeviceOptions GetAttendanceDeviceOptions() => Options().AttendanceDevice;
    public string GetAttendanceApiKey() => Options().AttendanceApiKey;
    public AttendanceUdpListenerStatus GetAttendanceUdpListenerStatus() => _attendanceUdpListener?.Status ?? new AttendanceUdpListenerStatus(false, Options().AttendanceDevice.UdpListenPort, 0, null, null, null);
    public IReadOnlyList<AttendanceUdpPacket> GetAttendanceUdpPackets() => _attendanceUdpListener?.Packets ?? [];

    /// <summary>Safely verifies a TCP listener without sending a device command or reading biometric data.</summary>
    public static async Task TestAttendanceDeviceConnectionAsync(string ip, int port, CancellationToken cancellationToken = default)
    {
        if (!IPAddress.TryParse(ip, out _) || port is < 1 or > 65535) throw new ArgumentException("Ingresa una dirección IP y un puerto válidos.");
        using var client = new System.Net.Sockets.TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try { await client.ConnectAsync(ip, port, timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new TimeoutException("El reloj no respondió en 3 segundos."); }
    }

    public void SaveAttendanceDeviceOptions(AttendanceDeviceOptions device)
    {
        if (device.Enabled && (!IPAddress.TryParse(device.Ip, out _) || device.Port is < 1 or > 65535 || device.UdpListenPort is < 1 or > 65535)) throw new ArgumentException("Ingresa una dirección IP y puertos válidos.");
        var settings = JsonNode.Parse(File.ReadAllText(SettingsPath))?.AsObject() ?? throw new InvalidOperationException("No se pudo leer la configuración local.");
        settings["AttendanceDevice"] = JsonSerializer.SerializeToNode(device);
        File.WriteAllText(SettingsPath, settings.ToJsonString(IndentedJsonOptions) + Environment.NewLine);
    }

    public async ValueTask DisposeAsync()
    {
        if (_attendanceUdpListener is not null)
        {
            await _attendanceUdpListener.DisposeAsync();
            _attendanceUdpListener = null;
        }
        if (_application is null) return;
        await _application.StopAsync();
        await _application.DisposeAsync();
        _application = null;
    }

    private PrintCoordinator Coordinator() => _application?.Services.GetRequiredService<PrintCoordinator>() ?? throw new InvalidOperationException("El puente no está en ejecución.");
    private BridgeOptions Options() => _application?.Services.GetRequiredService<BridgeOptions>() ?? throw new InvalidOperationException("El puente no está en ejecución.");
    private static Task<bool> PingAsync(string address, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        try
        {
            using var ping = new Ping();
            var result = await ping.SendPingAsync(address, 1_000);
            cancellationToken.ThrowIfCancellationRequested();
            return result.Status == IPStatus.Success;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }, cancellationToken);
    private void EnsureSettingsFile()
    {
        GrantUsersAccessWhenElevated();
        if (File.Exists(SettingsPath))
        {
            MigrateSettings();
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, $"{{\n  \"Http\": {{ \"Address\": \"127.0.0.1\", \"Port\": 8765 }},\n  \"AllowedOrigins\": [\"https://admin.coral.restaurant\", \"https://admin-uat.coral.restaurant\"],\n  \"AttendanceApiKey\": \"{GenerateApiKey()}\",\n  \"Printers\": {{ \"Kitchen\": {{ \"Ip\": \"10.0.0.100\", \"Port\": 9100, \"DrawerPin\": 0 }}, \"Register\": {{ \"Ip\": \"10.0.0.101\", \"Port\": 9100, \"DrawerPin\": 0 }} }},\n  \"AttendanceDevice\": {{ \"Enabled\": false, \"Name\": \"Reloj de asistencia\", \"Ip\": \"192.168.86.102\", \"Port\": 5500, \"ListenForRealtimeEvents\": true, \"UdpListenPort\": 5055 }},\n  \"Timeouts\": {{ \"ConnectSeconds\": 3, \"RetryWindowSeconds\": 120, \"WriteSeconds\": 5 }},\n  \"Updates\": {{ \"ManifestUrl\": \"https://updates.coral.restaurant/windows/stable.json\" }}\n}}\n");
    }

    /// <summary>When Coral runs elevated, let standard users modify the settings folder so later normal launches can migrate settings.json.</summary>
    private void GrantUsersAccessWhenElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
            var directory = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(directory);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls.exe", $"\"{directory}\" /grant *S-1-5-32-545:(OI)(CI)M /T /C /Q") { CreateNoWindow = true, UseShellExecute = false });
            process?.WaitForExit(30000);
        }
        catch (Exception)
        {
            // Best effort: permissions are only a convenience for non-elevated launches.
        }
    }
    private void MigrateSettings()
    {
        try
        {
            var settings = JsonNode.Parse(File.ReadAllText(SettingsPath))?.AsObject();
            if (settings is null) return;
            var origins = settings["AllowedOrigins"] as JsonArray;
            if (origins is null) return;

            var changed = false;
            if (settings["AttendanceApiKey"] is not JsonValue keyValue || !keyValue.TryGetValue<string>(out var key) || key.Length < 32)
            {
                settings["AttendanceApiKey"] = GenerateApiKey();
                changed = true;
            }
            foreach (var origin in new[] { ProductionAdminOrigin, UatAdminOrigin })
            {
                if (origins.Any(value => value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var configuredOrigin) && string.Equals(configuredOrigin, origin, StringComparison.Ordinal))) continue;
                origins.Add(origin);
                changed = true;
            }

            if (settings["AttendanceDevice"] is JsonObject attendance)
            {
                if (attendance["Ip"] is JsonValue ipValue && ipValue.TryGetValue<string>(out var ip) && string.IsNullOrWhiteSpace(ip))
                {
                    attendance["Ip"] = "192.168.86.102";
                    changed = true;
                }
                if (attendance["ListenForRealtimeEvents"] is null)
                {
                    attendance["ListenForRealtimeEvents"] = true;
                    changed = true;
                }
                if (attendance["UdpListenPort"] is null)
                {
                    if (attendance["Port"] is JsonValue portValue && portValue.TryGetValue<int>(out var port) && port == 4370) attendance["Port"] = 5500;
                    attendance["UdpListenPort"] = 5055;
                    changed = true;
                }
            }

            if (changed) File.WriteAllText(SettingsPath, settings.ToJsonString(IndentedJsonOptions) + Environment.NewLine);
        }
        catch (JsonException)
        {
            // Leave invalid settings untouched so the normal configuration validation reports the issue.
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // A read-only settings file (for example one created by an administrator) must not stop the bridge from starting; the migration is retried on the next start.
        }
    }

    private static void ConfigureRoutes(WebApplication app, BridgeOptions options, BridgeHost host)
    {
        app.Use(async (context, next) =>
        {
            var origin = context.Request.Headers.Origin.FirstOrDefault();
            if (origin is not null && !options.AllowedOrigins.Contains(origin, StringComparer.Ordinal)) { await Results.Json(new ApiResult(false, "Origen no permitido"), statusCode: 403).ExecuteAsync(context); return; }
            if (origin is not null) { context.Response.Headers.AccessControlAllowOrigin = origin; context.Response.Headers.Vary = "Origin"; context.Response.Headers.AccessControlAllowMethods = "GET, POST, DELETE, OPTIONS"; context.Response.Headers.AccessControlAllowHeaders = "Content-Type, X-Coral-Device-Key, X-Coral-Confirm-User-ID"; context.Response.Headers.Append("Access-Control-Allow-Private-Network", "true"); context.Response.Headers.AccessControlMaxAge = "600"; }
            if (HttpMethods.IsOptions(context.Request.Method)) { context.Response.StatusCode = 204; return; }
            await next();
        });
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/attendance")) { await next(); return; }
            var supplied = context.Request.Headers["X-Coral-Device-Key"].ToString();
            if (string.IsNullOrWhiteSpace(supplied) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(options.AttendanceApiKey))) { await Results.Json(new ApiResult(false, "No autorizado"), statusCode: 401).ExecuteAsync(context); return; }
            await next();
        });
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/attendance")) { await next(); return; }
            try { await next(); }
            catch (BadHttpRequestException ex) { await Results.Json(new ApiResult(false, "Solicitud no válida."), statusCode: ex.StatusCode).ExecuteAsync(context); }
            catch (Exception ex) when (!context.Response.HasStarted)
            {
                // Answer inside the CORS middleware so the browser can read the error instead of reporting a CORS failure.
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Attendance").LogError(ex, "Falló la solicitud {Method} {Path}", context.Request.Method, context.Request.Path.Value);
                await Results.Json(new ApiResult(false, ex.Message), statusCode: 500).ExecuteAsync(context);
            }
        });
        app.MapGet("/status", () => Results.Json(new ApiResult(true, "Puente en ejecución")));
        app.MapPost("/print/test", async (HttpContext context, PrintCoordinator coordinator) => await Execute(context, coordinator, await TargetFromBody(context.Request), target => EscPosRenderer.TestReceipt(target.ToString())));
        app.MapPost("/drawer/open", async (HttpContext context, PrintCoordinator coordinator) => await Execute(context, coordinator, (true, PrinterTarget.Register), _ => EscPosRenderer.DrawerPulse(options.Printers.Register.DrawerPin)));
        app.MapPost("/print", async (HttpContext context, PrintCoordinator coordinator) =>
        {
            try { using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted); if (!PrintJobParser.TryParse(body.RootElement, out var job, out var error)) return Results.Json(new ApiResult(false, error), statusCode: 400); return await Execute(context, coordinator, (true, job!.Printer), _ => EscPosRenderer.Render(job)); }
            catch (JsonException) { return Results.Json(new ApiResult(false, "El cuerpo debe ser JSON válido"), statusCode: 400); }
        });
        app.MapGet("/attendance/status", () => Results.Json(new { Listener = host.GetAttendanceUdpListenerStatus(), Events = host.GetAttendanceUdpPackets().Count }));
        app.MapGet("/attendance/events", () => Results.Json(host.GetAttendanceUdpPackets()));
        app.MapGet("/attendance/dashboard", async () => Results.Json(await new AttendanceDeviceSdkClient(options.AttendanceDevice).GetDashboardAsync()));
        app.MapGet("/attendance/history", async (DateTime? from, DateTime? to) => Results.Json(await new AttendanceDeviceSdkClient(options.AttendanceDevice).GetAttendanceHistoryAsync(from ?? new DateTime(2010, 1, 1), to ?? new DateTime(2099, 12, 31, 23, 59, 59))));
        app.MapGet("/attendance/users", async () => Results.Json(await new AttendanceDeviceSdkClient(options.AttendanceDevice).GetUsersAsync()));
        app.MapGet("/attendance/audit", async (DateTime? from, DateTime? to) => Results.Json(await new AttendanceDeviceSdkClient(options.AttendanceDevice).GetAuditHistoryAsync(from ?? new DateTime(2010, 1, 1), to ?? new DateTime(2099, 12, 31, 23, 59, 59))));
        app.MapPost("/attendance/device-time/sync", async () => Results.Json(new { DeviceTime = await new AttendanceDeviceSdkClient(options.AttendanceDevice).SynchronizeTimeAsync() }));
        app.MapPost("/attendance/users", async (AttendanceUserRequest request) =>
        {
            if (request.UserId == 0 || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 32) return Results.Json(new ApiResult(false, "UserId debe ser mayor que cero y Name debe tener entre 1 y 32 caracteres."), statusCode: 400);
            var user = await new AttendanceDeviceSdkClient(options.AttendanceDevice).ProvisionUserAsync(request.UserId, request.Name);
            return Results.Json(user, statusCode: 201);
        });
        app.MapDelete("/attendance/users/{userId:long}", async (long userId, HttpRequest request) =>
        {
            if (userId <= 0 || request.Headers["X-Coral-Confirm-User-ID"].ToString() != userId.ToString(System.Globalization.CultureInfo.InvariantCulture)) return Results.Json(new ApiResult(false, "Confirma la eliminación con X-Coral-Confirm-User-ID igual al ID del usuario."), statusCode: 400);
            await new AttendanceDeviceSdkClient(options.AttendanceDevice).DeleteUserAsync((ulong)userId);
            return Results.Json(new ApiResult(true, "Usuario eliminado del lector."));
        });
        app.MapGet("/attendance/events/export", () => Results.Text(ToAttendanceCsv(host.GetAttendanceUdpPackets()), "text/csv", Encoding.UTF8));
    }

    private static string ToAttendanceCsv(IReadOnlyList<AttendanceUdpPacket> packets) => "ReceivedAt,Source,Event\r\n" + string.Join("\r\n", packets.Select(packet => $"{packet.ReceivedAt:O},\"{packet.Source.Replace("\"", "\"\"")}\",\"{packet.Payload.Replace("\n", " | ").Replace("\"", "\"\"")}\""));
    private static string GenerateApiKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static async Task<IResult> Execute(HttpContext context, PrintCoordinator coordinator, (bool Valid, PrinterTarget Target) parsed, Func<PrinterTarget, byte[]> render)
    {
        if (!parsed.Valid) return Results.Json(new ApiResult(false, "\"printer\" debe ser kitchen o register"), statusCode: 400);
        try { await coordinator.ExecuteAsync(parsed.Target, render(parsed.Target), context.RequestAborted); return Results.Json(new ApiResult(true, "Comando enviado")); }
        catch (BridgeBusyException) { return Results.Json(new ApiResult(false, "El puente de impresión está ocupado; inténtalo de nuevo"), statusCode: 503); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.StatusCode(499); }
        catch (PrinterException ex) { return Results.Json(new ApiResult(false, ex.Message), statusCode: 502); }
    }

    private static async Task<(bool Valid, PrinterTarget Target)> TargetFromBody(HttpRequest request)
    {
        if (request.ContentLength is null or 0) return (true, PrinterTarget.Kitchen);
        try { using var body = await JsonDocument.ParseAsync(request.Body); if (!body.RootElement.TryGetProperty("printer", out var value)) return (true, PrinterTarget.Kitchen); return value.ValueKind == JsonValueKind.String && Enum.TryParse<PrinterTarget>(value.GetString(), true, out var target) ? (true, target) : (false, default); }
        catch (JsonException) { return (false, default); }
    }
}

public readonly record struct PrinterConnectivity(bool KitchenOnline, bool RegisterOnline);
