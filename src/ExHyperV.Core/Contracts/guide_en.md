# ExHyperV.Core API

`ExHyperV.Core` is a core Hyper-V class library embedded directly inside Windows application processes, providing **VM management, hardware configuration, import/export, GPU partitioning deployment**, and **remote console video/keyboard/mouse interaction**.

## Getting Started

Getting started takes just three steps: **meet the runtime requirements → retrieve the VM GUID → call the target service with that GUID**.

### Requirements

- **Target framework**: `net11.0-windows` (`ImplicitUsings` recommended)
- **Permissions**: Run the host process with **administrator privileges** and enable the Hyper-V management feature on Windows
- **Referencing**: Projects in the same repository can reference `ExHyperV.Core.csproj` directly. For standalone deployment, ship `ExHyperV.Core.dll` along with its dependencies
- **Common namespaces**:

```csharp
using ExHyperV.Models;
using ExHyperV.Services;
```

### First Working Example

Start by instantiating `VmQueryService` to list local VMs. **Keep `vm.Key` (the VM GUID)** — because VM display names can be duplicated or renamed, subsequent power control, configuration changes, and console connections all identify VMs by GUID rather than name.

<!-- api-example-list:start -->

<!-- api-example-list:end -->

### Common Tasks Quick Reference

| What you want to do | Entry point | Details |
| --- | --- | --- |
| Query lists, configuration, IP addresses, or runtime state | `VmQueryService.QueryAsync` | [Querying Data](#querying-data) |
| Start, shut down, restart, or force turn off | `VmPowerService.ExecuteControlActionAsync` | [Modifying Configuration](#modifying-configuration) |
| Rename or change CPU, memory, network adapters, or disks | `VmEditService` / `VmProcessorService` / `VmMemoryService` / `VmNetworkService` | [Modifying Configuration](#modifying-configuration) |
| Create, delete, import, or export VMs | `VmCreateService` / `VmDeleteService` / `VmImportService` / `VmExportService` | [Creating, Importing, and Exporting](#creating-importing-and-exporting) |
| Configure GPU-PV partitioning and drivers in one workflow | `GpuDeploymentSession` | [Deployment Workflow](#deployment-workflow) |
| Display VM screen, send keyboard/mouse input, and sync clipboard | `ConsoleService` / `VmScreenshotSource` | [Connecting and Interacting](#connecting-and-interacting) |
| Handle errors, cancellation, and cleanup consistently | `ApiResponse` / `CoreOperationException` | [Results, Cancellation, and Resource Disposal](#results-cancellation-and-resource-disposal) |

## Querying Data

The query API uses an on-demand ("a la carte") design: pass only the fields you actually need instead of pulling every property of a VM every time. This improves performance and avoids triggering unnecessary underlying WMI or performance counter queries.

### Composing Fields on Demand

Add the desired fields to `VmQueryRequest`. Read VM-level properties (such as memory size and name) directly from the VM row, and read one-to-many devices such as network adapters and disks from their corresponding child collections.

<!-- api-example-query:start -->

<!-- api-example-query:end -->

A few common details:
- **Target scope**: Pass a list of GUIDs as the second parameter of `VmQueryRequest`. **Omitting it** queries all VMs, whereas passing an **empty list** returns an empty result immediately. Any GUIDs that cannot be found are returned in `MissingVmIds`.
- **Dynamic field selection**: If you do not know the available field names ahead of time, enumerate `VmQueryFields.All` or look one up by identifier using `VmQueryFields.Find("Memory.Startup")`.
- **Collection keys**: `VmQueryRow.Key` distinguishes items within the same collection (for VMs it is the GUID, and for devices it is the device identifier. Boot-order keys include the ordinal position and change after reordering).

### Checking Whether a Value Was Read

An outer `response.HasData` value of `true` only indicates that the overall query succeeded. For any individual field, check `field.HasValue` first and only read `field.Value` when it is `true` (including valid `0`, `false`, or empty string values).

When a value is missing, inspect `field.State` to determine why:

| State | Plain meaning | Common scenarios |
| --- | --- | --- |
| `Available` | Valid data was read | For network adapter or disk collections, an empty list means genuinely zero items |
| `NotRequested` | The field was not selected | Omitted from the request parameters |
| `NotApplicable` | Not meaningful in the current state | For example, reading CPU usage while the VM is turned off |
| `WarmingUp` | Counter is still warming up | Sampling just started, and a value will appear on the next poll |
| `Unsupported` | Not supported on this system | Host Windows version or hardware lacks support for the feature |
| `Unavailable` / `Ambiguous` / `Failed` | Not obtained, could not be attributed, or failed to read | Inspect `Error` and `Failure` when troubleshooting |

### Real-Time Performance Monitoring

When plotting live CPU, memory, or network charts, **reuse the same `VmQueryService`, `HyperVCpuMonitorService`, or `HostCpuThreadMonitorService` instance** for periodic polling — both performance counters and kernel context-switch (ETW) timeslice accumulation rely on the same instance to link baselines across adjacent windows.

Data from different sources within a single request may complete in different milliseconds. Check each field's `ObservedAtUtc` for its sample timestamp, and inspect `Timings` to diagnose slow stages.

<!-- api-example-monitor:start -->

<!-- api-example-monitor:end -->

To break down CPU timeslice shares across the host and each running VM from the perspective of host logical processors (threads 0..N-1), use `HostCpuThreadMonitorService`:

<!-- api-example-host-thread-monitor:start -->

<!-- api-example-host-thread-monitor:end -->

When Root VP samples are missing, `HostUsagePercent` is `null` and total active time remains in `UnattributedUsagePercent`. Only remaining time confirmed to belong to guests is counted in `UnattributedGuestUsagePercent`. For host network throughput, use a caller-owned `HostNetworkTelemetryService`: the first observation returns `WarmingUp`, read rates from `Throughput` on valid observations, and dispose the instance when done. Disk throughput, IOPS, queue length, and error count each maintain their own sampling state.

## Modifying Configuration

Keep three principles in mind when modifying configuration: **identify VMs by GUID, check modification conditions beforehand when needed, and submit only the fields you changed**. Mutating properties on queried objects does not automatically write changes back to Hyper-V.

### Simple Operations: Direct Calls

For single-step operations such as renaming or power control (`VmPowerService.ExecuteControlActionAsync`), pass `vmId` and the parameters directly to the service, then check `result.Success`:

<!-- api-example-operation:start -->

<!-- api-example-operation:end -->

### Partial Updates: Using `changedProperties`

Processor (`VmProcessorService`), memory (`VmMemoryService`), and network adapter (`VmNetworkService`) configurations contain many settings. To avoid overwriting changes just made by another caller or the system, write methods require a `changedProperties` collection — **only properties explicitly named in that collection are modified**.

If you already know the exact field to change, construct the request directly and include only that property name:

<!-- api-example-processor-change:start -->

<!-- api-example-processor-change:end -->

A safer pattern is **read-modify-write**: `GetVmMemorySettingsAsync` and `GetVmProcessorAsync` return a `VmSettingsSnapshot<T>`. Confirm the original values are valid via `States`, apply your edits, and pass back the modified property names:

<!-- api-example-settings-snapshot:start -->

<!-- api-example-settings-snapshot:end -->

### Installing Windows on a New VM

Use the creation receipt from the current run only for that single newly created VM. Keep the VM turned off after obtaining the receipt so Core can verify the disk and both optical discs before issuing the cold boot. When automatic sign-in is disabled, open the console and complete the first sign-in manually. If the wizard is reopened, call `AttachOrRecoverAsync` with the VM GUID to resume observation. If a disc-swap conflict occurs, the cleanup state retains `Conflict` for the UI to display.

<!-- api-example-windows-install:start -->

<!-- api-example-windows-install:end -->

### Three Common Configuration Questions

1. **How do I know in advance whether a button should be disabled?**
   Call `GetModificationCondition(...)` on the corresponding service (for example, `VmProcessorService.GetModificationCondition` or `VmMemoryService.GetModificationCondition`). It tells you whether the setting can be changed in the current power state, why not if blocked, and what state to transition to first. The UI can use this to control button state, and Core re-validates internally upon submission.
2. **Does passing `null` mean "leave unchanged" or "reset to default"?**
   It depends on the property: passing `null` for `CpuBrandString` clears it, while passing `null` for certain advanced properties such as frequency and energy efficiency preference resets them to "unset". For other nullable properties, `null` usually means skip without changing. Refer to the documentation on each settings class for exact rules, and never submit an entire queried object verbatim as a change list.
3. **When do changes take effect?**
   Some settings (such as dynamic adjustments to certain memory settings or connecting a network adapter) take effect immediately, while others require the VM to be turned off. If an operation triggers changes that require restarting the host, `RequiresRestart` in the return value will be `true` and `RestartReasons` will explain why. In addition, Core automatically serializes CPU and memory writes for the same VM across processes to prevent concurrent corruption.

Disk capacity inspection (`InspectResizeSafetyAsync`) temporarily mounts the image read-only when it needs to read partition boundaries. This method is not exposed in MCP read-only mode. Exporting Guardian public key material writes files and therefore also requires write permission.

## Creating, Importing, and Exporting

Creation, deletion, import, and export are all designed around a **single VM**. If your application needs batch creation or migration, orchestrate concurrency, queue ordering, and overall progress at a higher layer.

### Creating and Deleting

To create a VM, populate `VmCreationParameters`. If the name or directory collides with an existing one, Core resolves the conflict according to policy and reports the final outcome through `ActualName`, `NameAdjusted`, and `Notice`.

<!-- api-example-create:start -->

<!-- api-example-create:end -->

Deletion comes in two levels — choose carefully based on risk:
- `VmDeleteService.DeleteVmAsync`: **Unregisters the VM only**, keeping its configuration files and `.vhdx` disk files intact.
- `VmDeleteService.PurgeVmAsync`: **Permanently deletes the VM**, unregistering it and removing configuration and disk files confirmed to belong exclusively to it. If Core cannot rule out that a disk is shared with or depended on by another VM, it preserves the disk and reports it in the result. Call the preview method beforehand to let the user confirm.

### Importing VMs

Importing is a two-step process: **preview first to obtain a `VmImportBatchSession`, then run the actual import after the user selects options**.

- **Choose one GUID strategy explicitly**: `Preserve` keeps the original VM ID (fails if the same ID already exists locally). `GenerateNew` always assigns a new ID, and you should use the returned `VmId` for subsequent calls.
- **Name, directory, and switches**: When omitted, the original name and host default paths are used. Virtual switches are mapped as "source GUID → target GUID", where mapping to `null` leaves the adapter disconnected.
- **Always dispose with `await using`**: Even if you only inspect the preview and cancel the import, dispose the session so temporary extraction directories are cleaned up.

<!-- api-example-import:start -->

<!-- api-example-import:end -->

If the import source is an **encrypted ZIP archive**, pass the password and extraction quota limits (for zip-bomb protection) via `VmImportArchiveOptions` during the preview stage. Quota consumed during preview counts toward the same batch:

<!-- api-example-archive-preview:start -->

<!-- api-example-archive-preview:end -->

### Exporting and Packaging

First export the VM to a target directory with `VmExportService.ExportAsync` (optionally including disks, snapshots, and runtime state):

<!-- api-example-export:start -->

<!-- api-example-export:end -->

After export succeeds, call `VmExportPackagingService.CreatePackageAsync` if you want to package it into a compressed or encrypted archive (supports AES-256 encryption, and pure ASCII passwords are recommended for cross-tool extraction):

<!-- api-example-encrypted-export:start -->

<!-- api-example-encrypted-export:end -->

## Deployment Workflow

Configuring GPU-PV (GPU partitioning) and installing drivers for a VM involves several sensitive steps: checking the host, adjusting MMIO space, shutting down the VM if needed, scanning guest system partitions, and copying drivers into an unencrypted Windows system partition. Because user decisions are required along the way, Core models this as a **pausable session workflow** (`GpuDeploymentSession`).

### Running Deployment in a Loop

Call `StartAsync()` once. Whenever `State == GpuDeploymentState.WaitingForDecision`, present `PendingDecision` and pass the current request ID together with the user's choice to `SubmitDecisionAsync(...)`. When the user cancels, call `CancelAsync()` and await the returned status.

<!-- api-example-workflow:start -->

<!-- api-example-workflow:end -->

### Handling Failures or Cancellation Mid-Deployment

Read `State`, `OutcomeUnknown`, and `AllowedActions` from the final status.

- `Completed`: The selected deployment steps finished (if the user chose to skip driver installation, only the assigned GPU partition and optimization settings remain).
- `CleanupRequired`: Temporarily mounted disks or partially configured adapters were left behind.
- A status of `OutcomeUnknown == true` means the final outcome of an underlying operation still needs verification. Call `ReconcileAsync()` when `AllowedActions` includes `Reconcile`. Call `RetryCleanupAsync()` only after this flag is cleared and `RetryCleanup` is permitted.

<!-- api-example-gpu-recovery:start -->

<!-- api-example-gpu-recovery:end -->

Call `session.GetStatus()` to retrieve the latest deployment status. In the status object, `Steps` records executed steps and `Recovery` provides recorded native operations, observations, and pending resources. Perform reconciliation and cleanup on the original in-process session instance.

## Connecting and Interacting

`ConsoleService` connects to the VM screen and exchanges keyboard, mouse, and clipboard data. If you only need static thumbnails for a list view, **do not open a connection** — capture one directly over WMI with `VmScreenshotSource.CaptureAsync()`.

### Choosing Basic or Enhanced Session

| Connection mode | Constant identifier | Best suited for | Capabilities |
| --- | --- | --- | --- |
| Basic session | `RdpBasic` | Boot screens, BIOS/UEFI access, OS installation, or when Enhanced session is disabled | Video, keyboard, mouse |
| Enhanced session | `RdpEnhanced` | Day-to-day remote desktop use (requires guest support and Enhanced session enabled) | Video, keyboard, mouse, bidirectional clipboard, dynamic resolution resize, bidirectional audio |

Both backends are currently implemented on top of HvRDP. Call `ConsoleService.GetBackends()` to query the list of available backends.

### Connection and Screenshot Example

Keep two rules in mind: **subscribe to events before calling `Start()`**, and **each connection object can be started only once** — create a new instance to reconnect after disconnecting.

<!-- api-example-resource:start -->

<!-- api-example-resource:end -->

### 4 Practical Tips for Video, Input, and Clipboard

1. **Avoid heavy work inside the `FrameReceived` callback**
   Events are raised on background threads, so dispatch UI updates back to the UI thread. Return from the callback as quickly as possible, and **never synchronously wait for the current connection to disconnect inside the callback**, as doing so will deadlock.
2. **Frame memory is borrowed**
   The `ConsoleFrame` passed to `FrameReceived` is valid only for the duration of the callback. To render or save it asynchronously, call `frame.Retain()` first and make sure to call `Dispose()` when finished, or call `CopyPixels()` for an independent byte array copy.
3. **Capture the current frame anytime**
   Call `Video.CaptureFrame()` to grab the latest complete frame from the active connection (returns `null` if no frame is available, and remember to dispose the returned frame). Basic session and Enhanced session maintain independent video streams and do not substitute for each other.
4. **Keyboard, mouse, clipboard, and audio**
   Use `Input.SendKey()` / `SendKeys()` for keyboard input and `SendPointer()` / `SendClick()` for mouse input (coordinates are in guest desktop pixels). **Call `ReleaseAllInputs()` when your application window loses focus** to prevent Ctrl, Alt, or the left mouse button from getting stuck down. Clipboard and bidirectional audio (`AudioOutput` / `AudioInput`) are available only in Enhanced session. Readiness for each channel is exposed via `IsAvailable` on its corresponding interface, and callers can subscribe directly to PCM audio output or submit PCM input in the current `Format`.

## Results, Cancellation, and Resource Disposal

### Reading Return Values and Errors

Most operations return `ApiResponse` or `ApiResponse<T>`, while a few methods throw `CoreOperationException` directly (its `Result` property carries the same complete error details):

- **Checking success**: For payload-free responses, check `Success`. For responses with data, check `HasData` before reading `Data` (a successful query with no records is marked `IsEmpty`, distinct from an error).
- **Branch on `ErrorKind`, display `Error` to users**: `Error` text may be localized or reworded, so never match error strings in code — inspect `ErrorKind` instead. Check `ErrorSource`, `Code`, and `Exception` when diagnosing underlying WMI/Win32 error codes.

| `ErrorKind` | Recommended handling |
| --- | --- |
| `InvalidArgument` | Parameter is out of range or malformed — fix the input and retry |
| `NotFound` | The target VM or device no longer exists — refresh the list to obtain a current GUID |
| `AmbiguousTarget` | The name is not unique — identify the target by GUID instead |
| `InvalidState` | The VM power state is incompatible (for example, changing an offline-only setting while running) — transition to the required state first |
| `AccessDenied` | Insufficient privileges — verify the process is running as administrator |
| `Conflict` | Another operation conflicts or the state has changed — reload the latest state and retry |
| `Unsupported` | The current host version or hardware does not support this feature |
| `OutcomeUnknown` / `CleanupRequired` | Operation outcome is uncertain or temporary resources remain — follow the workflow's reconcile/cleanup procedure |
| `Cancelled` / other | Inspect `Steps` on multi-step results to see which steps finished and where execution stopped |

### Cancellation and Objects That Must Be Disposed

When cancelling an operation that accepts a `CancellationToken`, any underlying call already dispatched to Windows/WMI may have to return before subsequent steps stop — **cancelling does not automatically roll back configuration changes already written**.

Always dispose the following objects when finished:

| Object | Disposal method | Notes |
| --- | --- | --- |
| `VmQueryService` / `HyperVCpuMonitorService` | `Dispose` or `await DisposeAsync` | Waits for in-flight performance counter sampling to finish and releases resources |
| `IConsoleConnection` | `await DisconnectAsync` or `await DisposeAsync` | Disconnects the desktop session and cleans up HvRDP state |
| Frames obtained via `Retain()` or `CaptureFrame()` | `Dispose` each frame individually | Prevents exhausting the frame pool |
| `VmImportBatchSession` / `VmImportSession` | `await DisposeAsync` | Cleans up temporary extraction directories. Check `CleanupState` after disposal |
| Disk mount leases (legacy disk mounts) | `await ReleaseAsync` or `await DisposeAsync` | Unmount promptly after use |

Additionally, if your application enables LAN ARP-assisted IP discovery (`ArpSnoopService.Instance.Start()`), await `SharedBackgroundServices.ShutdownAsync()` once **when the host application finally exits** (do not shut it down on every page navigation, as it cannot be restarted within the same process after shutdown).

## Upgrading Existing Callers

If you are migrating legacy callers to the current `ExHyperV.Core`, focus on the following changes:

| Migration area | Legacy pattern / behavior | New pattern / notes |
| --- | --- | --- |
| **Identifying VMs** | Passed VM name strings | Most APIs now accept a **GUID**. Device operations take the device reference returned by queries |
| **Reading memory / processor settings** | Read `response.Data.Startup` directly | Now returns `VmSettingsSnapshot<T>`: check `States["Startup"] == Available` before reading `Values.Startup` |
| **Partial field writes** | Passed the entire settings object to overwrite | `VmProcessorService` / `VmMemoryService` / `VmNetworkService` require `changedProperties` to specify which fields to modify |
| **Unit conversions** | Legacy UI percentages / scaled values | Processor `Reservation`/`Limit` use `0.001%` (`100000` = 100%). Memory `Weight` uses raw weights. Network adapter bandwidth uses `bit/s` |
| **Create / power / batch tasks** | Built-in batching or default chaining | Core exposes single-VM operations consistently. Batch ordering, naming collision strategy, and post-create auto-start are orchestrated by higher layers |
| **Import options and unknown values** | Handled automatically with default policies | Choose `Preserve`/`GenerateNew` explicitly via `VmImportOptions`. Preview fields `DynamicMemory`, `HasSavedState`, `MinimumMemoryMiB`, and `MaximumMemoryMiB` are now nullable, where `null` means unresolved rather than disabled or zero |
| **Console backend identifiers** | `Enhanced` boolean or the legacy backend name | Use `RdpBasic` / `RdpEnhanced` instead |
| **UI binding and field help** | Core models carried notifications and display text | Core holds pure data only. Property notifications, draft state, and option labels belong in WinUI view models, and field descriptions come from generated `FieldHelp.json` |

## API Reference

<!-- api-reference:start -->

<!-- api-reference:end -->
