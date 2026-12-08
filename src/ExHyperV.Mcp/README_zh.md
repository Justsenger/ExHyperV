# ExHyperV MCP Server

[English](README.md) | [简体中文](README_zh.md)

基于进程内 `ExHyperV.Core` 实现的 Windows Hyper-V MCP 服务，用于本地虚拟化管理与虚拟机控制台操作。

预编译包发布于 [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest)（`ExHyperV.Mcp_V<版本>_win-x64.zip` 与 `win-arm64.zip`）。请选择与本机 Windows 架构一致的版本（可运行 `ExHyperV.Mcp.exe --version` 核对版本与架构）。

## 功能

- 查询与管理宿主机资源、虚拟机、CPU、内存、虚拟交换机、存储与检查点
- 通过原生 RDP 基础与增强会话控制虚拟机桌面（截图、Set-of-Mark 标注、OCR 点击、键鼠、剪贴板与多步批处理）
- 连接控制台时绑定基准检查点，出错后通过 `console_rollback` 回滚并保持会话重连
- 在增强会话下录制与发送虚拟机音频（`console_audio_capture`、`console_audio_send`）
- 通过 `console_serial_*` 连接无头 Linux、UEFI 或 Windows EMS 串口控制台
- 将宿主机文件打包为临时 ISO 挂载、查询活动投递并弹出清理（`vm_iso_mount_files`、`vm_iso_list`、`vm_iso_eject_files`），或通过 Hyper-V KVP 交换键值
- 配置并部署 GPU-PV 分区（`gpu_deployment_*`）
- 直接查询并调用底层 `ExHyperV.Core` 接口（`core_api_*`）

## 模式与访问控制

管理操作使用 `ExHyperV.Mcp.exe` 进程的 Windows 权限。需要完整控制 Hyper-V 时，请以管理员身份运行 MCP 客户端或独立 HTTP 服务。

### 预设模式

使用 `--profile` 限制暴露的工具范围：

```powershell
.\ExHyperV.Mcp.exe --profile lite
```

- `full`（默认）：注册全部工具组共 97 个工具
- `computer-use`：注册 `console_*`、`server_info`、`host_hyperv_status`、`vm_query`、`vm_query_fields`、`vm_power`、检查点（`vm_checkpoint_*`）、临时 ISO 投递（`vm_iso_mount_files`、`vm_iso_list`、`vm_iso_eject_files`）与 KVP（`vm_kvp_*`）
- `lite`：仅注册 11 个精简参数的核心工具（`vm_query`、`vm_power`、`console_connect`、`console_screenshot`、`console_mouse`、`console_click_text`、`console_key`、`console_type`、`console_wait`、`console_rollback`、`console_disconnect`）
- `vm-ops`：注册除 `console` 外的全部工具组（72 个工具）

也可以使用 `--toolsets core,host,vm,devices,console,utilities` 按工具组筛选。`core` 反射工具组（`core_api_*`、`core_operation_*`、`core_object_*`、`core_event_*`、`core_binary_*`、`core_image_read`）按需显式启用，选择其他工具组时不再强制捆绑通用反射写入口。

### 只读模式

加上 `--read-only` 后，服务只注册只读查询与资源清理工具：

```powershell
.\ExHyperV.Mcp.exe --read-only
```

### 虚拟机白名单

使用 `--vm-allowlist`（或设置环境变量 `EXHYPERV_MCP_VM_ALLOWLIST`）按 GUID 或不区分大小写的名称通配符限制可访问的虚拟机范围（最多 256 条逗号分隔规则）：

```powershell
.\ExHyperV.Mcp.exe --vm-allowlist "Win11-Lab*,01234567-89ab-cdef-0123-456789abcdef"
```

启用 `--vm-allowlist` 后，底层 Core 反射会拦截 `vm`、`devices`、`console`、`utilities` 工具组以及非只读或跨虚拟机的 `host`/`core` 反射接口，确保所有操作留在白名单范围内。

### ISO 目录限制

使用 `--allowed-iso-paths`（或设置环境变量 `EXHYPERV_MCP_ISO_ROOTS`）限制 `vm_iso_mount_files` 允许读取的宿主机目录：

```powershell
.\ExHyperV.Mcp.exe --allowed-iso-paths "D:\VmShare,E:\Drivers"
```

在非回环 HTTP 地址监听且未显式指定该参数时，临时 ISO 读取默认限制在独立沙盒目录内。

### 纯文本视觉模式

加上 `--text-only-vision`（或设置环境变量 `EXHYPERV_MCP_TEXT_ONLY=1`）后，控制台工具省略二进制截图像素，改为输出结构化 Set-of-Mark 编号标注与变化文本摘要，便于纯文本模型操作：

```powershell
.\ExHyperV.Mcp.exe --text-only-vision
```

### 状态目录与语言

持久化请求回执、协议任务记录与非回环 HTTP 默认 ISO 沙盒目录位于 `%LOCALAPPDATA%\ExHyperV\Mcp`，可通过环境变量 `EXHYPERV_MCP_STATE_DIRECTORY` 指定其他本地目录。

通过 `--lang auto|zh-CN|en`（或环境变量 `EXHYPERV_MCP_LANG`）指定工具描述、提示词、资源与错误信息语言。

## stdio 接入

将 Release 压缩包完整解压到本地目录，然后在 MCP 客户端配置中加入：

```json
{
  "mcpServers": {
    "exhyperv": {
      "command": "C:\\Path\\To\\ExHyperV.Mcp\\ExHyperV.Mcp.exe",
      "args": [
        "--lang",
        "zh-CN"
      ]
    }
  }
}
```

如果客户端不支持工具按需加载，或使用轻量模型，可在 `args` 中追加 `"--profile", "lite"`。

## Streamable HTTP

在管理员 PowerShell 中手动启动服务，MCP 端点固定在 `/mcp`：

```powershell
.\ExHyperV.Mcp.exe --transport http --url http://127.0.0.1:5188
```

监听非回环地址前，必须先通过 `EXHYPERV_MCP_TOKEN` 设置 32 至 512 位 Bearer 令牌：

```powershell
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --transport http --url http://0.0.0.0:5188 --allowed-iso-paths "D:\VmShare"
```

按 `Ctrl+C` 停止服务。

## 内置 Prompts 与 Resources

服务提供四个按需加载的 MCP Prompt：

- `computer_use_workflow`
- `safe_system_change`
- `serial_troubleshoot`
- `gpu_pv_setup`

服务同时暴露两个内置 MCP Resource：

- `exhyperv://core/api`：内嵌的 `ExHyperV.Core` API 使用手册、字段说明与示例
- `exhyperv://core/coverage`：`ExHyperV.Core` 版本、公开类型与成员数量及传输签名覆盖列表

## 构建与测试

源码构建需要 Windows 上的 Visual Studio 2026 MSBuild 与 .NET 11 SDK：

```powershell
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-x64
.\src\ExHyperV.Mcp\Build.ps1 -Runtime win-arm64
```

在仓库根目录运行测试：

```powershell
.\src\ExHyperV.Mcp.Tests\Test-Mcp.ps1 -Runtime win-x64
```

附加参数：`--version`（`-v`、`-V`）查看版本与 CPU 架构，`--help`（`-h`）查看启动帮助，`--api-catalog` 导出当前 `ExHyperV.Core` API 目录 JSON，`--contract-fingerprint` 输出当前 Core 契约 SHA-256 指纹，`--verify-contracts` 核对契约指纹基线。

## 许可证

本模块采用 [MIT 许可证](LICENSE)。
