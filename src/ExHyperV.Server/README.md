# ExHyperV.Server Integration Guide

[English](README.md) | [简体中文](README_zh.md)

ExHyperV.Server provides an HTTP management API, live telemetry, and native VM console streaming on Windows Hyper-V hosts. WoW, desktop clients, and standalone web apps all share the same protocol. The Windows account running the instance determines actual permissions for WMI, performance counters, Packet Monitor, and VM consoles.

## Deployment and Running

On a Windows development machine with Visual Studio 2026 MSBuild and the .NET 11 SDK installed, run the following commands from the repository root. Publishing produces a trimmed, self-contained single-file executable by default (`-FrameworkDependent` uses an installed .NET runtime instead). Keep the guide and license files alongside `ExHyperV.Server.exe` when distributing.

```powershell
.\src\ExHyperV.Server\Build.ps1 -Runtime win-arm64
.\src\ExHyperV.Server\Build.ps1 -Runtime win-x64
```

Outputs are written to `.cache/server/win-arm64` and `.cache/server/win-x64` (`ExHyperV.Server.exe`, `README.md`, `LICENSE`, `THIRD-PARTY-NOTICES.txt`). For interactive use, run `.\ExHyperV.Server.exe` and connect WoW or your own frontend to the default address `http://127.0.0.1:5191`. Deploy the frontend separately. Press `Ctrl+C` to stop the server, or send a single line `shutdown` when standard input is redirected.

For headless operation, run the same executable directly or register a Windows service from an Administrator PowerShell window. The example below saves a local listen configuration and allows browser requests from a specific HTTPS origin. Set an access password on the host first.

```powershell
.\ExHyperV.Server.exe --set-password
.\ExHyperV.Server.exe --url http://127.0.0.1:5191 --cors-origins https://wow.example.org --save-config
.\ExHyperV.Server.exe --install-service --service-name ExHyperV.Server
Start-Service ExHyperV.Server
```

SCM registers the absolute path of the current executable as an auto-start service with `--service`, the service name, and the absolute state directory. It runs as `LocalSystem` by default. Place the publish directory in a location writable only by administrators. The service name must start with an ASCII letter or digit and may contain up to 80 letters, digits, dots, underscores, or hyphens. Stop the service and wait for active sessions to exit before uninstalling.

```powershell
Stop-Service ExHyperV.Server
.\ExHyperV.Server.exe --uninstall-service --service-name ExHyperV.Server
```

The state directory uses `--state-dir` first, then `EXHYPERV_SERVER_STATE_DIRECTORY`, and defaults to `%ProgramData%\ExHyperV.Server`. The default location validates reparse points, owner, and write ACLs. Custom locations are expected to have appropriate directory and file permissions set by the deployer. Runtime settings and the password hash are stored in `server.json` and `auth.json`. Below is a complete runtime configuration.

```json
{
  "url": "http://127.0.0.1:5191",
  "corsOrigins": ["https://wow.example.org"],
  "readOnly": false,
  "toolsets": ["core", "host", "vm", "devices", "console", "utilities"]
}
```

Explicit CLI flags override the matching fields in the file, and lists replace the file list as a whole. Use `--read-only` and `--read-write` to select the access mode explicitly. Running `--save-config` validates and atomically saves the merged result. Corrupted files must be repaired first. Restart the service after modifying configuration. URL, toolsets, access mode, Origins, and `--lang` passed explicitly to `--install-service` become service launch arguments and continue to take precedence over `server.json`. For fields that should take effect from file updates, configure them with `--save-config`.

## Language and Localization

CLI output, error messages, WebSocket handshake and message errors, and the OpenAPI document support English (`en`) and Simplified Chinese (`zh-CN`).

- Set the server default language with `--lang auto|zh-CN|en` (or `--lang=<value>`) or the `EXHYPERV_SERVER_LANG` environment variable. Under `auto`, the server follows the Windows UI culture (all `zh*` locales resolve to `zh-CN`, and all other locales resolve to `en`).
- Each HTTP and WebSocket request resolves its language in the following priority order, automatically localizing both Server messages and in-process `ExHyperV.Core` responses:
  1. Query parameter `?lang=zh-CN`, `?lang=en`, or `?lang=auto` (for example `GET /api/v1/openapi.json?lang=zh-CN`, invalid values are ignored and fall through)
  2. `Accept-Language` request header (supports `q=` quality weights, maps any `zh*` tag to `zh-CN`, and maps other valid tags to `en`)
  3. Server default language (`--lang`, `EXHYPERV_SERVER_LANG`, or OS UI culture)

## Listening, Authentication, and Browser Access

- `--url` accepts an HTTP or HTTPS IP address or `localhost`. Use an IP address or `localhost` as the request `Host` header. When binding a wildcard IP, clients should connect using the actual host IP. Cross-machine access requires setting a password in advance or setting `EXHYPERV_SERVER_TOKEN` for the service process. A root token consists of 32 to 512 ASCII letters, digits, or `-._~+/=` characters. Remote deployments should use HTTPS and WSS, configuring the server certificate via `Kestrel__Certificates__Default__Path` and `Kestrel__Certificates__Default__Password`.
- When listening only on loopback with no credentials configured, local processes may call endpoints directly. Once credentials are configured, every endpoint except health check and login requires authentication. Send the root token or a session token obtained from login via `Authorization: Bearer <token>`. Sessions remain valid for 24 hours. Repeated failed logins trigger HTTP 429, retry according to `Retry-After`.
- The server validates `Host`, `Origin`, and credentials before WebSocket upgrade. Same-origin requests are allowed directly. For cross-origin frontends, pass exact comma-separated HTTP or HTTPS Origins (scheme, host, and optional port) via `--cors-origins`. The server handles `OPTIONS` preflight requests. Rejected hosts or origins return 403, missing or invalid credentials return 401 with `WWW-Authenticate: Bearer`, and authenticated plain `GET` requests to WebSocket routes return 400.
- Browsers first call `POST /api/v1/auth/ws-ticket`, then pass the returned `ticket` in the WebSocket URL query string. Each ticket is valid for a single handshake and expires after 30 seconds. Request a new ticket for every connection and reconnect. Revoking a session immediately invalidates its unused tickets. Long-lived tokens, root tokens, and passwords are sent only in request headers or the login request body. Reverse proxies and access logs should redact the ticket query parameter.

The JavaScript example below opens a stream using an existing session token. Replace `origin` with your server address when deploying.

```js
const origin = "https://192.0.2.10:5191"
async function openStream(path, token) {
  const response = await fetch(origin + "/api/v1/auth/ws-ticket", {
    method: "POST", headers: { Authorization: "Bearer " + token }
  })
  if (!response.ok) throw new Error("Failed to issue ticket " + response.status)
  const url = new URL("/ws/v1/" + path, origin)
  url.protocol = url.protocol === "https:" ? "wss:" : "ws:"
  url.searchParams.set("ticket", (await response.json()).ticket)
  const socket = new WebSocket(url)
  socket.binaryType = "arraybuffer"
  return socket
}
```

## HTTP Contract

All paths below are relative to `/api/v1`. Request bodies and normal response bodies use JSON. Empty responses return 204. Transport and argument errors typically include `error`. For Core calls, also inspect `success`, `errorKind`, and `error`. Exact parameter and response schemas are served by `GET /api/v1/openapi.json` on the running instance (pass `?lang=en` or `?lang=zh-CN`, or set `Accept-Language`, to switch document language).

| Method and Path | Request and Response |
| --- | --- |
| GET /health | Returns `status`, `version`, and `authRequired` |
| GET /extensions?language=en | Lists module metadata, capabilities and status for the signed-in viewer. Requires the console toolset, supports read-only mode and excludes anonymous loopback. Language is en or zh-CN |
| GET /extensions/{slot}/icon/{hash} | Returns image/png for the slot and SHA-256 from the directory with the same access checks |
| GET /server/info | Returns administrator state, authentication mode, toolsets, read-only mode, listen URL, architecture, process ID, and Core contract fingerprint |
| GET /openapi.json | OpenAPI 3.0.3 route document (supports `?lang=en`, `?lang=zh-CN`, and `Accept-Language`) |
| GET /meta/guide | Raw Markdown guide for Core |
| GET /meta/field-help | Core field help JSON |
| POST /auth/login | Accepts `password` or `token`, plus optional `clientName`. Returns `sessionId`, `token`, `expiresAt`, and `clientName` |
| GET /auth/sessions | List of metadata for active sessions |
| DELETE /auth/sessions/{sessionId} | Revokes the session and its unused tickets |
| POST /auth/logout | Ends the current session |
| POST /auth/password | Accepts `password`, persists the new password, and revokes existing sessions and tickets. Requires write access |
| POST /auth/ws-ticket | Empty body returns a v1 `ticket` and `expiresAt` (or pass a scoped console ticket request for v2) |
| GET /core/catalog | Filters by `search`, `group`, `kind`, `includeAuxiliary`, and `readOnlyOnly`. `offset` starts at 0, `limit` is 1 to 100 (default 30). Returns `total`, `offset`, `limit`, and `entries` |
| GET /core/describe?apiId=… | Returns member signature, parameters, input/value JSON Schema, field documentation, and exceptions |
| POST /core/call | `apiId` selects a method or constructor. Pass `arguments` keyed by parameter name and `targetObjectId` for instance calls. Optional `typeArguments`, `methodArguments`, `retainResult`, and `background`. Synchronous calls return `operationId` and result, background calls return 202 and `operationId` |
| POST /core/get | `apiId` selects a property or field, with optional `targetObjectId`, `typeArguments`, and indexer `arguments`. Returns `value` |
| POST /core/set | Adds `value` to the `get` parameters and returns `success` after writing |
| GET /objects | Returns `handle`, `type`, `owned`, and `activeCalls` for retained objects |
| DELETE /objects/{objectId} | Waits for the object to release and returns the result. May return 409 while calls or subscriptions are active |
| GET /binaries/{objectId} | Returns binary data, a PNG console frame, or a JPEG screenshot. Decode according to `Content-Type` |
| GET /operations | Returns the summary list of operations |
| GET /operations/{operationId} | Reads state, `result`, `pendingCallbacks`, and an event batch. `eventLimit` is 1 to 128 (default 30) |
| POST /operations/{operationId}/reply | Body contains `requestId` and a `value` matching the callback return type |
| POST /operations/{operationId}/cancel | Requests cancellation. The final state is reflected in operation status |
| DELETE /operations/{operationId} | Removes the record of a completed operation |
| POST /events/subscribe | `apiId` selects an event, provide `targetObjectId` for instance events. Returns `subscriptionId` |
| GET /events/{subscriptionId} | Drains an event batch. `limit` is 1 to 128 (default 30) |
| DELETE /events/{subscriptionId} | Detaches the event and releases any queued frame leases |

Query the catalog and inspect the target member's schema before invoking it. Reference retained objects with `{"$handle":"<object GUID>"}`. For abstract model and interface parameters, specify an assignable concrete Core type using `$type` together with its constructor arguments. For methods with `ref` or `out` parameters, `result.result` holds the return value and `result.refArguments` provides post-call values keyed by parameter name. Terminal states are `Completed`, `Failed`, `Cancelled`, and `RequiresVerification`. On `RequiresVerification`, verify the actual host state before retrying or proceeding.

Binary inputs accept Base64. By default, byte array results up to 65,536 bytes are returned as Base64. Larger arrays return an object containing `$handle`, `length`, and `href`. Use `GET /api/v1/binaries/{objectId}` to download byte arrays, readable seekable streams, PNG console frames, or JPEG screenshots. Call `DELETE /api/v1/objects/{objectId}` to release the object once downloaded.

For Core decision callbacks whose default value is `null`, omitting the parameter keeps the default. To handle callbacks remotely, pass `{"$callback": true}` explicitly inside `/core/call` `arguments` and set `background: true`. When Core requests a decision, the operation enters `AwaitingInput`. Read `requestId` from `pendingCallbacks` and submit that ID along with a `value` matching the callback return type to `POST /api/v1/operations/{operationId}/reply` to resume execution.

When importing, exporting, mounting ISOs, or managing VHDX files, file paths refer to local host paths (or paths accessible to the Windows account running the service). The single HTTP request body limit is 16 MiB. The server does not offer chunked uploads for large images, so place images or archives in a host-accessible location first and pass their paths in call arguments.

## Real-Time Events

Connect to `GET /ws/v1/events`. Every text message is a JSON object. All three WebSocket endpoints accept `{"type":"ping"}` and reply with `{"type":"pong"}`. Invalid commands return `{"type":"error","error":"description"}`.

| Client `type` | Additional Fields | Server Push |
| --- | --- | --- |
| subscribeOperation | `operationId` | `type` is `operation`, containing `operationId` and `status` (same payload as HTTP operation status) |
| subscribeEvent | `subscriptionId` | `type` is `event`, containing `subscriptionId` and `batch` |
| unsubscribe | `operationId` or `subscriptionId` | `type` is `unsubscribed`, containing `id` |

After subscribing, the client first receives the current snapshot and is then woken by changes. Adjacent state updates may coalesce, render from the latest `status`. New pending callbacks appear in `status.pendingCallbacks` and are answered via the HTTP `reply` endpoint. Ending an operation watch does not stop the operation itself. Each Core event subscription ID can be claimed by one WebSocket at a time. Unsubscribing or disconnecting detaches the event, recreate the subscription on reconnect.

Each batch includes `events`, `dropped`, `remaining`, and `resourceLimitReached`. Each item contains `sequence`, `time`, `name`, `arguments`, and nullable `requestId`. Queues typically retain the most recent 128 items, while video frame events keep only the latest frame. `dropped` is the cumulative number of replaced items in that queue. HTTP reads and WebSocket pushes consume the same queue, so independent consumers should create separate subscriptions. Frame handles pushed over WebSocket can be read while watching and are reclaimed when the watch ends. When resource limits are reached, release read objects to resume delivery.

## Telemetry

Connect to `GET /ws/v1/telemetry` and send a `subscribe` message. Each successful `subscribe` replaces the previous subscription on that connection. When `subscribed` arrives, the previous sampler has already been disposed.

```json
{"type":"subscribe","host":true,"vmIds":["00112233-4455-6677-8899-aabbccddeeff"],"metrics":["cpu","memory","disk","network","gpu","hostThreads"],"intervalMs":1000}
```

Host targets require the `host` toolset, and VM targets require the `vm` toolset. Up to 256 `vmIds` are allowed, and `hostThreads` applies only to the host. Select at least one target and one metric. The default interval is 1000 ms, clamped by the server to 500 to 10000 ms, with the effective value returned in `subscribed.intervalMs`. The server waits for the interval after each sampling cycle completes, so slow samples never overlap. Send `{"type":"unsubscribe"}` to stop, the server replies with `unsubscribed` after the current local read and disposal finish. Unsubscribe or close the connection when leaving monitoring views.

Pushed messages look like `{"type":"telemetry","timestamp":"2026-01-01T00:00:00Z","host":{"memory":{"availableMiB":4096,"totalMiB":8192}},"vms":{}}`. `host` is `null` when not subscribed or an object indexed by metric name. `vms` is keyed by VM GUID and indexed inside by metric name.

- Host `cpu` reports utilization and sample state per logical core. `memory` is in MiB. `disk` reports activity ratio and read/write byte rates by physical disk number. `network` reports throughput and sample state by interface ID. `gpu` reports utilization percentages across available engines per device instance. `hostThreads` includes the thread and consumer attribution report.
- VM metrics use Core field projections, with `values` keyed by field ID and `collections` holding child device rows. Each value contains `state`, `observedAtUtc`, `value`, and `issue`. Network adapters may include observed IPv4 addresses by MAC and ARP capture issues.
- Sample-level failures return `state` and `issue` while other metrics keep streaming. Plot only valid readings. Warm-up, missing observations, empty collections, and valid zero readings have distinct meanings.

## Native VM Console

Connect to `GET /ws/v1/console/{vmId}`, where `vmId` is a non-empty GUID. Requires the `console` toolset and write access. Up to 16 concurrent console connections are allowed by default, returning 429 before upgrade when full.

| Query Parameter | Default | Accepted Values |
| --- | --- | --- |
| backend | RdpBasic | `RdpBasic` or `RdpEnhanced` |
| width, height | 1024, 768 | Each 200 to 8192, `width * height * 4` at most 64 MiB minus 64 bytes |
| desktopScale | 100 | Integer 100 to 500 |
| connectTimeoutMs | 2000 | Integer 1 to 120000 (native connect timeout) |
| frameEncoding | png | `png`, `bgra`, or `deflate` |
| hostCursor | false | `true` or `false` (`1` or `0`), separates cursor shape from video frames when `true` |
| clipboard | true | `true` or `false` (`1` or `0`), enables clipboard redirection in Enhanced session |
| audioOutput | true | `true` or `false` (`1` or `0`), enables audio output redirection in Enhanced session |
| audioInput | true | `true` or `false` (`1` or `0`), enables microphone input redirection in Enhanced session |

### Text Control Messages

Server `state` messages include `state`, `errorCode`, and `error`. Typical progression is `Connecting`, `Connected`, `LoginCompleted`, and `Disconnected`. `capabilities` reports `backendId`, `supportsResize`, `clipboardAvailable`, `audioOutputAvailable`, `audioInputAvailable`, and `audioInputFormat`. Capabilities may change after connection. When `hostCursor` is enabled, pointer changes emit `cursor` messages (`visible`, plus `width`, `height`, `hotX`, `hotY`, and PNG Base64 when visible). `resizeRejected` carries `errorCode` (`0` for local rejection). `clipboard` matches the client format. `error` carries an error description.

For enhanced sessions, `capabilities.requiresLocalDesktopScale` defaults to `false` when absent. When it becomes `true`, a viewer with display control should divide the requested viewport dimensions by the desired zoom factor, send the resulting frame size with `desktopScale: 100`, and fit the frame to the original viewport. Recalculate from the requested dimensions on each change. When the flag returns to `false`, send the original dimensions and desired desktop scale again.

| Client `type` | Fields and Behavior |
| --- | --- |
| key | `scanCode` (UInt16), `down` (boolean), optional `extended` (default `false`) |
| keys | `events` array using `key` fields, 1 to 256 items per batch |
| pause, releaseAllInputs | Sends the Pause key or releases all held inputs. Release keys when the frontend loses focus |
| syncKeyboard | `flags` lock-key bitmask: `ScrollLock=1`, `NumLock=2`, `CapsLock=4`, `KanaLock=8` |
| pointer | `x` and `y` are guest desktop pixel coordinates (UInt16). `button` can be `None`, `Left`, `Right`, or `Middle` (default `None`). `down` defaults to `false`, `wheel` is signed Int16 (default `0`) |
| click | `x`, `y`, and optional `button` (default `Left`) |
| resize | `width`, `height`, and optional `desktopScale`, with the same limits as handshake parameters |
| clipboard | `formats` array with at most 3 items. Each item has `id`, nullable `name`, and Base64-encoded `data` |
| captureFrame | Requests the latest frame and sends a full video frame on success, useful for rebuilding the client canvas |

Clipboard supports ID `13` UTF-16LE text (even byte length terminated by two zero bytes), ID `8` DIB, and ID `0xC000` to `0xFFFF` HTML with `name` set to `HTML Format`. Both standard formats leave `name` empty or null. Each format may appear at most once, up to 16 MiB per format, and at most 32 MiB total including Core format descriptors and names.

### Binary Messages

Each complete WebSocket binary message carries one video or audio packet. All multi-byte fields are little-endian. In JavaScript, read 64-bit sequence numbers using `DataView.getBigInt64(offset, true)`.

| Offset | Bytes | Common Field |
| ---: | ---: | --- |
| 0 | 2 | Fixed `0x45`, `0x58` (`EX`) |
| 2 | 1 | `Type`: `1` = video, `2` = server audio output, `3` = client audio input |
| 3 | 1 | `Flags`: video bit 0 indicates full frame (remaining bits 0). Audio is 0 |
| 4 | 1 | `Format`: video `0=BGRA32`, `1=PNG`, `2=DeflateBGRA`. Audio `1=Signed16LE`, `2=Float32LE` |
| 5 | 1 | `Channels`: `0` for video, `1` to `8` for audio |

| Video Offset | Bytes | Field |
| ---: | ---: | --- |
| 6 | 8 | `Sequence`, Int64 |
| 14 | 8 | `BaseSequence`, Int64 |
| 22 | 2 | `TotalWidth`, UInt16 |
| 24 | 2 | `TotalHeight`, UInt16 |
| 26 | 2 | `RectX`, UInt16 |
| 28 | 2 | `RectY`, UInt16 |
| 30 | 2 | `RectWidth`, UInt16 |
| 32 | 2 | `RectHeight`, UInt16 |
| 34 | to end of message | Rectangle image payload |

A full frame resizes and replaces the canvas. A partial frame updates only the specified rectangle, with the top-left corner as the origin. BGRA uses 4 bytes per pixel packed tightly row by row from top to bottom. Deflate uses raw DEFLATE over the same byte layout and can be decoded with `DecompressionStream("deflate-raw")`. PNG can be decoded directly as a rectangle bitmap. Clients should preserve decode and draw order. When dimensions change or Core's `BaseSequence` is not contiguous with the last sent `Sequence`, the server sends a full frame automatically. If the client skips messages, send `captureFrame` to recover the image.

| Audio Offset | Bytes | Field |
| ---: | ---: | --- |
| 6 | 4 | `SampleRate`, Int32, sample frames per second |
| 10 | 8 | `Timestamp`, Int64, relative stream time in 100-nanosecond units |
| 18 | to end of message | Channel-interleaved little-endian PCM data |

Uplink audio uses `Type 3`, a non-negative timestamp, and the format, channel count, and sample rate reported in `capabilities.audioInputFormat`. Pause microphone sending when `audioInputAvailable` becomes `false`, and switch to the newly negotiated format when it becomes `true`. Sample rate must be 8000 to 192000. Payload must be non-empty, at most 1 MiB, and an integer multiple of `channels * bytesPerSample`. Downlink audio uses `Type 2`. Read the format from each packet header when processing audio. The downlink send queue keeps the 8 most recent pending audio packets, dropping the oldest on backlog.

## Verifying a Release

```powershell
.\ExHyperV.Server.exe --help
.\ExHyperV.Server.exe --verify-contracts
.\ExHyperV.Server.exe --api-catalog
```

Contract verification exits with `0` on success. Run `src/ExHyperV.Server.Tests/Test-Server.ps1` to validate descriptions and schemas across all public members and verify login, management callbacks, events, telemetry, and consoles over real loopback HTTP and WebSocket connections. Tests use simulated data and an isolated state directory. Service lifecycle tests verify SCM command arguments and launch a service-mode child process using the generated start command.
