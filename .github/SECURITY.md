# Security Policy

[English](#security-policy) | [简体中文](#安全策略security-policy)

Thank you for helping keep **ExHyperV** and its users safe. Because ExHyperV operates as a privileged virtualization management plane for Windows Hyper-V hosts and virtual machines, we treat cross-boundary security issues seriously and appreciate coordinated disclosure.

## 1. Supported Versions

Only the latest release published on [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest) and the active `main` branch (`2.0.x` series) receive security fixes.

| Version | Supported | Notes |
| --- | --- | --- |
| `2.0.x` (`main` / latest release) | Yes | Active WinUI 3, `Core`, `Server`, `Mcp`, and `WoW` architecture |
| `< 2.0` (`1.x` legacy WPF series) | No | End-of-life and no longer maintained |

## 2. Reporting a Vulnerability

> [!IMPORTANT]
> **Do NOT report suspected security vulnerabilities through public GitHub Issues, Pull Requests, Discussions, Telegram, or QQ groups.**

Please submit all vulnerability reports privately through **GitHub Private Vulnerability Reporting**:

- **Submit a private report**: [https://github.com/Justsenger/ExHyperV/security/advisories/new](https://github.com/Justsenger/ExHyperV/security/advisories/new)

To help us triage and reproduce quickly, please include:

1. **Affected module(s)** (`ExHyperV.Server`, `ExHyperV.WoW`, `ExHyperV.Mcp`, `ExHyperV.App`, or `ExHyperV.Core`) and the exact version or commit SHA.
2. **Configuration & startup flags** (for example `--url`, Server `--read-only` / MCP `--access read`, `--profile`, `--toolsets`, `--cors-origins`, `--allowed-iso-paths`, and reverse-proxy setup).
3. **Violated trust boundary** (referencing Section 3 below).
4. **Minimal Proof-of-Concept (PoC)** with deterministic reproduction steps and realistic impact analysis.

### Maintenance Scope & Coordinated Disclosure

- **No Guaranteed SLA**: ExHyperV is an independent open-source project maintained on a volunteer basis and distributed "AS IS" without warranty under its respective open-source licenses. There is no guaranteed response or remediation SLA, and reports are reviewed and prioritized at the maintainer's discretion based on available time and real-world security impact.
- **Coordinated Disclosure**: Please refrain from publicly disclosing vulnerability details or Proof-of-Concept code until a patched release is published or the report is explicitly closed (allowing at least a **90-day** coordination window). Confirmed vulnerabilities crossing a documented trust boundary will be published via GitHub Security Advisories (GHSA) with reporter credit unless anonymity is requested.

## 3. Threat Model & Trust Boundaries

ExHyperV is a **Hyper-V host and virtual machine control plane**. Managing Hyper-V WMI/HCS resources, CPU affinity groups, Packet Monitor, VMCX data stores, physical storage, GPU-PV partitions, and VM consoles inherently requires elevated Windows Administrator or `LocalSystem` privileges on the host.

Security assessments are evaluated strictly against the following trust boundaries:

| Boundary | Source -> Target | Security Expectation |
| --- | --- | --- |
| **B1: Pre-Auth Network** | Unauthenticated network client -> `ExHyperV.Server` or HTTP `ExHyperV.Mcp` | Must not bypass authentication, brute-force rate limits, or `Origin` / `Host` / `Sec-Fetch-Site` guards, and must not trigger pre-auth code execution or memory exhaustion. |
| **B2: Scoped Policy / Sandbox** | Constrained caller (Server `--read-only` / MCP `--access read`, `--profile`, `--toolsets`, `--allowed-iso-paths`) -> Host | Must not execute disabled toolsets, mutate state in read-only mode, read daemon secret environment variables (`EXHYPERV_SERVER_TOKEN`, `EXHYPERV_MCP_TOKEN`), or escape allowed ISO directories (including via symlinks or NTFS junctions). |
| **B3: Guest-to-Host / Operator** | Untrusted Guest VM -> Host service or `ExHyperV.WoW` browser UI | Guest-controlled inputs (KVP entries, ARP/IP metadata, UEFI NVRAM boot labels, imported `.vmcx` strings, serial output, RDP video/audio/clipboard frames) are untrusted and must never achieve host code execution, DOM XSS / token theft, arbitrary named-pipe pivoting, or host service crashes. |
| **B4: Browser Cross-Origin** | Third-party website -> Browser session or local/remote gateway | Arbitrary external origins must not invoke authenticated endpoints, hijack WebSocket streams, or spoof `postMessage` frames inside `ExHyperV.WoW`. |
| **B5: Authenticated Admin (Same Zone)** | Holder of `EXHYPERV_SERVER_TOKEN`, `EXHYPERV_MCP_TOKEN`, admin password, or local elevated process -> Host Hyper-V control | **Trusted Hyper-V Administrator by design.** Full management over configured host virtualization, storage, networking, and VM resources within enabled toolsets is expected product behavior. |

## 4. In-Scope Vulnerabilities

- Authentication bypass, session token / WebSocket ticket forgery, or unauthenticated remote code execution.
- Guest-to-Host escape or injection, including Stored/DOM XSS in `ExHyperV.WoW` triggered by guest-controlled or imported VM metadata, and memory corruption or unhandled crashes across RDP, serial console, or local console IPC channels.
- Policy or sandbox escapes bypassing Server `--read-only` / MCP `--access read`, `--profile`, `--toolsets`, or `--allowed-iso-paths`, as well as unauthorized host named-pipe pivoting, outbound SMB/NTLM relay, or Windows token impersonation.
- Cross-site request forgery (CSRF), `Origin` / `Sec-Fetch-Site` / `Host` validation bypass, or cross-window `postMessage` spoofing resulting in unauthorized actions or token disclosure.
- Cleartext leakage of root tokens, active session credentials, or password hashes.

## 5. Out of Scope (Non-Qualifying Reports)

The following scenarios are **by design** or stem from unsupported deployment configurations and do **not** qualify as security vulnerabilities (nor for CVE assignment against ExHyperV):

1. **Post-Authentication Administrative Features ("Admin-to-Host by Design")**: Calling exposed `ExHyperV.Core` management APIs, mounting local disks or ISOs, editing `.vmcx` files, configuring virtual switches or GPU-PV, or controlling guest VMs *after* authenticating with a valid administrator password, root token (`EXHYPERV_SERVER_TOKEN` / `EXHYPERV_MCP_TOKEN`), or elevated local `stdio` / desktop session.
2. **Unsupported Public Exposure & Operator Misconfiguration**:
   - Exposing `ExHyperV.Server` or `ExHyperV.Mcp` directly to the public Internet or untrusted networks over plaintext HTTP/WS without TLS (HTTPS/WSS).
   - Exposing management ports to the public Internet without strong credentials or an upstream zero-trust access layer (VPN, WireGuard/Tailscale, Cloudflare Access, or mTLS).
   - Running an unauthenticated `127.0.0.1` developer convenience instance on an untrusted multi-user host, configuring wildcard/untrusted `--cors-origins`, or granting non-admin write permissions to binary or state directories (`%ProgramData%\ExHyperV.Server`).
3. **Prior Host Compromise**: Attacks requiring pre-existing Windows Administrator / `SYSTEM` privileges, physical access, or kernel-mode access on the host machine.
4. **Volumetric Denial of Service**: Network packet/connection flooding, or resource consumption caused by authenticated administrators running heavy virtualization workloads.
5. **Unverified Scanner / AI-Generated Reports**: Automated static analysis or LLM-generated submissions without a working, reproducible Proof-of-Concept demonstrating real security impact on a supported version.
6. **Pure Upstream Bugs**: Issues exclusively inside Windows Hyper-V (`vmwp.exe`, `VmDataStore.dll`, WMI/HCS), the `.NET` runtime, or browser engines without an ExHyperV-specific flaw (responsible notifications regarding bundled native dependencies such as FreeRDP remain welcome).

## 6. Production Security Baseline

Operators deploying `ExHyperV.Server` or HTTP-mode `ExHyperV.Mcp` beyond single-user local development MUST follow these practices:

1. **Zero-Trust Network Fronting**: Do not expose raw management ports directly to the public Internet. Bind to `127.0.0.1` or an isolated management network, and front remote access with WireGuard / Tailscale, Cloudflare Tunnel + Cloudflare Access, or reverse-proxy mTLS.
2. **Enforce HTTPS & WSS**: Always enable TLS via Kestrel certificates (`Kestrel__Certificates__Default__Path`) or a TLS-terminating reverse proxy, and redact `ticket` query parameters in proxy access logs.
3. **Provision Strong Credentials First**: Configure a high-entropy `EXHYPERV_SERVER_TOKEN` / `EXHYPERV_MCP_TOKEN` (at least 32 random characters) and set a strong administrator password (`--set-password`) before opening non-loopback listeners.
4. **Apply Least Privilege**: Restrict exposure using Server `--read-only` / MCP `--access read`, minimal `--profile` (`vm-manage` or `computer-use`), explicit `--toolsets`, exact `--cors-origins`, and dedicated read-only `--allowed-iso-paths` folders.
5. **Lock Down Host ACLs**: Ensure installation directories and `%ProgramData%\ExHyperV.Server` are writable exclusively by `SYSTEM` and `Administrators`.

---

# 安全策略（Security Policy）

感谢你协助保障 **ExHyperV** 及其用户的安全。由于 ExHyperV 是运行在 Windows Hyper-V 宿主机上的特权虚拟化管理控制面，我们高度重视跨信任边界的安全问题，并欢迎遵循负责任披露原则的安全报告。

## 1. 受支持的版本

目前仅 [GitHub Releases](https://github.com/Justsenger/ExHyperV/releases/latest) 发布的最新版本以及活跃开发的 `main` 分支（`2.0.x` 系列）接收安全修复。

| 版本范围 | 是否支持 | 说明 |
| --- | --- | --- |
| `2.0.x`（`main` 与最新正式/预览版） | 支持 | 当前 WinUI 3、`Core`、`Server`、`Mcp` 与 `WoW` 架构 |
| `< 2.0`（早期 `1.x` WPF 系列） | 不支持 | 已停止维护（EOL），不再提供安全补丁 |

## 2. 如何私密报告漏洞

> [!IMPORTANT]
> **请勿通过公开的 GitHub Issues、Pull Requests、Discussions、Telegram 群组或 QQ 群公开披露疑似安全漏洞。**

请统一通过 **GitHub 私密漏洞报告（Private Vulnerability Reporting）** 提交：

- **私密提交入口**：[https://github.com/Justsenger/ExHyperV/security/advisories/new](https://github.com/Justsenger/ExHyperV/security/advisories/new)

为便于快速确认与复现，请在报告中提供以下信息：

1. **受影响组件**（`ExHyperV.Server`、`ExHyperV.WoW`、`ExHyperV.Mcp`、`ExHyperV.App` 或 `ExHyperV.Core`）及精确版本号或 Commit SHA。
2. **部署拓扑与启动参数**（如 `--url`、Server `--read-only` / MCP `--access read`、`--profile`、`--toolsets`、`--cors-origins`、`--allowed-iso-paths` 及反向代理配置）。
3. **跨越的信任边界**（对照下文第 3 节威胁模型说明）。
4. **最小化复现步骤或概念验证（PoC）**，以及真实可落地的危害评估。

### 维护免责与协调披露约定

- **无固定响应时限承诺（No SLA）**：ExHyperV 为个人利用业余时间免费维护的开源项目，依据对应开源许可证“按原样（AS IS）”提供，不附带任何响应或修复时限担保。维护者将视个人精力与实际安全影响自行安排审阅与修复优先级。
- **协调披露要求**：在补丁版本正式发布或报告明确结案前（请至少留出 **90 天** 协调窗口），请勿公开披露漏洞细节或概念验证代码。确认跨越文档所述信任边界的有效漏洞将通过 GitHub Security Advisories（GHSA）发布安全通告并致谢报告者（要求匿名者除外）。

## 3. 威胁模型与信任边界

ExHyperV 是 **Hyper-V 宿主机与虚拟机管理控制面**。操作 Hyper-V WMI/HCS 资源、CPU 亲和性组、Packet Monitor、VMCX 数据存储、物理磁盘、GPU-PV 分区及虚拟机控制台在系统机制上天然需要宿主机 Windows 管理员（Administrator）或 `LocalSystem` 权限。

所有安全报告均严格依据以下五条信任边界进行判定：

| 边界编号 | 调用来源 -> 目标 | 安全保障要求 |
| --- | --- | --- |
| **B1：未认证网络边界** | 未认证网络客户端 -> `ExHyperV.Server` 或 HTTP 模式 `ExHyperV.Mcp` | 严禁绕过身份认证、防爆破限流或 `Origin` / `Host` / `Sec-Fetch-Site` 校验，严禁在认证前触发代码执行或内存耗尽。 |
| **B2：受限策略与沙箱边界** | 受限调用方（Server `--read-only` / MCP `--access read`、`--profile`、`--toolsets`、`--allowed-iso-paths`）-> 宿主机 | 严禁调用未启用的工具组、在只读模式下篡改状态、读取守护进程根密钥环境变量（`EXHYPERV_SERVER_TOKEN`、`EXHYPERV_MCP_TOKEN`）或逃逸出受限 ISO 目录（含利用符号链接或 NTFS 目录联接）。 |
| **B3：客户机到宿主机/操作员边界** | 不可信客户机（Guest VM）-> 宿主服务或 `ExHyperV.WoW` 浏览器端 | 客户机可控数据（KVP 键值对、ARP/IP 报文、UEFI NVRAM 启动项名称、外部导入 `.vmcx` 文本字段、串口输出、RDP 视频/音频/剪贴板帧）均视为不可信输入，严禁触发宿主机代码执行、前端 DOM XSS 与令牌窃取、宿主机任意命名管道横向移动或宿主进程崩溃。 |
| **B4：浏览器跨源边界** | 第三方恶意网页 -> 管理员浏览器会话或本地/远程网关 | 任意外部站点不得跨站调用已鉴权接口、劫持 WebSocket 流，亦不得在 `ExHyperV.WoW` 中伪造跨窗口 `postMessage` 消息。 |
| **B5：已认证管理员（同一信任域）** | 持有 `EXHYPERV_SERVER_TOKEN`、`EXHYPERV_MCP_TOKEN`、管理员口令或本机提权进程的调用方 -> 宿主虚拟化控制 | **在架构设计上等同于受信任的宿主机 Hyper-V 管理员（By Design）**。在已启用工具组范围内管理宿主机虚拟化、存储、网络与虚拟机属于预期产品能力。 |

## 4. 有效漏洞范围（In Scope）

- 身份认证绕过、会话令牌或 WebSocket 一次性票据伪造、未授权远程代码执行（Pre-Auth RCE）。
- 客户机逃逸或反向注入（Guest-to-Host），包括由客户机可控字段或恶意 `.vmcx` 元数据在 `ExHyperV.WoW` 中触发的存储型 / DOM XSS，以及通过 RDP、串口控制台或本地控制台 IPC 通道触发的内存破坏与不可恢复崩溃。
- 突破 Server `--read-only` / MCP `--access read`、`--profile`、`--toolsets` 或 `--allowed-iso-paths` 限制的策略与目录沙箱逃逸，以及任意宿主机命名管道横向移动、出站 SMB/NTLM 凭据中继或宿主机高权限令牌模拟。
- 跨站请求伪造（CSRF）、`Origin` / `Sec-Fetch-Site` / `Host` 校验绕过，或可导致越权操作与凭证泄露的 `postMessage` 来源伪造。
- 根令牌、活跃会话凭证或口令哈希的明文泄露。

## 5. 非漏洞范围与不受支持的配置（Out of Scope）

以下情形属于**预期设计行为**或**不受支持的错误部署配置**，不构成 ExHyperV 的安全漏洞，亦不支持据此申请针对本项目的 CVE 编号：

1. **认证后的正常宿主机管理能力（Admin-to-Host by Design）**：在已合法持有管理员口令、根令牌（`EXHYPERV_SERVER_TOKEN` / `EXHYPERV_MCP_TOKEN`）或本机管理员权限进程的前提下，调用受控 `ExHyperV.Core` 接口、挂载宿主机磁盘或 ISO、编辑 `.vmcx`、配置虚拟交换机与 GPU-PV 或操控虚拟机，均属于正常管理功能，不构成“后台 RCE”或“权限提升”。
2. **不受支持的公网裸奔与运维错误配置**：
   - 未启用 TLS（HTTPS / WSS），直接通过明文 HTTP / WS 在公网或不可信网络暴露 `ExHyperV.Server` 或 `ExHyperV.Mcp`。
   - 未配置高强度口令 / 根令牌，或未前置零信任接入层（如 VPN、WireGuard / Tailscale、Cloudflare Access、mTLS），直接将管理端口裸露于公网。
   - 在不可信的多用户共享主机上运行未配置凭证的 `127.0.0.1` 开发回环实例，将 `--cors-origins` 配置为不可信来源，或将程序目录与状态目录（`%ProgramData%\ExHyperV.Server`）赋予非管理员写入权限。
3. **宿主机已被攻陷的前提**：攻击前提本身已要求具备宿主机 Windows 管理员 / `SYSTEM` 权限、物理接触权限或内核驱动权限。
4. **纯流量型拒绝服务（Volumetric DoS）**：网络层洪水攻击、连接耗尽攻击，或已认证管理员主动发起高负载虚拟机 / 存储任务导致的资源占用。
5. **未经验证的扫描器与 AI 批量生成报告**：缺乏针对受支持版本的可复现 PoC、仅粘贴静态扫描工具或大模型推测结论的低信噪比报告。
6. **纯上游系统或运行时缺陷**：问题完全位于 Windows Hyper-V（`vmwp.exe`、`VmDataStore.dll`、WMI/HCS）、`.NET` 运行时或浏览器内核本身且不存在 ExHyperV 特有利用链（针对随包分发的原生依赖如 FreeRDP 的上游漏洞善意提醒仍欢迎私密告知）。

## 6. 生产环境安全部署基线

在单人本机开发之外的任何环境部署 `ExHyperV.Server` 或 HTTP 模式 `ExHyperV.Mcp` 时，运维方必须遵循以下安全基线：

1. **前置零信任网络隔离**：严禁将管理端口直接裸露于公网。建议仅绑定 `127.0.0.1` 或独立管理网段，跨网访问优先采用 WireGuard / Tailscale 组网、Cloudflare Tunnel + Cloudflare Access 预认证或反向代理双向证书（mTLS）。
2. **强制启用 HTTPS 与 WSS**：配置 Kestrel 证书（`Kestrel__Certificates__Default__Path`）或前置可信反向代理终结 TLS，并在代理访问日志中脱敏 `ticket` 查询参数。
3. **上线前预设高熵凭证**：开放非回环监听前，必须预先配置不少于 32 位随机字符的 `EXHYPERV_SERVER_TOKEN` / `EXHYPERV_MCP_TOKEN`，并通过 `--set-password` 设置高强度管理员口令。
4. **遵循最小权限原则**：按需使用 Server `--read-only` / MCP `--access read`、最小化 `--profile`（如 `vm-manage` 或 `computer-use`）、显式 `--toolsets`、精确匹配的 `--cors-origins` 以及独立只读的 `--allowed-iso-paths` 目录。
5. **收紧宿主目录 ACL**：确保二进制发布目录及 `%ProgramData%\ExHyperV.Server` 仅允许 `SYSTEM` 与 `Administrators` 写入。
