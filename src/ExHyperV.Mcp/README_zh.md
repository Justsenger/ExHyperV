# ExHyperV MCP Server

[English](README.md) | [简体中文](README_zh.md)

基于进程内 `ExHyperV.Core` 实现的 Windows Hyper-V MCP 服务，用于本地虚拟化管理与虚拟机控制台操作。

**下载 Windows 独立版**　[ExHyperV.Mcp 发布页（x64 / ARM64）](https://github.com/Justsenger/ExHyperV/releases)。无需桌面应用。本文对应当前源码，旧包支持的选项以包内说明和 `--help` 为准。

## 第一次使用

1. 将 ZIP 解压到 Windows 宿主机上的固定目录。无需安装 ExHyperV 桌面应用。无需双击 EXE，客户端会自动启动它。
2. 在解压目录打开 PowerShell，运行下面两行。第一行检查 Hyper-V 和当前权限，第二行生成只读连接配置。

```powershell
.\ExHyperV.Mcp.exe --doctor
.\ExHyperV.Mcp.exe --print-config
```

3. 只将第二行输出的 `exhyperv` 条目合并进客户端的 `mcpServers`，保留已有服务。也可以按下方说明用设置界面或命令行添加，任选一种方式即可。

连接后先让 Agent 列出虚拟机。想让它执行修改，请看[管理权限](#管理权限)。

## 本机接入

将 MCP 压缩包解压到 Windows 宿主机上的固定目录。任何支持本地 MCP 进程（stdio）的客户端都可以按下面三个值添加服务。客户端会自动启动程序。

| 设置 | 填写内容 |
|---|---|
| 名称 | `exhyperv` |
| 命令 | 解压后的 `ExHyperV.Mcp.exe` 的绝对路径，可在解压目录运行 `(Resolve-Path .\ExHyperV.Mcp.exe).Path` 获取 |
| 参数 | `--access`, `read`, `--lang`, `zh-CN` |

**命令行示例。** 在解压目录打开 PowerShell，执行自己客户端对应的一行。

```powershell
# Codex CLI
codex mcp add exhyperv -- (Resolve-Path .\ExHyperV.Mcp.exe).Path --lang zh-CN --access read
# Claude Code（当前用户的所有项目，只读）
claude mcp add --scope user exhyperv -- (Resolve-Path .\ExHyperV.Mcp.exe).Path --lang zh-CN --access read
```

只想让 Claude Code 在一个项目里使用？跳过上面的用户级命令。在目标项目目录运行下面这行，换成实际的绝对路径。省略作用域也会绑定当前项目，在解压目录执行会让其他项目找不到服务。

```powershell
claude mcp add --scope local exhyperv -- "C:\Tools\ExHyperV\ExHyperV.Mcp.exe" --lang zh-CN --access read
```

在要使用的项目运行 `claude mcp get exhyperv`。若显示文件夹尚未受信任，先在该项目打开 Claude Code 并自行核对信任提示。若提示找不到服务，请确认作用域和项目目录。

**配置文件示例。** Claude Desktop 使用 `%APPDATA%\Claude\claude_desktop_config.json`，Cursor 可使用项目下的 `.cursor/mcp.json`。两者都可使用下方的 [JSON 示例](#stdio-接入)。其他客户端使用自己的 MCP 设置界面或配置格式填写上表。

**验证。** 重新打开客户端，等 MCP 状态显示已连接后再发送「请用 exhyperv 的 server_info 告诉我服务版本，再检查宿主机的 Hyper-V 状态」。能返回版本说明连接成功；宿主机检查结果会告诉你 Hyper-V 是否就绪。如果第一条消息发出时服务还在连接中（pending），连接完成后再做一次只读验证。

更新时退出客户端，将新包解压到原目录，重启后重复验证。移除时从客户端 MCP 设置删除 `exhyperv`；命令行可用 `codex mcp remove exhyperv` 或 `claude mcp remove --scope user exhyperv`（项目级请在对应目录使用 `--scope local`）。若客户端运行在另一台机器，见下方 Streamable HTTP。


## 功能

- 查询与管理宿主机资源、虚拟机、CPU、内存、虚拟交换机、存储与检查点
- 通过原生 RDP 基础与增强会话控制虚拟机桌面（截图、Set-of-Mark 标注、OCR 点击、键鼠、剪贴板与多步批处理）
- 连接控制台时绑定基准检查点，出错后通过 `console_rollback` 回滚并保持会话重连
- 在增强会话下录制与发送虚拟机音频（`console_audio_capture`、`console_audio_send`）
- 通过 `console_serial_*` 连接无头 Linux、UEFI 或 Windows EMS 串口控制台
- 将宿主机文件打包为临时 ISO 挂载、查询活动投递并弹出清理（`vm_iso_mount_files`、`vm_iso_list`、`vm_iso_eject_files`），或通过 Hyper-V KVP 交换键值
- 配置并部署 GPU-PV 分区（`gpu_deployment_*`）
- 直接查询并调用底层 `ExHyperV.Core` 接口（`core_api_*`）

## 管理权限

只读连接使用 `--access read`。如需修改，先将示例中的 Lab 换成实际虚拟机名称或 GUID，生成新配置，替换原条目后重新连接。虚拟机白名单不能代替宿主机权限控制。

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --vm-allowlist "Lab"
```

默认只读连接可直接调用 vm_inspect 列出虚拟机，用 vm_query 批量查询，用 vm_memory_get 和 vm_processor_get 查看配置，用 vm_checkpoint_list 列出检查点，用 host_system_info 查询宿主机。其他任务用 capability_search 搜索，例如 {"query":"查看虚拟机的内存配置"}。按返回的 via 和 layout 调用。direct 直接调用工具，nested 将 tool 和 arguments 传给指定入口。取消操作或释放资源用 capability_cleanup。缺少参数定义时再查完整工具名。没有匹配时自动查找底层方法，也可用 group=api 搜索底层接口。

仅需特定操作时，运行 `.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools vm_set_memory --vm-allowlist 测试机`。客户端只会看到改内存、查询虚拟机和查询收据三个工具，可逐项授权。按需替换名称。按需加载且未指定工具清单的管理连接通过 `capability_execute` 共享写入口，审批时请核对内部 tool、目标和参数，避免整体自动批准。

如果希望保留全部查询能力，同时只允许改内存，可用 `--access manage --tools "@read,vm_set_memory"`。查询仍按需发现，写入按工具名分别审批，不注册共享执行入口。

审批前请核对目标和具体改动。如果客户端截断参数，先取消。搜索结果中的 layout 指明传参方式。direct 直接传原参数，nested 传 tool 和 arguments，flat 将参数与 tool 并列，例如 `{"tool":"vm_set_memory","name":"Lab","startupMiB":768}`。如果工具支持 requestKey，flat 调用可改用 `writeKey`，让按字母排序的审批框优先显示目标、操作和改动。两个键只能传一个，重试时复用原值。旧的嵌套写法仍可用，不能混用两种格式。

管理操作使用 `ExHyperV.Mcp.exe` 进程的 Windows 权限。需要完整控制 Hyper-V 时，请以管理员身份运行 MCP 客户端或独立 HTTP 服务。

### 客户端要求审批时

例如，Codex CLI 用户可在终端运行 `codex -a on-request -c approvals_reviewer=user`，在交互会话中处理审批。

客户端可能在发送写操作前请求确认，例如创建检查点。请在客户端的审批提示中核对目标虚拟机和操作，再决定是否允许。

- Claude Code 的非交互模式（`-p`）可能直接拒绝需要审批的调用。人工确认请使用交互会话。自行集成时，在宿主程序中处理 `can_use_tool` 请求，核对工具名、目标和修改值后再答复。
- 如果 Codex 返回 `MCP tool call cancelled: interactive approval is unavailable in exec mode`，这次调用已在客户端取消。打开交互式 Codex 会话，重新发起同一操作并处理确认提示。完成后用 `vm_checkpoint_list` 核对创建结果。
- 如果请求发出后连接中断，先查询收据或目标虚拟机的实际状态，再决定是否重试。参见[断线后查询请求](#断线后查询请求)。

### 工具范围

三个参数可以自由组合。默认配置为 `--profile full --access read --loading auto`。先选功能范围，再按权限筛选，最后决定客户端如何加载工具。

| 参数 | 适用任务 |
|---|---|
| `--profile full` | 全部工具，包括虚拟机管理、桌面操控和 Core 接口 |
| `--profile computer-use` | 操作桌面、键鼠、截图、串口，也能查虚拟机、控制电源、管理检查点、投递 ISO 和交换键值数据 |
| `--profile vm-manage` | 创建和配置虚拟机、管理设备、查询镜像、调用 Core 接口，不含控制台操控 |

桌面操作需要先找到虚拟机，有时还需要开机或恢复检查点，因此两种专项预设共享这些工具。

- `--access read` 只读，`manage` 允许修改。单独选择预设或筛选工具不会开启写入。
- `--loading auto` 按需发现，`all` 直接列出当前范围和权限允许的全部工具。点名授权的写操作在两种方式下都单独展示。

例如，`--profile computer-use --access manage` 按需加载桌面操作，`--profile vm-manage --loading all` 直接列出虚拟机管理的只读工具。旧参数 `--read-only` 已移除，请改用 `--access read`。

### 虚拟机白名单

使用 `--vm-allowlist`（或设置环境变量 `EXHYPERV_MCP_VM_ALLOWLIST`）按 GUID 或不区分大小写的名称通配符限制可访问的虚拟机范围（最多 256 条逗号分隔规则）：

```powershell
.\ExHyperV.Mcp.exe --print-config --access read --vm-allowlist "Win11-Lab*,01234567-89ab-cdef-0123-456789abcdef"
```

启用 `--vm-allowlist` 后，底层 Core 反射会拦截 `vm`、`devices`、`console`、`utilities` 工具组以及非只读或跨虚拟机的 `host`/`core` 反射接口，确保所有操作留在白名单范围内。

### Windows 来宾与差分盘

使用 `--access manage --loading all` 时，`full`、`vm-manage`、`computer-use` 分别列出 119、93、41 个工具。新增的 16 个工具都属于 `guest` 组，`computer-use` 不包含它们。下面的配置仅用于隔离测试机，请按实际情况替换目录与名称。

```powershell
.\ExHyperV.Mcp.exe --access manage --loading all --toolsets guest,vm --vm-write-allowlist "LabRun-*" --allowed-vhd-paths "D:\Lab\Disks" --allowed-iso-paths "D:\Lab\Share"
```

`--vm-write-allowlist`（`EXHYPERV_MCP_VM_WRITE_ALLOWLIST`）只限制写入。与 `--vm-allowlist` 同时配置时，写入目标须满足两份名单。所有 `console_*` 操作，包括截图、剪贴板和音频，都按写入检查。开启写入名单后，Core 反射只允许能核对单个虚拟机 GUID 的电源、内存和处理器修改。

| 工具 | 范围与使用方式 |
| --- | --- |
| `guest_credential_set`、`guest_credential_list`、`guest_credential_remove` | 通过可信客户端本地配置，默认名 `admin`。当前 Windows 用户用 DPAPI 加密保存，列表只返回名称。凭据不可用时返回 `CredentialUnavailable`。 |
| `vm_guest_exec` | 通过 PowerShell Direct 向 Windows 来宾传 `script` 或 `command` 与 `args`。默认 `service`，`interactive` 需要凭据用户已有唯一桌面会话，以最高权限运行交互计划任务。两个输出流各限 1 MiB。 |
| `vm_guest_file_push`、`vm_guest_file_pull` | 宿主路径限于 `--allowed-iso-paths`，默认使用状态目录下的 `file-share`。目录需 `recursive=true`，覆盖需 `overwrite=true`。每次最多 4 GiB、10,000 项，逐文件核对两端 SHA-256。 |
| `vm_guest_status`、`vm_wait` | 查看电源、心跳、系统版本、IP、合并进度与来宾状态。等待条件为 `off`、`running`、`heartbeat`、`exec-ready`、`desktop-ready`、`merge-done`。超时保留最后状态。`vm_power` 的 `Stop` 超时不强制断电。 |
| `vhd_create_differencing`、`vhd_inspect`、`vhd_delete` | 创建时只读引用父盘。将全部差分盘放在 `--allowed-vhd-paths`（`EXHYPERV_MCP_VHD_ROOTS`）配置的专用目录中。删除须匹配创建收据和文件身份，并通过父链、注册引用与目录内子盘检查。不要在目录外另建依赖盘。 |
| `vm_disk_attach`、`vm_disk_detach` | 指定 SCSI 位置与文件路径或已脱机且可直通的物理盘编号。嵌套时在第一层用来宾命令完成第二层挂接。 |
| `console_record` | 指定现有 `sessionId` 或用 `vmId` 和 `backend` 临时连接。JSONL 逐帧记录序号、宿主高精度计数器时间和尺寸，结果含实际后端。`imageEvery` 默认 30，1 保存全部 PNG，0 仅写元数据。 |
| `vhd_mount_offline`、`vhd_enable_features` | 前者只读检查分区，后者只对有创建收据且未被引用的差分盘离线启用功能。结束自动卸载，检查 `cleanup` 确认结果。 |

命令与文件工具支持 `viaVmId` 和 `viaCredentialRef`。两层都要获得写权限，第二层请在名单中显式列出 GUID。来宾会话最多并发 16 个。`vm_processor_set` 的 `exposeVirtualizationExtensions` 可开启嵌套虚拟化，`vm_network_adapters` 用 `adapterId` 和 `macSpoofingAllowed` 修改 MAC 欺骗设置。

写入重试请复用 `requestKey`。收据仅记录脚本 SHA-256。长任务通过 `core_operation_status` 查询、`core_operation_cancel` 取消、`core_operation_release` 释放。`background=false` 可同步等待。Linux 与 WinPE 沿用串口和 ISO。

### ISO 目录限制

使用 `--allowed-iso-paths`（或设置环境变量 `EXHYPERV_MCP_ISO_ROOTS`）限制 `vm_iso_mount_files` 允许读取的宿主机目录：

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools "vm_inspect,vm_iso_list,vm_iso_mount_files,vm_iso_eject_files" --allowed-iso-paths "D:\VmShare,E:\Drivers"
```

在非回环 HTTP 地址监听且未显式指定该参数时，临时 ISO 读取默认限制在独立沙盒目录内。

### 纯文本视觉模式

加上 `--text-only-vision`（或设置环境变量 `EXHYPERV_MCP_TEXT_ONLY=1`）后，控制台工具省略二进制截图像素，改为输出结构化 Set-of-Mark 编号标注与变化文本摘要，便于纯文本模型操作：

```powershell
.\ExHyperV.Mcp.exe --print-config --access manage --loading all --tools "vm_inspect,console_connect,console_screenshot,console_disconnect" --text-only-vision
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
        "--access", "read",
        "--lang",
        "zh-CN"
      ]
    }
  }
}
```

`--tools` 按名称精确选择，逗号分隔。单独指定工具组或工具名称时从完整集合筛选，同时指定模式、工具组和名称时取交集。不可用的名称会报错。服务为持久写入保留收据查询，为异步调用保留状态与释放工具。自选配置按客户端工具列表验证。可用 `--access read --loading all --tools core_api_list,core_api_describe,core_api_query` 单独接入底层只读方法。搜索时先试「虚拟机 内存」，检查返回的可用入口和必填参数。异步请求的 accepted 仅代表受理，须用 core_operation_status 核对最终结果。

写入前用 `vm_inspect` 或已授权的 `vm_query` 核实唯一目标、状态和当前值，向用户说明影响，拒绝审批后停止。自动收据便于追查，但只有客户端预先提供稳定的 requestKey 才能按键去重。断线后先用 server_requests 查原键或近期记录，再读回目标状态。控制台绑定检查点与回滚也有收据，普通键鼠输入没有。

## Streamable HTTP

独立程序不会自动读取同目录下的 `appsettings.json` 或 `appsettings.*.json`。升级前如依赖这些文件，请改用启动参数和环境变量。直接使用 HTTPS 时，可通过 `ASPNETCORE_Kestrel__Certificates__Default__Path` 和 `ASPNETCORE_Kestrel__Certificates__Default__Password` 提供证书路径和密码。

在管理员 PowerShell 中手动启动服务，MCP 端点固定在 `/mcp`：

```powershell
.\ExHyperV.Mcp.exe --access read --transport http --url http://127.0.0.1:5188
```

监听非回环地址前，必须先通过 `EXHYPERV_MCP_TOKEN` 设置 32 至 512 位 Bearer 令牌：

```powershell
$env:EXHYPERV_MCP_TOKEN = "replace-with-a-random-token-at-least-32-chars"
.\ExHyperV.Mcp.exe --access read --transport http --url http://0.0.0.0:5188
```

在客户端选择 Streamable HTTP。本机连接填写 `http://127.0.0.1:5188/mcp`。跨机器连接填写 Windows 宿主机可达的 HTTPS 地址及 `/mcp` 路径（通过 TLS 反向代理提供），在客户端的 Bearer 认证设置中使用宿主机配置的同一令牌。连接后用上面的 `server_info` 提问验证。按 `Ctrl+C` 停止服务。

## 内置 Prompts 与 Resources

只展示当前连接有权使用全部关联工具的流程提示。完整管理连接可提供以下四项。

- `computer_use_workflow`
- `safe_system_change`
- `serial_troubleshoot`
- `gpu_pv_setup`

同时启用 `core_api_list` 和 `core_api_describe` 时，客户端还可以读取以下资源。

- `exhyperv://core/api`：内嵌的 `ExHyperV.Core` API 使用手册、字段说明与示例
- `exhyperv://core/coverage`：`ExHyperV.Core` 版本、公开类型与成员数量及传输签名覆盖列表

<!-- source-only -->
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

<!-- /source-only -->
## 诊断命令

`--version`（`-v`、`-V`）查看版本与 CPU 架构，`--help`（`-h`）查看启动帮助，`--api-catalog` 导出当前 `ExHyperV.Core` API 目录 JSON，`--contract-fingerprint` 输出当前 Core 契约 SHA-256 指纹，`--verify-contracts` 核对契约指纹基线。

## 断线后查询请求

创建检查点时，检查点名统一填 `checkpointName`。查询后只选一个入口。按虚拟机原名使用 `vm_create_checkpoint`，机名填 `name`。按 ID 使用 `vm_checkpoint_create`，虚拟机 ID 填 `vmId`。按 ID 的旧客户端仍可单独用 `name` 传检查点名，新旧字段不能同时传。若 `writeApplied=true` 且 `verified=false`，请用返回的 `checkpointId` 核对，切勿重复创建。

写操作断线后，可用原来的 requestKey 调用 `server_requests`，参数为 `{"lookupKey":"原请求键"}`。收据会显示已记录的结果。若仍在运行、已受理或需要核实，先核对虚拟机的实际状态。

原进程退出时还有未完成的操作，查询收据会返回 `RequiresVerification`。按键查询时收据损坏会返回 `OutcomeUnknown`。两种情况都应先核实目标现状，切勿直接重发。仅凭空列表无法证明操作没有执行。

## 许可证

本模块采用 [MIT 许可证](LICENSE)。
