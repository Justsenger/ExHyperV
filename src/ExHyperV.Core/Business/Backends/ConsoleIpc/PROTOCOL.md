# ExHyperV local extension IPC

Desktop and Server discover independent modules on the Windows host. This is the single wire contract for all local extensions. Update the installer and service together. No legacy key, alternate handshake, compatibility listener or protocol-family switch is supported. The service owns VM authorization, control arbitration and resource production. Server is a trusted cleartext distributor and enforces each WebSocket viewer's admission and revocation at its final send gate.

## Registration and service verification

An administrator provisions the **64-bit** registry key `HKLM\SOFTWARE\ExHyperV\Extensions\<SlotId>`. Use a stable, lowercase ASCII slot identifier (1 to 64 letters, digits, periods, underscores or hyphens, excluding consecutive periods and the reserved name `anonymous`). Slot comparison is case-insensitive. Use **`console`** for the module that owns `console.session`, `device.usb` and `device.camera`. `External` identifies the console mode in the UI and Web transport only. The installer owns registration and removal. Do not register UI metadata, protocol family, entitlement or capability values. Grant consumers read access. Only trusted administrators and the installer may change the key, its ancestors, service configuration, executable or installation directory. Consumers open the key read-only on every new connection. An absent key or stopped service gives host 2, authorization 1 and diagnostic `EXT-001`.

| Value | Type | Meaning |
| --- | --- | --- |
| PipeName | REG_SZ | Bare local name or `\\.\pipe\` followed by the name. Use 1 to 240 ASCII letters, digits, underscores, hyphens or periods. Two consecutive periods and the reserved name anonymous are invalid. |
| ServiceName | REG_SZ | SCM service name, optionally prefixed with `NT SERVICE\`. Resolved to the service SID. |
| ServiceSid | REG_SZ | Explicit Windows SID starting with `S-1-5-`. At least one identity field is required. When both are present they must identify the same SID. |
| SignerThumbprint | REG_SZ | Exactly 64 hex digits encoding the SHA-256 fingerprint of the expected Authenticode leaf certificate. |
| AllowProtectedSystemPathOnly | REG_DWORD | Default 1. Require the resolved executable beneath the native Program Files or Windows System32 directory. An administrator can set 0 for a separately ACL-protected installation. SID and signature checks always apply. |
| GuestToolsIsoPath | REG_SZ | Optional (`console` slot). Absolute canonical path to the version-matched read-only guest tools `.iso` beneath `%ProgramData%\ExHyperV\Extensions\` or Program Files. |
| GuestToolsIsoSha256 | REG_SZ | Optional (`console` slot, required when `GuestToolsIsoPath` is set). Exactly 64 hex digits encoding the SHA-256 of the guest tools ISO; verified before mounting into a VM. |

Invalid values produce host 3, authorization 1 and `EXT-TRUST-01` before opening the endpoint. Authentication failure produces host 3, authorization 1 and `EXT-TRUST-02`. Diagnostics contain no paths, account names or certificate data.

The service creates a byte-mode duplex named pipe with an explicit DACL, first-instance protection, remote clients rejected, bounded simultaneous instances and handshake deadlines. Maintain a listening instance while publishing. Grant approved clients read data, write data, read attributes and synchronize. Reserve create-instance rights to the service. The client uses overlapped CreateFileW with identification SQOS. For each connected handle it obtains the server PID, opens the process with limited query access, and checks its creation time against the pipe-open time. It checks the token user or an enabled service SID group, pins the executable file for reading, resolves its final path and runs WinVerifyTrust. It compares the SHA-256 of the first leaf from the verified signer chain and rechecks the process instance. Verification precedes Hello on both channels.

ExHyperV verifies the extension on each connection. The service accepts local callers through the pipe DACL. Hello and directory queries require no client process lookup, executable check, token inspection or impersonation. Validate the role and fields as protocol data. A role, subject, VM ID or handle supplied in a message cannot establish identity or grant access.

The extension owns license checks and independently authorizes each operation and delivery. Keep resource ownership and destination checks specific to the operation that needs them. Installations should use a SID specific to their service. See [Windows named pipe access rights](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights)

## On-demand directory snapshots

The registry root also accepts a display-only registration for an on-demand module. Register `DirectoryImage` (absolute local path to the signed .exe), `SignerThumbprint` (SHA-256 of its Authenticode signer) and `DirectorySha256` (SHA-256 of the snapshot), all REG_SZ. The image must be in a protected location. Do not set PipeName, ServiceName or ServiceSid, or relax protected-path checks. The console slot always requires a service. A mixed or incomplete registration is invalid.

The module publishes a file beside the executable with `.directory` appended to its full name. Replace the file atomically, then update its registered digest on installation, activation, return or explicit local refresh. Only an administrator or trusted installer may write these files or registration. ExHyperV verifies the executable, both resolved paths and the digest before rendering. A refresh never starts the executable. A module with no running process can report ready.

The snapshot is at most 192 KiB. Use the encodings below without the pipe header, in this order:

1. Four bytes `EXDR`, u32 revision 1, slotId as text, i64 UTC display validity in Unix seconds (0 for no deadline).
2. Two Describe response bodies, zh-CN then en. Both must agree on version, icon digest and capabilities.
3. An InspectHost response body for machine-wide display only, followed by the ReadIcon blob (zero length if absent). No trailing bytes, per-user data, activation material or arbitrary commands.

The resulting module has `onDemand=true`. After the display deadline, authorization becomes unknown until the module republishes its state. A snapshot cannot authorize any operation. An extension must decide eligibility independently at execution time.

## Framing

All integers are little-endian. There is no alignment or padding in messages. The fixed header is 32 bytes. Every message has an additional mandatory 8-byte flag prefix immediately following the header. The first type-specific field starts at offset 40.

| Offset | Field | Value or encoding |
| --- | --- | --- |
| 0 | Magic | u32 0x45485845, bytes 45 58 48 45 (`EXHE`) |
| 4 | Revision | u32, exactly 1 |
| 8 | HeaderSize, MessageType | u16 each, HeaderSize is 32 |
| 12 | TotalLength | u32 including header and flags, range 40 through 16777216 |
| 16 | RequestId | u64 positive for a request or response, zero for a notification |
| 24 | SessionId | u64 zero on the control channel and before session assignment |
| 32 | RequiredFlags, OptionalFlags | u32 each, writers send zero |
| 40 | Body | Type-specific fields followed by any optional trailing data |

Read exact lengths across arbitrary pipe boundaries. Reject wrong magic, header size, revision, unknown required bits or invalid lengths and close the channel. A revision mismatch terminates the channel. Negotiate optional features independently of the product version. Ignore unknown optional bits and skip trailing optional bytes within TotalLength. Concurrent requests may complete out of order. A response uses the original request and session IDs and the request type with bit 15 set. A correlated error uses type 65535 and body `code:u32`. A truncated record, unrecognized push, wrong session or unsolicited response terminates the channel.

In the tables, unmarked integers are i32. A flag is one byte, 0 or 1. A GUID is the 16 bytes produced by Windows GUID memory layout or Guid.ToByteArray. Text is a signed i32 UTF-8 byte count and exactly that many bytes. A count of -1 encodes null, 0 encodes empty, maximum 4096. Binary blobs are an i32 count and bytes. Lists begin with an i32 count. Opaque diagnostic fields allow null or 1 to 32 ASCII alphanumeric characters or hyphens. Public `reason` fields allow null or up to 512 UTF-8 characters of localized, sanitized status text without file paths, accounts, tokens, control/bidi characters, semicolons, or middle dots. A target is `VmId:guid, ViewerSubject:text, IsDesktop:flag`. An empty VM requests host-only status. A mode is `id:text, width, height, refreshNumerator:u32, refreshDenominator:u32`. A control state is `CanView:flag, HasControl:flag, Generation:u64`.

## Control channel

| ID | Request or push | Body | Response body |
| --- | --- | --- | --- |
| 1 | Hello | role:i32 (1 Desktop, 2 Server), dedicatedSession:flag, offeredFeatures:u64, slotId:text | serviceInstanceId:guid, selectedFeatures:u64, slotId:text |
| 2 | InspectSnapshot | target | snapshot specified below |
| 3 | Reserved | — | — |
| 4 | GetModes | target, snapshotVersion:u64 | list of modes |
| 5 | AllowsFallback | target, targetBackend:text | allowed:flag |
| 6 | SnapshotChanged | vm:guid, subject:nullable text | push |
| 7 | Describe | language:text (`zh-CN` or `en`) | name:text, description:text, productVersion:text, iconSHA256:nullable text, capabilities:list of text |
| 8 | InspectHost | subject:text | service:i32, authorization:i32, restricted:list of text, diagnosticId:nullable text |
| 9 | ReadIcon | iconSHA256:text | PNG:blob |
| 10 | Revoked | vm:guid, subject:nullable text | push |

### Module directory

Reply to Hello with the canonical slot ID of the connected service. Reject a requested slot that does not match. The directory uses a non-session channel with **zero offered and selected features**. It does not require any console features. All calls below use session ID zero. Keep this connection open and allow repeated queries for different subjects.

1. Return a localized, plain-text name (1–96 UTF-16 code units), description (0–320), version (1–48) and optional uppercase hexadecimal SHA-256 of the PNG bytes. Use the module's default language if necessary. Do not send HTML, script, file paths, URLs, control characters, account information or secrets. Capabilities are up to 32 distinct, lowercase, dot-separated ASCII names (maximum 64 characters, letters, digits, hyphen and underscore within each nonempty segment). A capability has one owner. Other modules cannot take over a known capability.
2. InspectHost carries a subject reference from Desktop or Server and no VM ID. Report only status that the extension can establish independently. Return authorization 0 when entitlement is unconfirmed. Never disclose another user's license details based on the supplied reference. Service codes are 6 ready, 5 incompatible, 3 denied and 2 offline. Authorization codes are 0 unknown, 1 granted, 2 denied, 3 expired, 4 check per VM and 5 partial. List the unavailable declared capabilities under restricted. Partial requires at least one restriction. Send null for a missing diagnostic. Recheck the target and action on each operation. Do not use the visibility switch as an authorization decision.
3. ReadIcon returns a length-prefixed PNG of at most 128 KiB and at most 256 by 256 pixels. Only respond for the advertised hash. A missing or invalid image uses a host glyph.
4. Send SnapshotChanged when the status or description changes. Send Revoked to invalidate grants immediately on the affected control channels. An empty GUID applies to all VMs, a null subject to all subjects. Recheck the current state before any new delivery. Generate a new instance ID on every service restart.
5. For example, the console module may return name “Extreme session”, description “Console, USB and camera redirection”, version “1.0.0”, null hash and the three names listed under registration. A fully authorized service then returns 6, 1, an empty list and null diagnostic. Desktop and Server both consume this shape.

### Console capabilities

HelloAck is 0x8001. Generate a nonempty service instance ID at process startup. On console and device channels, feature bit 0 is the required CPU ring, bit 1 is keyed-mutex NT texture delivery, bit 2 selects per-VM device operations on a control connection, bit 3 selects independent display settings and source transport policy, bit 4 selects desktop local video files, bit 5 selects desktop USB inventory details, bit 6 selects the physical host USB inventory on desktop control connections, bit 7 selects USB recovery, bits 8–13 select the direct delivery modes below, bits 14–16 select extended clipboard, dynamic control and dynamic display respectively, and dedicated session bit 17 (DynamicGpuUpgrade) selects GPU availability notifications. Bits 18–63 are reserved. Select a subset of the offered bits. Session and control connections must agree on the service instance. Keep the verified control connection open for concurrent queries and invalidations. ExHyperV reads extension status and can request the explicitly negotiated device operations. Activation, host maintenance and VM component deployment belong to the extension installer and management tools. The extension's background Windows service should run automatically so status and activation state are always queryable, while the management application owns driver start and stop. Opening a session never starts a stopped driver.

A Desktop control Hello with request ID 1 and both transports offered has these 53 bytes.

```text
45 58 48 43 01 00 00 00 20 00 01 00 35 00 00 00
01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
00 00 00 00 00 00 00 00 01 00 00 00 00 03 00 00
00 00 00 00 00
```

Snapshot fields in order are version:u64, Host, Authorization, Guest, Transport, transportKind, surfaceEpoch:u64, supported:u64, granted:u64, control state, list of modes (max 256), guestSession:text, isolationDomain:text, reason:text, diagnostic:text. Use the Core numeric enums. Stage values 0 through 6 mean unknown, unverified, unreachable, access denied, missing, incompatible and ready. Low capability bits 0 through 5 mean video, input, clipboard, discrete resize, audio output and audio input, with bits 6 through 63 reserved for future extension modules. Transport 1 means CPU and 2 means GPU. Increment snapshot version on changes to any effective grant, scope, mode, status reason or capability. Publish invalidation for the VM before allowing continued delivery under changed rights. A zero VM invalidates all watched VMs.

For SnapshotChanged, a non-null subject invalidates that viewer's grant. Null or an omitted trailing subject invalidates every subject in the selected VM scope. On Server the final viewer send gate cuts off that subscription. A shared source remains bound to the trusted Server, guest session and isolation domain. Send ControlChanged or SessionDisconnected on its dedicated pipe to withdraw the source grant itself.

An empty VM GUID requests host-only status. Permit fallback only after confirming equivalent rights and the same guest session.

## Dedicated session

When the dedicated Hello selects optional feature bit 8, CPU delivery uses
`94 CpuDirectAttach` in place of `64 CpuRingAttach` and `65 CpuFrameReady`.
Its payload is `transferId:u64, readOnlySection:u64, frameReadyEvent:u64,
epoch:u64, sectionBytes:i32, slots:i32, slotBytes:i32`. Both handles belong
to the verified consumer process. The section grants map-read and the
auto-reset event grants synchronization only. Send one TransferAck for the
attachment. A negotiated direct CPU source sends no FrameConsumedAck or
per-frame pipe message. Without this feature, use acknowledged frame delivery.

The data producer publishes complete frames using the existing CPU slot
layout and commit protocol. It signals the event after publishing, including
the initial frame. Signals may coalesce. The consumer selects the newest
committed sequence in this epoch and verifies the commit again after the
copy. Slots may be reused without waiting for a reader. Each subscription
has its own event and revocable resources. Resize or reconfiguration replaces
the attachment with a higher epoch. The producer stops writing to retired
resources before acknowledging a revocation. Only negotiate bit 8 when
the data producer supports direct publication and independent withdrawal.

Optional dedicated Hello bits 9 (keyboard and pointer) and 10 (microphone)
select independently revocable uploads. Message 95 DirectUploadAttach has
`transferId:u64, section:u64, dataReadyEvent:u64, feature:u64,
generation:u64, sectionBytes:i32, slots:i32, slotBytes:i32`. Each mapping
is new, zeroed, confined to one VM, direction, consumer and effective grant.
Transfer map-write and event-modify-state rights. The consumer acknowledges
the attachment once. A selected upload has no per-packet pipe fallback.

The 64-byte header starts with consumed and published signed 64-bit counts
at offsets 0 and 8. Each aligned slot starts with a one-based sequence (i64),
message kind (u16), zero (u16), body length (i32), and the corresponding payload.
Counts are initially zero. Use slot `(sequence - 1) % slots`. The consumer
publishes complete records with a release store to published, then signals
the event. The receiving endpoint copies and validates untrusted records
before dispatch, tracks consumption and grant ownership privately, then
publishes consumed. It must independently enforce VM scope, role, generation,
message type and sequence even if the writer changes any byte in the mapping.
Revoke the receiver before reassigning a device or acknowledging withdrawal.
There are 1–256 slots, stride is 8-byte aligned and 256 bytes to 1 MiB,
and a mapping is at most 16 MiB. Keyboard stride must fit a full 1024-key
batch (at least 4136 bytes). A microphone call spanning slots commits only
if the full group fits. A full keyboard queue terminates the session so that
the owner releases held keys. A full microphone queue returns backpressure.

ExHyperV opens another instance of the same registered pipe and verifies the service again. Hello uses dedicatedSession=1. Each open connection owns a separate stream of requests, events and resource IDs. Successful responses have empty bodies unless a layout is given.

Dedicated feature bit 11 enables direct speaker delivery. After AudioAvailability
announces output readiness, message 96 SpeakerRingAttach transfers the same fields as
CpuDirectAttach. Each consumer receives a new read-only section and a wait-only event.
Its 64-byte header starts with published:i64 and stopped:i64. For sequence s starting
at 1, slot (s-1) modulo slots starts with commit:i64, rate:i32, channels:i32,
format:i32, length:i32 and timestampTicks:i64, followed by PCM bytes. A producer
writes commit=2s-1, fills the slot, then publishes commit=2s and published=s with
release barriers and signals the event. Consumers read all stable records in order,
discard torn records and end that audio subscription on overrun or stopped=1. Revoke
sets stopped and signals before releasing the producer. Each attachment receives
one TransferAck. Selecting bit 11 excludes AudioOutput messages on the session pipe.
Accept 2–256 slots, 8-byte-aligned strides between 256 bytes and 1 MiB, and a total
section size of exactly 64 + slots × stride, up to 16 MiB.

Dedicated feature bit 12 with bit 1 enables direct GPU ready notifications.
Attach textures with message 67 as usual. After the texture slots are
acknowledged, use message 97 GpuSignalStreamAttach with
`transferId:u64, readHandle:u64, deliveryId:u64, epoch:u64`. Duplicate
a non-inheritable read-only byte-stream handle into the verified consumer process.
It must support overlapped reads and belong to this delivery and epoch alone.
Each fixed-size record is `slot:i32, sequence:i64,
readKey:u64, returnKey:u64`. TransferAck acknowledges the handle once.
Frame-ready messages on the control pipe are excluded. A closed or broken
stream causes only its renderer to follow its existing transport fallback.
Texture reads still use the per-slot keyed mutex. Never recycle a texture
while its consuming GPU can still read it.
    
Feature bit 13 selects plain NT textures with a per-delivery completion mailbox.
It can be selected independently of bit 1, including on the control connection
to report GPU availability. All textures transferred with 67 for this path have
BGRA8 format, one mip, slice and sample, SHARED_NTHANDLE and SHARED flags,
and read-only consumer handles. After TransferAck for each surface, send 98
GpuLeaseAttach with transferId:u64, section:u64, readyEvent:u64,
completionEvent:u64, deliveryId:u64, epoch:u64. Duplicate an 8192-byte
read/write section, a wait-only auto-reset event and a set-only event into
the destination process bound to that session. Acknowledge the attachment once using 72.

Offsets 0, 8, 16, 24, 28 and 32 store commit:i64, epoch:u64, sequence:i64,
slot:u32, stopped:u32 and lastCompleted:i64. A producer waits for its GPU
before publishing, writes commit=2*sequence-1, then the metadata, then commits
2*sequence with release ordering and sets readyEvent. A consumer checks both
commit reads and its epoch, and acknowledges only the acquired sequence after
all GPU reads complete or after discarding a frame before any read. It writes
lastCompleted and signals completionEvent. The producer permits one outstanding
read per delivery and verifies its own outstanding sequence. Each delivery
has independent textures and synchronization. Stopping a delivery retires
the pool, publishes stopped=1 and wakes its consumer. Never reuse its textures
for another grant. Setup failure can send 99 GpuDeliveryUnavailable with
deliveryId:u64. It affects only that delivery and permits a 69 request under
the configured fallback policy. Mode 98 excludes per-frame pipe notifications.

| ID | Operation | Body or result |
| --- | --- | --- |
| 16 | OpenSession | vm:guid, width, height, desktopScale:u32, connectTimeoutTicks:i64, hostCursor:flag, clipboard:flag, audioOutput:flag, audioInput:flag, viewerContext:text, viewerSubject:text, snapshotVersion:u64, guestSession:text, isolationDomain:text. Result is assignedSession:u64, nonzero. |
| 17 | StartSession | Empty. Use assignedSession in all subsequent envelopes including this request. |
| 18 | CloseSession | Empty. Acknowledge after stopping writes and releasing session resources. |
| 112 | GpuDeliveryAvailable (dedicated session feature bit 17, DynamicGpuUpgrade) | Empty server push (request = 0, session = assignedSession). Requires direct GPU leases and bit 17. An active Auto session streaming CPU frames may call OpenDelivery without reconnecting when a direct GPU source becomes available. |
| 19, 20 | SessionConnected, SessionLoginCompleted | Empty pushes. |
| 21 | SessionDisconnected | code:u32, reason:text. Terminal push. |
| 22 | ControlChanged | Control state push. Increase generation at every control handoff. |
| 110 | TakeControl (dedicated session, feature bit 15) | Empty request. Result is `accepted:flag, generation:u64`. When accepted, the service revokes and drains the previous input owner before pushing `ControlChanged(CanView=1, HasControl=1, generation)` and replying. |
| 111 | ResizeDisplay (dedicated session, feature bit 16) | generation:u64, width:i32, height:i32, desktopScale:u32 (0 retains scale), dynamic:u32 (1 auto, 0 fixed). Zero dimensions apply scale only. Retains the active refresh rate. Same reply as SetMode. |
| 91 | SetResolution (dedicated session, feature bit 3) | Same fields and reply as SetMode. Use only the selected dimensions, retain the current refresh rate if supported, otherwise choose the closest supported rate with ties going to the lower rate. |
| 23 | SetMode | generation:u64, id:text. Result is accepted:flag, hasMode:flag, followed by one mode when present. |
| 24 | CursorShape | present:flag, then width, height, hotX, hotY and exactly width × height × 4 BGRA bytes if present. Maximum 512 per dimension. |
| 25 | CursorState | x, y, visible:flag, composited:flag, coordinateSpace (1 desktop pixels), shapeVersion:u64. |
| 26 | ClipboardAvailability | providerId:text, vm:guid, guestSession:text, ready:flag, canRead:flag, canWrite:flag. |
| 27 | ClipboardData | list of up to 256 formats, each id:u32, name:text, data:blob. |
| 28 | SetClipboard | generation:u64 and same list, client notification. |
| 29 | AudioAvailability | inputDirection:flag, available:flag, followed by a format only for available input. |
| 30 | AudioOutput | format, sequence:i64, timestampTicks:i64, samples:blob. |
| 31 | AudioInput | generation:u64, format, samples:blob. Client notification. |
| 40 | InputKey | input prefix, scanCode:u16, extended:flag, down:flag. |
| 41 | InputKeys | input prefix, list of 1 through 1024 keys in the same layout. |
| 42 | InputPause | input prefix. |
| 43 | InputSyncLocks | input prefix, keyboard toggle mask:u32. |
| 44 | InputPointer | input prefix, x:u16, y:u16, button:i32, down:flag, wheel:i16. |
| 45 | ReleaseAllInputs | input prefix. |

Extended clipboard (Hello bit 14) supports four formats. Text uses CF_UNICODETEXT (13), DIB uses CF_DIB (8), HTML uses the registered name `HTML Format` (slice ID 0x48544D01), and PNG uses `PNG` (slice ID 0x504E4701). Neither this feature nor the base clipboard negotiates CF_DIBV5 (17) or Rich Text Format. Clients omit those entries before sending, report `ConsoleIpcClipboardFormatDropped` locally without clipboard contents, and reject a nonempty offer if filtering leaves no formats.

Input prefix is generation:u64, sequence:u64. Input messages are client notifications. Reject stale generations and non-increasing input sequences, including delayed releases. Release keys held by the old owner at handoff or disconnection. Reject new input during close. Audio format is sampleRate, channelCount, sampleFormat (0 signed little-endian 16-bit PCM, 1 little-endian float32). Limit packets to 1 MiB of complete interleaved sample frames, 1 through 32 channels, rates up to 384000 Hz. Time fields in ticks count 100 ns intervals.

## Directed resources

For handle delivery only, the sender binds the destination process to the connected session pipe before using DuplicateHandle. Disable inheritance and restrict access. Never ask a client to open arbitrary named objects or to supply a destination PID. Raw handles are positive zero-extended Windows handle values in u64 fields. The first two fields of each attach are transferId:u64 and rawHandle:u64. Transfer IDs start positive and strictly increase across **all** new transfers on a session. A retry must repeat the identical ID and already-transferred value in stream order. Process a new ID exactly once and immediately take ownership. A repeated ID must never close a recycled handle. TransferAck acknowledges receipt only. The service must bound outstanding transfers and stop transferring after an uncertain write. It may retransmit an identical notification on the same live stream. Never remotely close a reported client handle. Process exit closes outstanding destination handles.

| ID | Operation | Body |
| --- | --- | --- |
| 64 | CpuRingAttach | transfer prefix, epoch:u64, mappingBytes, slotCount, slotStride. |
| 65 | CpuFrameReady | epoch:u64, slot, frameSequence:i64. |
| 66 | FrameConsumedAck | epoch:u64, slot, frameSequence:i64. Client has finished its read attempt. |
| 67 | GpuSurfaceAttach | transfer prefix, deliveryId:u64, epoch:u64, slot, adapterLuid:i64, width, height. |
| 68 | GpuFrameReady | deliveryId:u64, epoch:u64, slot, sequence:i64, readKey:u64, returnKey:u64. |
| 69 | RequestCpuPath | deliveryId:u64. Response gives newEpoch:u64 strictly greater than the retired GPU epoch. |
| 70, 71 | OpenDelivery, CloseDelivery | deliveryId:u64, client notifications scoped to this session. |
| 72 | TransferAck | transferId:u64, client notification. |

The CPU stream serves legacy frame consumers of the same authorized session. The service supplies complete snapshots for CPU subscribers and starts a new CPU ring epoch with a full frame on downgrade. OpenDelivery allocates a separate bounded GPU pool for that delivery. CloseDelivery releases its GPU subscription. A CPU downgrade continues on the session CPU stream even if the renderer subsequently closes the GPU subscription. Other GPU deliveries and sessions continue independently. Bit 13 also supports per-delivery completion on plain NT textures.

### CPU ring

Duplicate a section with FILE_MAP_READ. MappingBytes must equal slotCount × slotStride, max 256 MiB, 1 through 64 slots. Stride is divisible by 8. Slot-relative offsets are in bytes and divisible by 4. Pixels and nonempty arrays must start after the 72-byte header and fit entirely within the slot. Zero-length arrays may have offset zero.

| Slot offset | Encoding |
| --- | --- |
| 0, 8, 16, 24 | commitSequence:i64, epoch:u64, frameSequence:i64, baseSequence:i64 |
| 32, 36, 40, 44 | updateKind, width, height, BGRA stride in bytes |
| 48, 52 | pixelOffset, pixelLength |
| 56, 60, 64, 68 | dirtyCount, moveCount, dirtyOffset, moveOffset |

A dirty record is x, y, width, height (16 bytes). A move is sourceX, sourceY and a destination dirty record (24 bytes). At most 4096 entries per array. All rectangles and move sources must be inside the desktop. Width and height are 1 through 8192, pixelLength equals stride × height and is at most 64 MiB. Stride is divisible by 4 and at least width × 4. Each slot contains the **entire** desktop, including on delta or unchanged updates. Kind 2 is full with exactly one full-desktop dirty rectangle and zero moves, 1 is delta with at least one region, 0 is unchanged with no regions. Base is nonnegative and less than sequence, zero only for a full update.

Publish an odd aligned atomic commit value before modifying any slot bytes, order subsequent writes after that mark, then release-publish a new positive even value when complete. Never reuse a commit value within the epoch. Take an acquire read, copy the header, validate ranges with widened arithmetic, copy regions and pixels into private storage, issue a read barrier and verify the same commit and epoch. Discard a torn or malformed frame. Bounded retries wait for the next notification. Consumers can retain their own snapshots across overwrites, disconnect or mode changes. FrameConsumedAck does not certify GPU completion.

### GPU textures and teardown

Export a BGRA8 single-sample, single-mip, single-array D3D11 texture using SHARED_NTHANDLE and SHARED_KEYEDMUTEX and a read-only DXGI shared handle. Keep the capture pool private. Allocate resources per authorized delivery. Index slots 0 through 63 once per epoch and keep their descriptors stable until retirement. The consumer duplicates the cached slot handle locally for each frame lease. It matches the adapter LUID, opens via OpenSharedResource1 and reads only after successful IDXGIKeyedMutex AcquireSync on readKey. ReleaseSync on returnKey follows submitted reads. The service must obtain valid synchronization evidence before reuse, bound in-flight slots and isolate slow or failed consumers. The desktop waits up to 16 ms, the Server encoder up to 10 ms. Selection, open, synchronization or encoder failure can request a CPU path on this delivery only.

Stop writing any resource accessible to a revoked principal before confirming revocation. Retire its epoch and rotate resources for remaining authorized consumers. Old handles may stay open until their holders exit. Enforce quotas across retired and active pools. On CloseSession stop accepting input, release held keys, stop new delivery and drain in-flight work. Acknowledge close before disconnecting. Clients bound the wait, cancel pending I/O, dispose local views, slot handles and the pipe. Reconnection creates a new session and trust context.

| Error | Meaning |
| --- | --- |
| 0xEC000001 BackendUnavailable | Cannot reach the backend or the service disconnected unexpectedly. |
| 0xEC000002 ProtocolIncompatible | Incompatible version, required feature or framing. |
| 0xEC000003 ViewDenied | Authentication failed or view authority was withdrawn. |

Only an independently authorized fallback may follow unavailability or incompatibility. ViewDenied ends the subscription.

### Optional per-VM device operations

On a separate control connection, Hello bit 2 negotiates messages 80 through 87 below. Messages 88 through 90 also require bit 3 on that connection. Peers without device operations may select bit 0 alone. Each request carries the same Target as InspectSnapshot. The VM must be nonempty. Queries take no additional fields. A change takes one previously returned opaque selection ID (64 ASCII hexadecimal characters). Do not accept a path, device address, arbitrary command, installation action or activation action. The service checks the authenticated subject, VM, applicable entitlement and current resource ownership on every operation.

| ID | Request |
| --- | --- |
| 80 | List video input sources |
| 81 | Start the selected video input |
| 82 | Stop the selected active video input |
| 83 | List eligible or assigned USB devices |
| 84 | Assign the selected USB device to this VM |
| 85 | Return the selected device owned by this VM |
| 86 | Query the target VM's supported display modes and the applied mode |
| 87 | Apply one mode from the target's current list and read back the result |
| 88 | Read per-VM source transport choices (Auto, Cpu, Gpu). Active marks the configured policy. |
| 89 | Apply one source transport choice and read it back. Forced GPU disallows CPU capture fallback. |
| 90 | Apply only the selected mode’s refresh rate at the VM’s current resolution. Reject unsupported combinations. |

The external service owns persistence of the per-VM source transport preference (`Auto`, `Cpu`, or `Gpu`, defaulting to `Auto` when unset). Clients use operations 88 and 89 to read and change the preference without accessing the extension's private storage format. The selected option alone does not establish which source path is delivering frames.

All replies in this group contain canChange:flag, count:i32 (0–256), then count entries (id:text, label:text, active:flag). Labels contain 1–160 printable characters. An active entry represents an input already running or a device assigned to the target. A mutation returns the updated list. Treat a lost reply as an uncertain outcome and query again. The authenticated service remains the authority. The three-second Hello deadline is unchanged. Device operations run independently from video session and snapshot connections.

On desktop control connections with Hello bits 2 and 5 negotiated, operation 83 appends the following read-only display fields after each entry's active flag, in order. They are the USB VID:PID pair (text, four hex digits per ID), USB class (i32, -1 if unknown), hub and port numbers (two i32, 0 if unknown), host disk model (text, up to 120 printable characters), capacity in bytes (i64, 0 if unknown), and mounted drive letters (text, up to 26 uppercase ASCII letters). Missing text is empty. Without bit 6 the list is limited to devices published for this VM. With bit 6, the desktop device list includes unavailable physical devices and hubs. Composite functions are grouped under their physical device. Each entry in reply 83 ends with an i32 availability value after any bit-5 fields: 0 available, 1 attached here, 2 owned by another VM, 3 hub, 4 missing physical interface, 5 restricted, 6 no read-only support, 7 unsupported, 8 disconnected, 9 busy, 10 recovery required, 11 unknown, 12 access denied, 13 system disk, 14 in use by a running VM. Unknown values disable selection. Mutations with bit 6 still require VM control and are revalidated against current device state. Assigning an unpublished device requires a verified elevated local administrator. Other clients retain the published device policy. Earlier clients and services retain the original entry layout. Operations 84 and 85 continue to select a device exclusively by its opaque ID.

Desktop clients that negotiate Hello bits 2 and 4 can also issue 92 (start local video). The target is followed by the display basename (text) and an already-open synchronous, seekable, read-only disk file handle (u64) belonging to the desktop process bound to that pipe. The caller keeps the file open until the reply. The service validates the target's camera entitlement and control permission and checks file ownership and duplicates the read capability from that process. It never reopens a path provided by the caller. Playback loops until operation 82, revocation or shutdown. The response is the same device list as operation 81. A legacy service still supports the published-source list without bit 4.

For display modes, the label is WIDTHxHEIGHT@HZ in ASCII decimal and the active flag identifies the mode read from the VM. Clients group these pairs by resolution. A change requires control permission and must return the applied mode. Operations 86 and 87 may return Incompatible on older services.

Desktop control connections negotiating bits 2, 6 and 7 can request recovery of a USB device previously assigned to the target VM. Inventory value 15 means the device has an unfinished assignment to this VM and the user can request its return to the host. Clients without bit 7 receive value 10 instead. Operation 93 uses the same target and opaque selection as USB return. The service rechecks authorization, device identity, assignment and ownership before acting. Completion requires a confirmed return. After a failure or lost reply, query inventory again before retrying.
