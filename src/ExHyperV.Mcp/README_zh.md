# ExHyperV.Mcp

[English](README.md) | [简体中文](README_zh.md)

`ExHyperV.Mcp` 是面向 Windows Hyper-V 的 MCP 服务，让 AI Agent 直接在隔离的虚拟机内操作桌面、串口、音频与硬件，无需触碰宿主机系统。配合检查点回滚、GPU-PV 分区与临时 ISO 文件挂载，它可以将本机 Hyper-V 作为标准沙盒工作站接入任意 MCP 客户端。

## 核心能力

- **虚拟机桌面操控**：原生接入 RDP 基础与增强会话，支持 Set-of-Mark 文字及无文字图标编号标注、OCR 按字直点（`console_click_text`）、1:1 截图像素坐标对齐、远端光标形态感知、局部变化裁剪以及单次多步批处理（`console_batch`）。
- **检查点回滚**：在 `console_connect` 时绑定基准检查点，改动失败后可通过 `console_rollback` 一键回滚并保持原 `sessionId` 自动重连。
- **音频、串口与离线文件**：支持增强会话音频录制与发送、面向无头 Linux / UEFI / EMS 的 `console_serial_*` 串口控制台、宿主机文件即时打包挂载为临时 ISO（`vm_iso_mount_files`），以及 Hyper-V KVP 键值交换。
- **完整虚拟化与底层 API**：覆盖宿主机、虚拟机、检查点与 GPU-PV 显卡分区部署，也可通过 `core_api_*` 直接调用底层 `ExHyperV.Core`。

## 快速开始

### 1. 获取程序

前往 [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest) 下载 `ExHyperV.Mcp_V<版本>_win-x64.zip` 或 `ExHyperV.Mcp_V<版本>_win-arm64.zip`（已签名且自包含运行时），将**整个目录**解压到本地。

也可以在安装有 Visual Studio 2026 MSBuild 与 .NET 11 SDK 的 Windows 上从源码构建：

```powershell
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-x64
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-arm64
```

产物位于 `.cache/mcp/<runtime>/ExHyperV.Mcp.exe`。管理操作继承服务器进程的 Windows 权限，完整控制 Hyper-V 需以管理员身份运行 MCP 客户端或独立 HTTP 服务。

### 2. 配置 `stdio` 接入

在 MCP 客户端配置文件（例如 `~/.gemini/config/mcp_config.json`）中添加：

```json
{
  "mcpServers": {
    "exhyperv": {
      "command": "C:\\Path\\To\\ExHyperV.Mcp\\ExHyperV.Mcp.exe",
      "args": ["--lang", "zh-CN"]
    }
  }
}
```

对于轻量模型或不支持工具按需加载的客户端，建议追加 `"--profile", "lite"`，仅开放 11 个精简参数的核心工具。

### 3. Streamable HTTP 模式

```powershell
# 仅本机回环监听（默认无需令牌，MCP 端点为 /mcp）
.\ExHyperV.Mcp.exe --transport http --url http://127.0.0.1:5188

# 局域网监听（需先配置 32 至 512 位 Bearer 令牌）
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --transport http --url http://0.0.0.0:5188 --allowed-iso-paths "D:\VmShare"
```

非回环 HTTP 模式下，临时 ISO 交付默认限制在独立沙盒目录内，除非显式传入 `--allowed-iso-paths`。

## 预设模式（`--profile`）

| 模式 | 开放范围 |
| :--- | :--- |
| `full`（默认） | 全部工具组，包含控制台、音频、串口、GPU-PV 与 `ExHyperV.Core` 底层反射 |
| `computer-use` | 全套 `console_*` 工具，搭配电源控制、检查点、临时 ISO 挂载与 KVP |
| `lite` | 面向小模型的 11 个精简工具（`vm_query`、`vm_power`、`console_connect`、`console_screenshot`、`console_mouse`、`console_click_text`、`console_key`、`console_type`、`console_wait`、`console_rollback`、`console_disconnect`） |
| `vm-ops` | 宿主机、虚拟机、GPU-PV 与 Core API 管理（不含 `console_*`） |

## 常用启动参数

| 参数 | 说明 |
| :--- | :--- |
| `--transport stdio\|http` | 传输方式，默认 `stdio` |
| `--url <url>` | `http` 模式监听地址，默认 `http://127.0.0.1:5188`（端点 `/mcp`） |
| `--profile <name>` | 工具裁剪预设：`full`、`computer-use`、`lite`、`vm-ops` |
| `--toolsets <list>` | 逗号分隔工具组：`core`、`host`、`vm`、`devices`、`console`、`utilities` |
| `--read-only` | 只读模式，仅放行查询与资源释放 |
| `--lang auto\|zh-CN\|zh-TW\|en` | 工具描述与提示语言（也可设置 `EXHYPERV_MCP_LANG`） |
| `--allowed-iso-paths <dirs>` | 限制 `vm_iso_mount_files` 可读取的宿主机目录（也可设置 `EXHYPERV_MCP_ISO_ROOTS`） |
| `--api-catalog` / `--verify-contracts` | 导出 `ExHyperV.Core` 目录 JSON 或校验契约指纹 |

## 内置 Prompts 与测试

内置 4 个按需加载的 MCP Prompt：`computer_use_workflow`、`safe_system_change`、`serial_troubleshoot`、`gpu_pv_setup`。

在仓库根目录运行测试：

```powershell
.\src\ExHyperV.Mcp.Tests\Test-Mcp.ps1 -Runtime win-x64
```

## 许可证

[MIT](LICENSE)
