# Coral Admin: Local Attendance Device API

## Purpose

This API is served by the Coral Windows application on the same Windows computer as the browser session. Coral uses the vendor SDK to communicate with the fingerprint reader on the restaurant LAN.

```text
Coral Admin browser tab
  -> http://127.0.0.1:8765
  -> Coral Windows app
  -> fingerprint reader on the local network
```

Do **not** call the fingerprint reader from Coral Admin's cloud backend or expose the reader to the internet. The vendor DLL remains inside Coral Windows.

## Availability and pairing

- Base URL: `http://127.0.0.1:8765`
- Coral must be running on the same Windows machine as the browser.
- The reader must be configured in Coral's local `settings.json`.
- Coral only permits browser requests from the configured Admin origins, currently `https://admin.coral.restaurant` and `https://admin-uat.coral.restaurant`.
- Every route in this document requires the per-installation pairing key shown in **Coral > Dispositivos > Reloj de asistencia**.

Send the pairing key with every request:

```http
X-Coral-Device-Key: <pairing-key>
```

Treat the pairing key as a local device credential. Do not log it, put it in URLs, embed it in source control, or send it to the fingerprint reader. Coral Admin should obtain it through an administrator-only pairing flow and keep it in browser memory only for the current local session.

The browser will preflight mutating calls. Coral permits these headers:

```text
Content-Type
X-Coral-Device-Key
X-Coral-Confirm-User-ID
```

## Common responses

| Status | Meaning |
| --- | --- |
| `200` | Request succeeded. |
| `201` | A user profile was created or updated. |
| `400` | Invalid request or deletion confirmation missing/mismatched. |
| `401` | Pairing key missing or invalid. |
| `500` | Coral could not communicate with the configured reader or the SDK returned an error. |

SDK calls may take several seconds. Present a pending state and show the response error to the administrator without exposing the pairing key or the reader communication key.

## Device monitoring

### Read local listener status

```http
GET /attendance/status
X-Coral-Device-Key: <pairing-key>
```

Response contains `Listener` (UDP state, port, receive count, most recent source/error) and `Events` (number of locally retained, unique decoded events).

### Read retained real-time events

```http
GET /attendance/events
X-Coral-Device-Key: <pairing-key>
```

Response is an array of locally retained decoded events:

```json
[
  {
    "receivedAt": "2026-12-10T05:04:46.0000000+00:00",
    "source": "1",
    "length": 0,
    "payload": "Dispositivo: 1\nUsuario: 888\nEstado: Registro\nVerificación: Huella\nFecha del lector: 2026-12-09 21:04:46"
  }
]
```

Events are de-duplicated by device/user/status/verification/device-time payload and retained locally. The reader can replay historical records, so Coral Admin should not assume every received event is a newly made punch.

### Download events as CSV

```http
GET /attendance/events/export
X-Coral-Device-Key: <pairing-key>
```

Returns `text/csv` with received timestamp, source, and decoded event text.

### Device dashboard

```http
GET /attendance/dashboard
X-Coral-Device-Key: <pairing-key>
```

Example response:

```json
{
  "deviceTime": "2026-12-09T21:10:00",
  "attendanceRecordCount": 1234,
  "auditRecordCount": 37,
  "userCount": 42
}
```

### Synchronize the reader clock

```http
POST /attendance/device-time/sync
X-Coral-Device-Key: <pairing-key>
```

This is a write operation. It sets the reader time using the Windows computer's current time. Require an explicit administrator confirmation in Coral Admin before calling it.

## Attendance and audit history

### Attendance history

```http
GET /attendance/history?from=2026-12-01T00:00:00&to=2026-12-31T23:59:59
X-Coral-Device-Key: <pairing-key>
```

`from` and `to` are optional ISO-8601 local date/time query parameters. Omit them to request the device's full supported range.

Example record:

```json
{
  "deviceNumber": "1",
  "userId": "888",
  "status": "Registro",
  "verification": "Huella",
  "deviceTime": "2026-12-09T21:04:46"
}
```

This read does not advance or clear the reader's log cursor.

### Administrative audit history

```http
GET /attendance/audit?from=2026-12-01T00:00:00&to=2026-12-31T23:59:59
X-Coral-Device-Key: <pairing-key>
```

This returns device administrative activity, including administrator ID, affected user ID, vendor operation code, verification code, and device timestamp.

## User management

### List users

```http
GET /attendance/users
X-Coral-Device-Key: <pairing-key>
```

Example response:

```json
[
  { "userId": "888", "name": "Employee name" }
]
```

This endpoint does not retrieve fingerprint templates, cards, or passwords.

### Provision or rename a user

```http
POST /attendance/users
X-Coral-Device-Key: <pairing-key>
Content-Type: application/json

{
  "userId": 888,
  "name": "Employee name"
}
```

Constraints:

- `userId` must be a positive integer.
- `name` must be 1–32 characters after trimming.

This writes only the non-biometric user profile to the reader and always assigns the device's normal `general_user` privilege. It does **not** capture, upload, download, or store a fingerprint.

After a successful response, Coral Admin must instruct an authorized on-site operator to enroll the fingerprint at the physical reader using the same user ID. The supplied vendor SDK has no verified command to start a live fingerprint scan remotely.

### Delete exactly one user

```http
DELETE /attendance/users/888
X-Coral-Device-Key: <pairing-key>
X-Coral-Confirm-User-ID: 888
```

This removes the user profile and that user's enrolled credentials from the reader. It is irreversible from Coral unless the user is re-enrolled.

Coral Admin must:

1. Display the user ID and name.
2. Require a destructive-action confirmation from an administrator.
3. Send the matching ID in `X-Coral-Confirm-User-ID`.
4. Refresh `/attendance/users` after success.

There is intentionally no bulk user deletion endpoint.

## Explicitly unavailable

The local API does not expose:

- Fingerprint template, image, or biometric-data reads/writes.
- Card or password credential reads/writes.
- Door/relay commands, locks, alarms, or access-control schedules.
- Bulk deletion, log deletion, factory reset, or firmware updates.
- Reader communication key or `settings.json` contents.

## Suggested browser helper

```ts
const coralBaseUrl = "http://127.0.0.1:8765";

export async function coralDeviceRequest<T>(
  path: string,
  pairingKey: string,
  init: RequestInit = {},
): Promise<T> {
  const response = await fetch(`${coralBaseUrl}${path}`, {
    ...init,
    headers: {
      "X-Coral-Device-Key": pairingKey,
      ...init.headers,
    },
  });

  if (!response.ok) throw new Error(`Coral device request failed (${response.status})`);
  return response.json() as Promise<T>;
}
```

For `POST /attendance/users`, include `Content-Type: application/json` and `body: JSON.stringify({ userId, name })`. For deletion, include `X-Coral-Confirm-User-ID` with the same user ID in addition to the pairing key.
