# ExHyperV AI 开发与设计上下文指引

本主仓库仅保留构建 `ExHyperV.Core`、`ExHyperV.App`（原生桌面端）、独立 `ExHyperV.Server`（Web 与控制台流网关）、独立 `ExHyperV.Mcp` 服务与官网 / WoW 前端（`website/`、`src/ExHyperV.WoW/`）所需的源码及机器契约文件。

**在阅读、设计或修改本仓库任何代码、UI 或构建配置前，必须先查看私有开发陪伴仓库**：

- 本地同级目录：`../Dev/ExHyperV/`
- 远程仓库：`https://github.com/Justsenger/Dev`（目录 `ExHyperV/`）

请先读取 `../Dev/ExHyperV/AGENTS.md`、`../Dev/ExHyperV/.agents/rules/`、`../Dev/ExHyperV/design/` 与 `../Dev/ExHyperV/docs/` 中的架构约束、设计图与界面规范后再开展工作。若当前环境无法访问该私有仓库，请向用户说明并确认边界，切勿臆测设计约定。

## 官网系统图鉴维护与直链标准

涉及官网 `/os/` 全部 `27` 个系统分类的镜像扩充、历史版本挖掘、直链校验、坏链替换与发布上线前检查，请直接阅读主仓自包含规范（不依赖私有陪伴仓或特定工具环境）：

- [website/docs/os-catalog-maintenance.md](website/docs/os-catalog-maintenance.md)
