# ExHyperV MCP Server

[English](README.md) | [简体中文](README_zh.md)

Windows MCP server for local Hyper-V management and virtual machine console automation, backed by in-process `ExHyperV.Core`.

**Standalone Windows download**　[x64](https://github.com/Justsenger/ExHyperV/releases/download/V2.0.0-Beta1216/ExHyperV.Mcp_V2.0.0-Beta1216_win-x64.zip) / [ARM64](https://github.com/Justsenger/ExHyperV/releases/download/V2.0.0-Beta1216/ExHyperV.Mcp_V2.0.0-Beta1216_win-arm64.zip) (public V2.0.0 Beta1216). No desktop app required. This guide follows the source tree. For older builds check the included guide and `--help`.

## First run

1. Extract the ZIP to a permanent folder on the Windows host. The client starts the executable. You do not need the ExHyperV desktop app.
2. Open PowerShell in that folder. The first command checks Hyper-V and your permissions. The second prints a read-only connection configuration.

```powershell
.\ExHyperV.Mcp.exe --doctor
.\ExHyperV.Mcp.exe --print-config
```

3. Merge only the second command’s `exhyperv` entry into your client’s `mcpServers`, keeping any existing servers. You can also use the settings or CLI instructions below. Pick one method.

Once connected, ask your agent to list VMs. For changes see [Management access](#management-access).

## Connect a local agent

Extract the MCP ZIP to a permanent folder on the Windows host. In any client that supports a local MCP process (stdio), add a server with these settings. The client launches the executable.

| Setting | Value |
|---|---|
| Name | `exhyperv` |
| Command | Absolute path to `ExHyperV.Mcp.exe` in the extracted folder. Run `(Resolve-Path .\ExHyperV.Mcp.exe).Path` there to print it. |
| Arguments | `--access`, `read`, `--lang`, `en` |

**CLI examples.** Open PowerShell in the extracted folder and run the line for your client.

```powershell
# Codex CLI
codex mcp add exhyperv -- (Resolve-Path .\ExHyperV.Mcp.exe).Path --lang en --access read
# Claude Code (all projects for this user, read-only)
claude mcp add --scope user exhyperv -- (Resolve-Path .\ExHyperV.Mcp.exe).Path --lang en --access read
```

For Claude Code in just one project, skip the user-wide command. Run the following from the target project with the actual absolute path. Omitting the scope also binds the server to the current project, which can leave it unavailable outside the extraction folder.

```powershell
claude mcp add --scope local exhyperv -- "C:\Tools\ExHyperV\ExHyperV.Mcp.exe" --lang en --access read
```

Run `claude mcp get exhyperv` from the intended project. If the folder is untrusted, open Claude Code there and review its trust prompt. If the server is missing, check the scope and project directory.

**Config file examples.** Claude Desktop uses `%APPDATA%\Claude\claude_desktop_config.json`. Cursor accepts `.cursor/mcp.json` in the project. Both accept the [JSON example below](#usage-stdio). For other clients, enter the settings above using their MCP configuration format.

**Verify.** Restart the client and wait for MCP to connect. Ask “Use exhyperv’s server_info to report the service version, then check the host’s Hyper-V status.” A version confirms the connection. The host status reports whether Hyper-V is ready. If the first message arrived while the server was still pending, repeat the read-only check once connected.

To update, exit the client, extract the new package to the same folder, restart and repeat the check. To disconnect, delete the exhyperv entry in the client settings or run `codex mcp remove exhyperv` or `claude mcp remove --scope user exhyperv` (for a local registration use `--scope local` in that project). For a client on another machine, see Streamable HTTP below.



## Features

- Query and manage host resources, VMs, CPU, memory, network switches, storage, and checkpoints
- Control VM desktops over native RDP Basic/Enhanced sessions (screenshots, Set-of-Mark annotations, OCR click, keyboard/mouse, clipboard, and batch steps)
- Bind a baseline checkpoint on connect and roll back with automatic reconnect (`console_rollback`)
- Capture and send guest audio in Enhanced Session (`console_audio_capture`, `console_audio_send`)
- Connect to headless Linux, UEFI, or Windows EMS via serial console (`console_serial_*`)
- Package host files into a temporary ISO, list active deliveries, and mount or eject them (`vm_iso_mount_files`, `vm_iso_list`, `vm_iso_eject_files`), or exchange key-value pairs via Hyper-V KVP
- Configure and deploy GPU-PV partitions (`gpu_deployment_*`)
- Inspect and call `ExHyperV.Core` members directly (`core_api_*`)

## Management access

Use `--access read` for inspection. To allow changes, replace Lab with the actual VM name or GUID, generate the new configuration, replace the previous entry and reconnect. The VM allowlist does not restrict host privileges.

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --vm-allowlist "Lab"
```

Default read access exposes vm_inspect for listing VMs, vm_query for batch queries, vm_memory_get and vm_processor_get for settings, vm_checkpoint_list for snapshots and host_system_info for host details. Search other tasks with capability_search, e.g. {"query":"show VM memory"}. Follow via and layout. For direct calls use the tool itself. For nested calls pass tool and arguments to the indicated gateway. Use capability_cleanup to cancel operations or release resources. Look up the exact name if the schema is missing. Unmatched keywords fall back to Core methods. Use group=api to search those directly.

For per-tool approvals run `.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools vm_set_memory --vm-allowlist Lab`. This exposes only memory changes, VM inspection and receipts under their own names. Replace Lab with your VM. In auto loading without an explicit tool list, management actions share `capability_execute`. Check the nested tool, target and arguments for each approval. Avoid blanket approval.

To keep all permitted queries and allow only memory changes, use `--access manage --tools "@read,vm_set_memory"`. Queries stay discoverable. Each selected change has a separate approval and the shared execution tool is absent.

Check the target and requested changes before approving. Cancel if values are truncated. Follow layout in search results. For direct, pass the original fields. For nested, pass tool and arguments. For flat, put fields next to tool, e.g. `{"tool":"vm_set_memory","name":"Lab","startupMiB":768}`. For tools accepting requestKey, flat calls can use `writeKey` instead to keep the target, action and change ahead of the key in alphabetically sorted approval previews. Send only one key and reuse its value on retries. Older nested writes remain supported. Do not mix formats.

Management operations run under the Windows token of the `ExHyperV.Mcp.exe` process. Run your MCP client (or the standalone HTTP server) as Administrator for full Hyper-V access.

### When the client requests approval

For example, Codex CLI users can request human review in an interactive terminal with `codex -a on-request -c approvals_reviewer=user`.

The client may ask for confirmation before sending a write operation such as creating a checkpoint. Review the target VM and the operation in the client's approval prompt before deciding whether to allow it.

- Claude Code in print mode (`-p`) can deny a tool request without a visible prompt. For manual review, use an interactive session. If you embed Claude Code, handle `can_use_tool` in the host and check the tool name, target and changed values before responding.
- If Codex reports `MCP tool call cancelled: interactive approval is unavailable in exec mode`, the client cancelled this call before sending it. Open an interactive Codex session, request the operation again and respond to the prompt. After creating a checkpoint, verify it with `vm_checkpoint_list`.
- If the connection drops after dispatch, inspect the receipt or the VM state before retrying. See [Recover a disconnected request](#recover-a-disconnected-request).

### Tool profiles

Combine the three options independently. The default is `--profile full --access read --loading auto`. The profile sets the scope, access filters permissions and loading determines which tools appear initially.

| Option | Use |
|---|---|
| `--profile full` | All tools, including VM management, console control and Core APIs |
| `--profile computer-use` | Desktop input, screenshots and serial sessions, plus VM lookup, power, checkpoints, ISO delivery and key-value exchange |
| `--profile vm-manage` | VM creation, settings, devices, image catalog and Core APIs without console control |

Desktop work can require locating, starting or restoring a VM, so the two specialized profiles share those tools.

- `--access read` permits inspection. Only `manage` enables changes. Selecting a profile or filtering tools never grants write access.
- `--loading auto` discovers tools on demand. Use `all` to list every permitted tool directly. Explicitly selected writes keep separate approval entries in either case.

For example, `--profile computer-use --access manage` discovers desktop actions on demand. `--profile vm-manage --loading all` lists read-only management tools directly. Replace the removed `--read-only` flag with `--access read`.

### VM Allowlist

Pass `--vm-allowlist` (or set `EXHYPERV_MCP_VM_ALLOWLIST`) to restrict accessible VMs by GUID or case-insensitive wildcard name pattern (up to 256 comma-separated entries):

```powershell
.\ExHyperV.Mcp.exe --print-config --access read --vm-allowlist "Win11-Lab*,01234567-89ab-cdef-0123-456789abcdef"
```

When `--vm-allowlist` is active, direct Core reflection for `vm`, `devices`, `console`, `utilities`, and non-read-only or cross-VM `host`/`core` APIs is blocked so operations stay within the configured VM scope.

### ISO Directory Restriction

Pass `--allowed-iso-paths` (or set `EXHYPERV_MCP_ISO_ROOTS`) to restrict which host directories `vm_iso_mount_files` may read:

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools "vm_inspect,vm_iso_list,vm_iso_mount_files,vm_iso_eject_files" --allowed-iso-paths "D:\VmShare,E:\Drivers"
```

When listening on a non-loopback HTTP address without `--allowed-iso-paths`, ISO delivery defaults to a dedicated sandbox directory.

### Text-Only Vision Mode

Pass `--text-only-vision` (or set `EXHYPERV_MCP_TEXT_ONLY=1`) to omit binary screenshot images and return structured Set-of-Mark annotations and changed-text summaries for text-only models:

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools "vm_inspect,console_connect,console_screenshot,console_disconnect" --text-only-vision
```

### State Directory and Language

Durable request receipts, protocol task records, and default HTTP ISO sandbox files are stored under `%LOCALAPPDATA%\ExHyperV\Mcp` by default. Set `EXHYPERV_MCP_STATE_DIRECTORY` to use a custom local directory.

Tool descriptions, prompts, resources, and error messages follow `--lang auto|en|zh-CN` (or `EXHYPERV_MCP_LANG`).

## Usage (stdio)

Extract the release zip to a local directory, then add the server to your MCP client configuration:

```json
{
  "mcpServers": {
    "exhyperv": {
      "command": "C:\\Path\\To\\ExHyperV.Mcp\\ExHyperV.Mcp.exe",
      "args": [
        "--access", "read",
        "--lang",
        "en"
      ]
    }
  }
}
```

Use `--tools` with comma-separated names. Explicit groups or names select from full by default. An explicit profile, groups and names intersect. Unavailable names fail at startup. Durable writes retain receipt lookup and asynchronous calls retain status and cleanup tools. Verify custom selections against the client's tool list. To expose only Core queries and their lifecycle tools use `--access read --loading all --tools core_api_list,core_api_describe,core_api_query`. Search for “VM memory”, inspect the invocation tool and required arguments. An accepted operation is pending. Check core_operation_status for its final result.

Before writing, use `vm_inspect` or an authorized `vm_query` to verify the unique target, current state and values. Explain the impact and stop on approval denial. Automatic receipts support inspection. Only a stable client requestKey enables deduplication. After disconnection inspect server_requests by key or recent entries and read back state. Console checkpoint creation and rollback have receipts. Routine keystrokes and mouse input do not.

## Streamable HTTP

The standalone server ignores adjacent `appsettings.json` and `appsettings.*.json` files. If your deployment relied on them, migrate those settings to command-line options and environment variables before upgrading. For direct HTTPS, set the certificate path and password through `ASPNETCORE_Kestrel__Certificates__Default__Path` and `ASPNETCORE_Kestrel__Certificates__Default__Password`.

Start the server manually in an Administrator PowerShell window. The MCP endpoint is mounted at `/mcp`:

```powershell
.\ExHyperV.Mcp.exe --access read --transport http --url http://127.0.0.1:5188
```

Listening on a non-loopback address requires setting `EXHYPERV_MCP_TOKEN` (32 to 512 characters) for Bearer authentication:

```powershell
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --access read --transport http --url http://0.0.0.0:5188
```

Choose Streamable HTTP in the client. On the same machine, enter `http://127.0.0.1:5188/mcp`. From another machine, use the Windows host’s reachable HTTPS URL ending in `/mcp` via a TLS reverse proxy and configure Bearer authentication with the same token. Verify with the server_info prompt above. Press `Ctrl+C` to stop the server.

## Prompts and Resources

The client lists only prompts whose required tools are enabled. An unrestricted management connection can offer all four prompts.

- `computer_use_workflow`
- `safe_system_change`
- `serial_troubleshoot`
- `gpu_pv_setup`

Connections with both `core_api_list` and `core_api_describe` can also read these resources.

- `exhyperv://core/api`: embedded `ExHyperV.Core` API usage guide, field descriptions, and examples
- `exhyperv://core/coverage`: `ExHyperV.Core` version, public type and member counts, and transport signature coverage

<!-- source-only -->
## Build and Test

Building from source requires Visual Studio 2026 MSBuild and the .NET 11 SDK on Windows:

```powershell
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-x64
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-arm64
```

Run tests from the repository root:

```powershell
.\src\ExHyperV.Mcp.Tests\Test-Mcp.ps1 -Runtime win-x64
```

<!-- /source-only -->
## Diagnostic commands

`--version` (`-v`, `-V`) prints version and CPU architecture, `--help` (`-h`) prints CLI usage, `--api-catalog` exports the `ExHyperV.Core` catalog JSON, `--contract-fingerprint` prints the current Core API contract SHA-256 fingerprint, and `--verify-contracts` checks that fingerprint against the reviewed baseline.

## Recover a disconnected request

For a new checkpoint, use `checkpointName` for the label. After inspection choose one tool. Use `vm_create_checkpoint` with the exact VM `name` or `vm_checkpoint_create` with `vmId`. The ID-based tool still accepts the old label field `name` on its own. Never send both label fields. If `writeApplied=true` and `verified=false`, check the returned `checkpointId` before continuing. Do not repeat the creation.

After a disconnected mutation, call `server_requests` with `{"lookupKey":"<original requestKey>"}`. A completed receipt records the outcome. For a running, accepted or unverified operation, inspect the VM state before deciding whether another operation is needed.

If the original process exits with unfinished work, the receipt reports `RequiresVerification`. An unreadable receipt for the requested key returns `OutcomeUnknown`. In either case, check the target before taking further action. An empty list alone cannot prove that a write never happened.

## License

This module is licensed under the [MIT License](LICENSE).
