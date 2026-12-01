# ExHyperV MCP Server

[English](README.md) | [简体中文](README_zh.md)

Windows MCP server for local Hyper-V management and virtual machine console automation, backed by in-process `ExHyperV.Core`.

Prebuilt binaries are published in [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest) (`ExHyperV.Mcp_V<version>_win-x64.zip` and `win-arm64.zip`).

## Features

- Query and manage host resources, VMs, CPU, memory, network switches, storage, and checkpoints
- Control VM desktops over native RDP Basic/Enhanced sessions (screenshots, Set-of-Mark annotations, OCR click, keyboard/mouse, clipboard, and batch steps)
- Bind a baseline checkpoint on connect and roll back with automatic reconnect (`console_rollback`)
- Capture and send guest audio in Enhanced Session (`console_audio_capture`, `console_audio_send`)
- Connect to headless Linux, UEFI, or Windows EMS via serial console (`console_serial_*`)
- Package host files into a temporary ISO and mount them into a VM (`vm_iso_mount_files`), or exchange key-value pairs via Hyper-V KVP
- Configure and deploy GPU-PV partitions (`gpu_deployment_*`)
- Inspect and call `ExHyperV.Core` members directly (`core_api_*`)

## Profiles and Access Control

Management operations run under the Windows token of the `ExHyperV.Mcp.exe` process. Run your MCP client (or the standalone HTTP server) as Administrator for full Hyper-V access.

### Profiles

Use `--profile` to limit which tools are exposed:

```powershell
.\ExHyperV.Mcp.exe --profile lite
```

- `full` (default): registers all toolsets
- `computer-use`: registers `console_*`, VM power, checkpoints, temporary ISO mounting, and KVP
- `lite`: registers 11 tools with trimmed parameters (`vm_query`, `vm_power`, `console_connect`, `console_screenshot`, `console_mouse`, `console_click_text`, `console_key`, `console_type`, `console_wait`, `console_rollback`, `console_disconnect`)
- `vm-ops`: registers all toolsets except `console`

Tool groups can also be filtered directly with `--toolsets core,host,vm,devices,console,utilities`.

### Read-only Mode

Pass `--read-only` to register only read-only inspection and resource cleanup tools:

```powershell
.\ExHyperV.Mcp.exe --read-only
```

### ISO Directory Restriction

Pass `--allowed-iso-paths` (or set `EXHYPERV_MCP_ISO_ROOTS`) to restrict which host directories `vm_iso_mount_files` may read:

```powershell
.\ExHyperV.Mcp.exe --allowed-iso-paths "D:\VmShare,E:\Drivers"
```

When listening on a non-loopback HTTP address without `--allowed-iso-paths`, ISO delivery defaults to a dedicated sandbox directory.

### Language

Tool descriptions, prompts, and error messages follow `--lang auto|en|zh-CN|zh-TW` (or `EXHYPERV_MCP_LANG`).

## Usage (stdio)

Extract the release zip to a local directory, then add the server to your MCP client configuration:

```json
{
  "mcpServers": {
    "exhyperv": {
      "command": "C:\\Path\\To\\ExHyperV.Mcp\\ExHyperV.Mcp.exe",
      "args": [
        "--lang",
        "en"
      ]
    }
  }
}
```

For clients without lazy tool loading or smaller models, pass `"--profile", "lite"` in `args`.

## Streamable HTTP

Start the server manually in an Administrator PowerShell window. The MCP endpoint is mounted at `/mcp`:

```powershell
.\ExHyperV.Mcp.exe --transport http --url http://127.0.0.1:5188
```

Listening on a non-loopback address requires setting `EXHYPERV_MCP_TOKEN` (32 to 512 characters) for Bearer authentication:

```powershell
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --transport http --url http://0.0.0.0:5188 --allowed-iso-paths "D:\VmShare"
```

Press `Ctrl+C` to stop the HTTP server.

## Prompts

The server exposes four MCP prompts:

- `computer_use_workflow`
- `safe_system_change`
- `serial_troubleshoot`
- `gpu_pv_setup`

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

Utility flags: `--api-catalog` exports the `ExHyperV.Core` catalog JSON, and `--verify-contracts` checks the API contract fingerprint.

## License

This module is licensed under the [MIT License](LICENSE).
