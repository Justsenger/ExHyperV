# ExHyperV.Mcp

[English](README.md) | [简体中文](README_zh.md)

`ExHyperV.Mcp` is an MCP server for Windows Hyper-V. It gives AI agents isolated virtual machines with native desktop control, serial console, audio I/O, checkpoint rollback, and GPU-PV management so autonomous workflows run in dedicated VMs instead of touching your host OS.

## Capabilities

- **VM Desktop Control**: Native RDP Basic/Enhanced console with Set-of-Mark annotations (text and unlabeled icons), direct OCR text click (`console_click_text`), 1:1 image-space coordinate alignment, cursor shape awareness, changed-region crops, and multi-step batching (`console_batch`).
- **Checkpoint Rollback**: Bind a baseline checkpoint on `console_connect`, then restore and reconnect on the same `sessionId` with `console_rollback` whenever a guest change goes wrong.
- **Audio, Serial, and Offline Transfer**: Record or inject guest audio in Enhanced Session, control headless Linux / UEFI / EMS via `console_serial_*`, mount host files on the fly as a temporary ISO (`vm_iso_mount_files`), and exchange key-value pairs via Hyper-V KVP.
- **Full Hyper-V & Core API**: Manage host resources, VMs, checkpoints, and GPU-PV deployments, or invoke the full `ExHyperV.Core` surface directly through `core_api_*`.

## Quick Start

### 1. Get the Binary

Download `ExHyperV.Mcp_V<version>_win-x64.zip` or `ExHyperV.Mcp_V<version>_win-arm64.zip` from [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest) (self-contained and code-signed) and extract the entire folder.

Or build from source on Windows with Visual Studio 2026 MSBuild and .NET 11 SDK:

```powershell
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-x64
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-arm64
```

Output is written to `.cache/mcp/<runtime>/ExHyperV.Mcp.exe`. Management operations inherit the Windows privileges of the server process, so run your MCP client (or the HTTP server) as Administrator for full Hyper-V access.

### 2. Configure `stdio`

Add ExHyperV to your MCP client config (for example `~/.gemini/config/mcp_config.json`):

```json
{
  "mcpServers": {
    "exhyperv": {
      "command": "C:\\Path\\To\\ExHyperV.Mcp\\ExHyperV.Mcp.exe",
      "args": ["--lang", "en"]
    }
  }
}
```

For smaller models or clients without lazy tool loading, add `"--profile", "lite"` to expose only 11 core tools with trimmed parameter schemas.

### 3. Streamable HTTP Mode

```powershell
# Localhost (no token required on loopback, MCP endpoint at /mcp)
.\ExHyperV.Mcp.exe --transport http --url http://127.0.0.1:5188

# LAN (requires 32 to 512 char Bearer token)
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --transport http --url http://0.0.0.0:5188 --allowed-iso-paths "D:\VmShare"
```

In non-loopback HTTP mode, temporary ISO delivery defaults to an isolated sandbox directory unless `--allowed-iso-paths` is specified.

## Profiles

| Profile | Scope |
| :--- | :--- |
| `full` (default) | All toolsets, including console, audio, serial, GPU-PV, and `ExHyperV.Core` reflection |
| `computer-use` | Full `console_*` suite plus VM power, checkpoints, temporary ISO mounting, and KVP |
| `lite` | 11 trimmed tools for small models (`vm_query`, `vm_power`, `console_connect`, `console_screenshot`, `console_mouse`, `console_click_text`, `console_key`, `console_type`, `console_wait`, `console_rollback`, `console_disconnect`) |
| `vm-ops` | Host, VM, GPU-PV, and Core API management without `console_*` |

## CLI Options

| Option | Description |
| :--- | :--- |
| `--transport stdio\|http` | Transport mode (default `stdio`) |
| `--url <url>` | Listen address in `http` mode (default `http://127.0.0.1:5188`, endpoint `/mcp`) |
| `--profile <name>` | Tool preset: `full`, `computer-use`, `lite`, or `vm-ops` |
| `--toolsets <list>` | Comma-separated groups: `core`, `host`, `vm`, `devices`, `console`, `utilities` |
| `--read-only` | Allow read-only inspection and resource cleanup only |
| `--lang auto\|en\|zh-CN\|zh-TW` | Schema and prompt language (or set `EXHYPERV_MCP_LANG`) |
| `--allowed-iso-paths <dirs>` | Restrict host paths readable by `vm_iso_mount_files` (or set `EXHYPERV_MCP_ISO_ROOTS`) |
| `--api-catalog` / `--verify-contracts` | Export `ExHyperV.Core` catalog JSON or verify the reviewed contract fingerprint |

## Built-in Prompts & Testing

Built-in MCP prompts available on demand: `computer_use_workflow`, `safe_system_change`, `serial_troubleshoot`, and `gpu_pv_setup`.

Run automated tests from the repository root:

```powershell
.\src\ExHyperV.Mcp.Tests\Test-Mcp.ps1 -Runtime win-x64
```

## License

[MIT](LICENSE)
