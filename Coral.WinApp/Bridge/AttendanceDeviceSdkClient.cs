using Riss.Devices;

namespace Coral.WinApp.Bridge;

public sealed record AttendanceDeviceDashboard(DateTime DeviceTime, int AttendanceRecordCount, int AuditRecordCount, int UserCount);
public sealed record AttendanceDeviceRecord(string DeviceNumber, string UserId, string Status, string Verification, DateTime DeviceTime);
public sealed record AttendanceDeviceUser(string UserId, string Name);
public sealed record AttendanceDeviceAuditRecord(string AdministratorId, string UserId, int Operation, int Verification, DateTime DeviceTime);

/// <summary>Read-only command client for the vendor ZDC2911 SDK. It never reads fingerprint templates or clears device data.</summary>
public sealed class AttendanceDeviceSdkClient
{
    private readonly AttendanceDeviceOptions _options;
    public AttendanceDeviceSdkClient(AttendanceDeviceOptions options) => _options = options;

    public Task<AttendanceDeviceDashboard> GetDashboardAsync() => Task.Run(() => WithConnection((connection, device) =>
    {
        var time = Get<DateTime>(connection, ref device, DeviceProperty.DeviceTime, new object());
        var attendance = GetCount(connection, ref device, DeviceProperty.AttRecordsCount);
        var audit = GetCount(connection, ref device, DeviceProperty.ManagementRecordsCount);
        var users = GetUserCount(connection, ref device);
        return new AttendanceDeviceDashboard(time, attendance, audit, users);
    }));

    public Task<DateTime> SynchronizeTimeAsync() => Task.Run(() => WithConnection((connection, device) =>
    {
        if (!connection.SetProperty(DeviceProperty.DeviceTime, new object(), device, new object())) throw new InvalidOperationException("El lector rechazó la sincronización de hora.");
        return Get<DateTime>(connection, ref device, DeviceProperty.DeviceTime, new object());
    }));

    public Task<IReadOnlyList<AttendanceDeviceRecord>> GetAttendanceHistoryAsync(DateTime from, DateTime to) => Task.Run(() => WithConnection((connection, device) =>
    {
        var records = GetRecords(connection, ref device, DeviceProperty.AttRecords, false, from, to);
        return (IReadOnlyList<AttendanceDeviceRecord>)records.Select(record => new AttendanceDeviceRecord(record.DN.ToString(), record.DIN.ToString(), DescribeStatus(record.Verify), DescribeVerification(record.Action), record.Clock)).ToArray();
    }));

    public Task<IReadOnlyList<AttendanceDeviceAuditRecord>> GetAuditHistoryAsync(DateTime from, DateTime to) => Task.Run(() => WithConnection((connection, device) =>
    {
        var records = GetRecords(connection, ref device, DeviceProperty.ManagementRecords, false, from, to);
        return (IReadOnlyList<AttendanceDeviceAuditRecord>)records.Select(record => new AttendanceDeviceAuditRecord(record.MDIN.ToString(), record.DIN.ToString(), record.Action, record.Verify, record.Clock)).ToArray();
    }));

    public Task<IReadOnlyList<AttendanceDeviceUser>> GetUsersAsync() => Task.Run(() => WithConnection((connection, device) =>
    {
        // Confirm that the SDK session is live before asking for users. Some empty readers reject both
        // Enrolls and Status, so Status cannot be used to distinguish an empty directory here.
        object deviceTime = new object();
        if (!connection.GetProperty(DeviceProperty.DeviceTime, new object(), ref device, ref deviceTime)) throw new InvalidOperationException("El lector no respondió al consultar su hora.");
        object data = new object();
        if (!connection.GetProperty(DeviceProperty.Enrolls, (ulong)0, ref device, ref data))
        {
            return (IReadOnlyList<AttendanceDeviceUser>)[];
        }
        var users = (List<Riss.Devices.User>)data;
        return (IReadOnlyList<AttendanceDeviceUser>)users.Select(user => new AttendanceDeviceUser(user.DIN.ToString(), user.UserName ?? "")).ToArray();
    }));

    /// <summary>Creates or updates the non-biometric user profile. Fingerprints are enrolled at the reader itself.</summary>
    public Task<AttendanceDeviceUser> ProvisionUserAsync(ulong userId, string name) => Task.Run(() => WithConnection((connection, device) =>
    {
        if (userId == 0 || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 32) throw new ArgumentException("El ID debe ser mayor que cero y el nombre debe tener entre 1 y 32 caracteres.");
        const int generalUserPrivilege = 1;
        var user = new Riss.Devices.User { DIN = userId, UserName = name.Trim(), Privilege = generalUserPrivilege };
        if (!connection.SetProperty(UserProperty.UserName, new object(), user, new object())) throw new InvalidOperationException("El lector rechazó el perfil del usuario.");
        if (!connection.SetProperty(UserProperty.Privilege, new object(), user, new object())) throw new InvalidOperationException("El lector rechazó el rol del usuario.");
        return new AttendanceDeviceUser(userId.ToString(), user.UserName);
    }));

    /// <summary>Deletes exactly one user and its enrolled credentials. Bulk deletion is intentionally unsupported.</summary>
    public Task DeleteUserAsync(ulong userId) => Task.Run(() => WithConnection((connection, device) =>
    {
        if (userId == 0) throw new ArgumentException("El ID del usuario debe ser mayor que cero.");
        if (!connection.SetProperty(DeviceProperty.Enrolls, new object(), device, userId)) throw new InvalidOperationException("El lector rechazó la eliminación del usuario.");
        return true;
    }));

    private T WithConnection<T>(Func<DeviceConnection, Device, T> action)
    {
        if (string.IsNullOrWhiteSpace(_options.CommunicationKey)) throw new InvalidOperationException("Ingresa la clave de comunicación del lector para usar las funciones del SDK.");
        var device = new Device { DN = _options.DeviceNumber, Password = _options.CommunicationKey, Model = "ZDC2911", ConnectionModel = 5, IpAddress = _options.Ip, IpPort = _options.Port, CommunicationType = CommunicationType.Tcp };
        var connection = DeviceConnection.CreateConnection(ref device);
        if (connection.Open() <= 0) throw new InvalidOperationException("No se pudo abrir una sesión SDK con el lector. Verifica IP, puerto, número de dispositivo y clave.");
        try { return action(connection, device); } finally { connection.Close(); }
    }

    private static T Get<T>(DeviceConnection connection, ref Device device, DeviceProperty property, object extraProperty)
    {
        object extraData = new object();
        if (!connection.GetProperty(property, extraProperty, ref device, ref extraData)) throw new InvalidOperationException($"El lector no devolvió {property}.");
        return (T)extraData;
    }

    private static List<Record> GetRecords(DeviceConnection connection, ref Device device, DeviceProperty property, bool onlyNew, DateTime from, DateTime to)
    {
        object ignored = new object();
        connection.SetProperty(DeviceProperty.Enable, ignored, device, 1L);
        try
        {
            object extraData = new List<DateTime> { from, to };
            var extraProperty = new List<bool> { onlyNew, false }; // Never advances or clears the reader's log cursor.
            if (!connection.GetProperty(property, extraProperty, ref device, ref extraData)) throw new InvalidOperationException("El lector no devolvió los registros solicitados.");
            return (List<Record>)extraData;
        }
        finally { connection.SetProperty(DeviceProperty.Enable, ignored, device, 0L); }
    }

    private static int GetCount(DeviceConnection connection, ref Device device, DeviceProperty property)
    {
        object ignored = new object();
        connection.SetProperty(DeviceProperty.Enable, ignored, device, 1L);
        try
        {
            // ZDC2911 count properties require the same [from, to] value used for record retrieval.
            object range = new List<DateTime> { new(2010, 1, 1), new(2099, 12, 31, 23, 59, 59) };
            if (!connection.GetProperty(property, false, ref device, ref range)) throw new InvalidOperationException($"El lector no devolvió {property}.");
            return (int)range;
        }
        finally { connection.SetProperty(DeviceProperty.Enable, ignored, device, 0L); }
    }

    private static int GetUserCount(DeviceConnection connection, ref Device device)
    {
        object data = new object();
        if (!connection.GetProperty(DeviceProperty.Status, new object(), ref device, ref data))
        {
            // The reader can refuse to report its status once the last user is deleted. If it still answers a basic
            // query, the session is healthy and the reader is treated as having no users.
            object time = new object();
            if (connection.GetProperty(DeviceProperty.DeviceTime, new object(), ref device, ref time)) return 0;
            throw new InvalidOperationException("El lector no devolvió el estado del dispositivo.");
        }
        var counts = (uint[])data;
        return counts.Length > 0 ? checked((int)counts[0]) : 0;
    }

    public static string DescribeStatus(int value) => value switch { 0 => "Registro", 1 => "Entrada", 2 => "Salida", 3 => "Entrada de cliente", 4 => "Salida de cliente", 5 => "Salida", 6 => "Regreso", _ => $"Código {value}" };
    public static string DescribeVerification(int value) => string.Join(" + ", new[] { (1, "Huella"), (2, "Contraseña"), (4, "Tarjeta"), (8, "Identificación") }.Where(x => (value & x.Item1) != 0).Select(x => x.Item2)) is { Length: > 0 } result ? result : $"Código {value}";
}
