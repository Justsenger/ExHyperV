# ExHyperV 系统图鉴收录、直链治理与长效维护规范

本文档为官网 `/os/` 全量系统图鉴的唯一自包含维护标准，面向所有接手的协作者、自动化脚本与任意 AI Agent 编写，不依赖任何特定客户端、IDE、本地环境或私人外部仓库。

---

## 一、核心原则与用户偏好

1. **宁缺毋滥，但也不敷衍缩水**
   - 覆盖全部 `27` 个系统分类（`Windows`、`Ubuntu` 基准库 + `25` 个发行版分片），既不能只抓官网首页最新版草率收工，也不能为了凑数收录真机固件或第三方魔改整合包。
   - 必须顺着官网接口、CDN 命名规律反推历史版本号，检索官方中英文论坛置顶贴与历史回复角落，并利用 `Archive.org` 与 GitHub Releases 补齐官方下架的早期正式版。
2. **Hyper-V 通用可运行边界**
   - 只收录面向通用 `x86` / `x64` / `arm64` PC、Server 与虚拟机环境的可启动/安装介质（`ISO` / `IMG` / `IMG_XZ` / `VHD` / `VHDX` / `OVA` / `QCOW2` 等）。
   - **严禁收录**：物理主板专包（如 Chromebook 主板专属恢复包）、单板机 SoC U-Boot 固件（树莓派、香橙派、Rockchip 等）、路由器专用固件、OEM 特定机型定制包与恢复盘（如 `FydeOS for You` 专机版）、第三方精简/预激活魔改包、独立驱动包或 SDK。
   - Android、ChromeOS、FydeOS 等分类保持精简聚焦（Android-x86 / Bliss OS / ChromeOS Flex / CloudReady / FydeOS for PC & VM / openFyde），避免物理设备型号无限膨胀。
3. **直链优先，不可直链时给精确下载页**
   - **尽量给二进制直链**：凡存在可实测直达文件本体的 URL（如 `.iso` / `.img` / `.7z` / `.zip` / `.vhdx` 等），统一经过可达性校验后写入 `direct_download_url`（并用 `source_page_url` 保留原发行目录或详情页）。[image-source-selection.js](src/data/image-source-selection.js) 的 `sourceHref()` 会优先渲染 `direct_download_url`。
   - **无法直链时给单版本/单文件下载页**：对于网盘分享、动态构建页或存在鉴权/验证壁垒的资源（如 `Google Drive`、`SourceForge`、`UUP dump`、`WinWorld`、Microsoft EvalCenter / `my.visualstudio.com`、`zerofs.link`、`buzzheavier.com`、多张软盘或多 CD 安装合集），保留**精确到对应版本或单文件页面**的入口，禁止用官网总首页或泛搜索页敷衍。
4. **本地化与界面标点约束**
   - 界面展示文案坚持 `zh-CN` 优先、英文回退。
   - 所有 UI 展示文案、描述、标签严禁使用半角分号、全角分号与间隔号（禁止出现那 3 个标点字符），统一以顿号、逗号或斜杠分隔，避免触发本地化测试门禁失败。

---

## 二、仓库数据资产布局

在 `website/` 目录下各文件职责严格分离，禁止混改：

| 路径 | 角色与维护方式 |
| :--- | :--- |
| `src/data/os-shards/<os_id>/` | `25` 个非 Windows/Ubuntu 系统分片独立源（`catalog.json`、`evidence.json`、`sources.json`），以及 `manifest.json`。扩充与维护这 `25` 个系统时**只改分片**，再经脚本校验合并。 |
| `src/data/catalog.json` | 全局合并后的版本目录总表，包含 `Windows` 与 `Ubuntu` 两个基准分类以及合并后的 `25` 个分片。 |
| `src/data/image-sources.json` | 全局镜像与下载源总表（按 `records[codename][arch][]` 组织）。`Windows` 与 `Ubuntu` 源直接在此增量维护，`25` 个分片通过 `merge-os-shards.mjs --apply` 同步写入。 |
| `src/data/os-descriptions.json` | 版本简介与家族文案库。 |
| `src/data/system-previews.json` | Windows 展示模型与预览元信息映射。 |
| `src/data/ubuntu-architecture-evidence.json` | Ubuntu 全版本架构与官方介质证据清单。 |
| `src/data/image-source-policy.js` & `image-source-selection.js` | 黑名单拦截策略（禁用站点与无效重定向域名）与多源去重筛选排序逻辑。 |
| `docs/image-source-review.json` & `docs/windows-source-import-2026-10-25.json` | 历史 Windows 人工审阅裁定与 `389` 条已导入审计记录基线，**严禁破坏或删改已有 `change_id`**。 |

---

## 三、分片系统（25 个发行版）收录与扩充细则

1. **全分支与多通道扫描**
   - 检查官网导航全部子菜单、前端真实请求 JSON API、GitHub 组织下全部关联仓库（通过 GitHub Releases 页面与 `expanded_assets/<tag>` 抓取资产列表，避开 REST API 匿名限流），同步覆盖国际版与区域版、正式版与长期支持/测试分支。
2. **CDN 规律反推与历史版补全**
   - 根据最新版下载直链的文件命名模板、日期格式与架构后缀，枚举过往大小版本号与扩展名并用并发 `HEAD` 验证，凡 `HTTP 200` 且返回二进制响应体的官方归档均纳入 `official_media`。
3. **精确发布日期提取**
   - 必须从官方 Release API、官方发布公告、GitHub `<relative-time datetime="...">` 或镜像包构建目录时间中提取真实 `YYYY-MM-DD`，禁止凭空推算或捏造日期。
4. **网盘页与跳转链实质核验**
   - 对无法提供直链的网盘页，必须请求分享页并检查 HTML `<title>` 或 DOM 文本：确认能够直接看到原文件名称且未跳转企业认证墙（如企业云认证拦截）、未返回 `403` / `404`。不符合要求的一律剔除并在分片 `evidence.json` 记录排除原因。

---

## 四、Windows 与 Ubuntu 基准层特殊规则

修改 `Windows`（`204` 版本）与 `Ubuntu`（`206` 版本）时必须遵守以下红线：

1. **严守历史审计基线**
   - 维护 Windows 记录时，不得删除或改丢 `docs/windows-source-import-2026-10-25.json` 对应的 `review_import.change_id`，且须持续满足 `docs/image-source-review.json` 中所有 `source_replaced` 约束。
   - 已被审计标为 `display_eligible: false` 的条目（如第三方魔改版、OEM 专机恢复盘、未核实预览构建、版本号错位包）**绝对不能重新激活或为其补齐 `direct_download_url`**。
2. **Archive.org 直链升级规范**
   - 将合法合规的 `archive.org/details/<id>` 条目升级为文件直链时，**必须完整保留原 `url` 与 `review_import` 字段**，仅设置 `source_page_url`（详情页）与 `direct_download_url`（`https://archive.org/download/<id>/<path>`）。
   - **路径安全转义**：子路径与文件名须按 `/` 切分后逐段执行 `encodeURIComponent`（确保文件名中的 `#`、`[`、`]`、空格被正确转义为 `%23`、`%5B`、`%5D`、`%20`）。
   - **文件内容核对**：升级前先拉取 `https://archive.org/metadata/<id>` 核对内部文件列表：
     - 跳过 `is_dark: true` 的下架条目。
     - 剔除 `.dvp` 差分补丁、`checked_build` / `(Chk)` 调试包、Language Pack、WDK/WAIK/Driver Kit 附属包、非第一盘的多 CD/软盘分卷（如 `Disk02` / `cd2`）。
     - 交叉核对文件版本与面板架构一致（严禁把 `24H2` ISO 放进 `26H2`，严禁把 `x64` ISO 放进 `x86`/`arm64` 面板）。
     - 在本机/环境受限网络中，用 `curl`（带 `-sI -L` 及常见 `User-Agent`）验证 `archive.org/download/...` 返回 `200`/`302 -> 200` 且响应类型为二进制流。
3. **Massgrave 与微软临时直链规范**
   - Massgrave 在 `windows-11-26h2`、`windows-11-26h1` 等版本的 `zerofs.link` 短链会随上游月度换包定期失效。核对与替换上游来源为 `https://github.com/massgravel/massgrave.dev/tree/main/docs/*.md`。
   - 替换时必须保留 `variants` 内 `language` 唯一性（含 `zh-CN` 与 `en-US` 等），保持 `declared_file.architecture` 与所属面板架构一致，同时留心 Massgrave 表内新增的 `software-static.download.prss.microsoft.com` 官方 ARM64 等真直链并优先使用。
4. **Ubuntu 镜像站路径差异处理**
   - `arm64` 等 `cdimage` 源在国内高校镜像站（TUNA、BFSU、ZJU、PKU 等）通常挂载在 `/ubuntu-cdimage/ubuntu/releases/...`（多一层 `ubuntu/` 前缀），ZJU 另额外完整镜像了 `/ubuntu-old-releases/`，而历史少数被官网撤回的点版本（如 `24.04.3`、`24.04.5`）仍可能由 `mirror.ps.kz` 正常提供 `HTTP 200` ISO 直链。
   - **只有经实测返回 `HTTP 200` 且 `Content-Type` 为二进制流的镜像入口才能升级为直链**，否则保持其目录下载页身份（例如跳转到明文 HTTP 下载节点超时的镜像，或返回 `403` 防爬虫的镜像，保留目录页而不写死坏链）。

---

## 五、后续可用性巡检与坏链维护策略

1. **按易变程度分层抽检**
   - **高变动源（重点高频复查）**：`zerofs.link`、`buzzheavier.com`、`uupdump.net`、微软临时 Token/PRSS 链接，以及 Win11 最新版本、Ubuntu 现役 LTS/临时版与近期活跃分片。
   - **归档静态源（定期抽检）**：`archive.org/download/*`、`dl.bobpony.com`、`old-releases.ubuntu.com` 与稳定历史发行版。
   - **评估/门户/网盘页面（周期轻检）**：EvalCenter、`my.visualstudio.com`、`WinWorld`、`Google Drive`、`SourceForge`（仅验证页面 200 且未出现失效/删除提示）。
2. **区分“真死链”与“反爬/地域限流”（禁止盲删国内镜像）**
   - **真死链判定**：连续多轮或独立通道探测仍出现 `404` / `410`、Archive `is_dark: true`、页面标题或正文明确为 `Not Found`、或 `.iso` 实际返回了 `text/html` 软错误页面。
   - **伪失败保护**：`403`（Cloudflare/防盗链）、`418`（华为云等 WAF 对非浏览器 UA 拦截）、`429` 限流以及海外网络访问国内高校镜像站的跨国超时，一律视为探针限制，**严禁仅凭海外环境或单次超时下架国内镜像**。
3. **处置原则：优先替换，其次软降级**
   - 能从官方上游（如 Massgrave 文档表、Ubuntu 最新 `respin` 文件名、GitHub Releases 新 Asset）匹配替换且验证 `200 OK` 的，优先原地更新链接与 `declared_file`。
   - 确认失效且暂无替代源的条目，一律设置 `display_eligible: false` 并更新 `verification.status` 做软降级保留记录，不要暴力删除条目（尤其是带 `review_import` 字段的 Windows 条目）。
   - 若降级操作导致某系统架构面板可见条目归零，必须第一时间人工或补充备选源兜底，不留无可用入口的空面板。

---

## 六、标准验证与部署上线流水线（改完必跑）

每次更新分片、基准层目录或相关配置后，**严禁仅执行 `npx astro build` 了事**，必须在仓库内依次跑完与 CI [website.yml](../../.github/workflows/website.yml) 一致的全部检验步骤：

```powershell
# 1. 若修改了 25 个分片之一或多个分片，先单分片核验并合并主数据
cd website
node scripts/verify-os-shard.mjs <os_id>
node scripts/merge-os-shards.mjs --apply

# 2. 若修改了 Windows 或 Ubuntu 基准数据，运行对应专项审计
node scripts/verify-windows-catalog.mjs
node scripts/verify-ubuntu-catalog.mjs

# 3. 检查并同步 ExHyperV.Core API 文档（非常重要！）
# 若期间有人提交了 src/ExHyperV.Core 代码修改却未更新 Contracts/API.md 与 API.json，
# CI 阶段的 pnpm build 会报 "API 文档产物已过期，请运行 --write" 并阻断网站构建与上线。
pnpm api:sync --write   # 若产生 Contracts 改动请核对差异并与修改一并提交

# 4. 运行与 GitHub Actions 完全对齐的构建、全量测试与 Pages 产物生成
pnpm build
pnpm verify
pnpm pages:prepare
```

## 7. 图鉴静态 API 与客户端契约兼容性

网站构建会自动从 `catalog.json`、`image-sources.json` 与 `os-hyperv-profiles.js` 同步导出主站静态接口（位于 `website/src/pages/api/os/`）：

- `/api/os/index.json`：全量轻量目录、Hyper-V 推荐代数/模板参数与别名映射；
- `/api/os/<category>.json`：按 27 个分类拆分的各版本/架构精选源与候选源明细；
- `/api/os/navigation.json`：供 `/os/` 侧栏折叠分支按需水合使用的紧凑分类导航树。

后续维护图鉴数据或升级构建脚本时，上述导出字段（保持 `"schemaVersion": 1`）只允许向下兼容增量扩展，不得随意删除或破坏既有键名；`pnpm verify` 中的 `verify-build.mjs` 与 `test-os-api.mjs` 会同步校验这些接口及 `/os/` 页面瘦身不变量。

推送到 `main` 后，建议确认 GitHub Actions `官网构建` Workflow（含 `build` 与 `deploy-pages` 两个 Job）全部变为绿色完成状态，并在线上页面抽检验证生效，防止因先前的 Core API 文档过期或其它构建步骤失败导致线上官网停留在旧缓存版本。
