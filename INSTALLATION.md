# Coral — Surface installation

## Install

1. Copy `Coral.WinApp.Installer.exe` to the Surface.
2. Right-click the file and select **Run as administrator**.
3. Approve the Windows security prompt.
4. When installation completes, open **Start** and select **Coral > Coral**.

The installer places the application in `C:\Program Files\Coral\WinApp` and configures it to start silently when a Surface user signs in. A separate Windows service is not required. It automatically removes the prior Coral Printer Bridge installation, startup entry, shortcut, and legacy service first.

## Configure printers

Before printing, edit this file with Notepad run as Administrator:

```text
C:\ProgramData\Coral\PrinterBridge\settings.json
```

Update the two IP addresses under `Printers`:

```json
"Printers": {
  "Kitchen": { "Ip": "10.0.0.100", "Port": 9100, "DrawerPin": 0 },
  "Register": { "Ip": "10.0.0.101", "Port": 9100, "DrawerPin": 0 }
}
```

Replace `10.0.0.100` and `10.0.0.101` with the actual static IP addresses of the kitchen and register printers. Keep port `9100` unless the printer has been configured differently. Save the file as `settings.json`, not `settings.json.txt`.

## Apply settings

Sign out and sign back in to the Surface, or restart it. The background bridge reads the settings when it starts.

Open **Coral** from Start and use the **Printers** tab to run a connection check and print a test receipt for each printer.

## Attendance reader UDP listener

For a Realand reader that uses real-time UDP push, open **Coral > Dispositivos > Reloj de asistencia** and enable **Escuchar eventos UDP en tiempo real**. Use the reader's device IP and communication port, then set the local UDP port to the reader's configured server port (normally `5055`). Save and restart Coral before changing the reader.

After Coral reports that it is listening, configure the reader's **Server IP** with the Windows computer's LAN address and its **Server Port No.** with the configured UDP port. Enable the reader's real-time log push setting. Keep the Windows computer on the same LAN and give it a stable address or DHCP reservation.

The attendance window uses the supplied Realand ZDC2911 SDK to decode events, retains unique decoded events locally, and can export them to CSV. It never requests fingerprint templates.

### Coral Admin local API

Coral Admin running in the browser on the same Windows computer can call Coral's local API at `http://127.0.0.1:8765`. The attendance routes require the `X-Coral-Device-Key` header. Copy the per-installation pairing key from **Dispositivos > Reloj de asistencia** and store it only in the approved Coral Admin device integration. The key must not be exposed to other users or sent to the fingerprint reader.

Available protected routes are `GET /attendance/status`, `/attendance/events`, `/attendance/dashboard`, `/attendance/history`, `/attendance/users`, `/attendance/audit`, and `/attendance/events/export`; `POST /attendance/device-time/sync` synchronizes the device clock.

`POST /attendance/users` accepts `{ "userId": 123, "name": "Nombre" }` and creates or updates only the non-biometric device profile. Coral always assigns the device's standard `general_user` privilege. The operator must then enroll the fingerprint at the physical reader. `DELETE /attendance/users/{userId}` deletes that one user's credentials and requires an additional `X-Coral-Confirm-User-ID` header containing the same ID. There is no bulk-delete endpoint. The bridge accepts browser requests only from configured Coral Admin origins; fingerprint templates and door controls are not exposed.

## Coral Admin origins

The bridge accepts requests from both production and UAT Coral Admin:

```json
"AllowedOrigins": [
  "https://admin.coral.restaurant",
  "https://admin-uat.coral.restaurant"
]
```

Upgrading Coral adds either missing origin to an existing `settings.json` while preserving printer settings. If configuring it manually, add the UAT origin exactly as shown and restart Coral.

## Troubleshooting

- Coral Admin must point to `http://127.0.0.1:8765`.
- The Surface user must have signed in; this app starts at user sign-in, not before it.
- Logs are in `C:\ProgramData\Coral\PrinterBridge\logs`.
- The installer removes the old `CoralPrinterBridge` Windows service so it cannot compete for port `8765`.
