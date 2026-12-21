# ExHyperV AI 开发指引

本仓库包含 `ExHyperV.Core`、`ExHyperV.App`（WinUI 3 原生，Release 启用 NativeAOT）、`ExHyperV.Server`、`ExHyperV.Mcp` 与 `ExHyperV.WoW` / `website/`。

## 上下文加载

- **本地存在 `../Dev/ExHyperV/` 时**：修改前先读取其中的 `AGENTS.md`、`.agents/rules/`、`design/` 与 `docs/`。
- **本地不存在 `../Dev/ExHyperV/` 时**：无需私有仓库，直接依据本仓库源码、机器契约（`src/ExHyperV.Core/Contracts/`）与测试开展工作即可，不要因缺少私有仓库而中断任务。

## 仓库内置门禁（改动对应范围时同步遵守）

- `ExHyperV.App` 页面层通过 `Backend/` 访问 `Core`；界面文案与 `*.resx` 禁用分号（`;`、`；`）与间隔号（`·`），中英文键须对称（由 `AppStructureTests` 校验）。
- 改动 `Assets/Styles.xaml`、`Contracts/`、多语言或 `ExHyperV.WoW` 时，同步保持 `Tokens.json` 与双端一致，并通过 `Generator --check`、`node website/scripts/sync-exhyperv-wow.mjs --check` 及 `npm --prefix src/ExHyperV.WoW test`。
