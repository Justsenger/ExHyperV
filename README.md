<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/assets/banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset=".github/assets/banner-light.svg" />
    <img alt="ExHyperV" src=".github/assets/banner-light.svg" width="100%" />
  </picture>
</p>

<p align="center">
  A modern desktop experience for Hyper-V on Windows.
</p>

<p align="center">
  <a href="https://github.com/Justsenger/ExHyperV/releases/latest"><img src="https://img.shields.io/github/v/release/Justsenger/ExHyperV.svg?style=flat&amp;label=Release&amp;labelColor=162032&amp;color=2563eb" alt="Latest release" /></a>
  <a href="https://github.com/Justsenger/ExHyperV/releases"><img src="https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Faged-moon-0505.shalingye.workers.dev%2F&amp;query=string(%2F%2F*%5Blocal-name()%3D%22text%22%5D%5Blast()%5D)&amp;label=Downloads&amp;style=flat&amp;labelColor=162032&amp;color=15803d" alt="Downloads" /></a>
  <a href="https://t.me/ExHyperV"><img src="https://img.shields.io/badge/-Telegram-0284c7.svg?style=flat&amp;logo=telegram&amp;logoColor=white&amp;labelColor=162032" alt="Telegram" /></a>
  <a href="https://qm.qq.com/q/DzHU1Xkjfy"><img src="https://img.shields.io/badge/-QQ-be123c.svg?style=flat&amp;logo=qq&amp;logoColor=white&amp;labelColor=162032" alt="QQ Group" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Justsenger/ExHyperV.svg?style=flat&amp;label=License&amp;labelColor=162032&amp;color=b45309" alt="License" /></a>
</p>

<p align="center">
  <a href="https://trendshift.io/repositories/22275?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-22275" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/22275" alt="Justsenger/ExHyperV | Trendshift" width="250" height="55" /></a>
</p>

<p align="center">
  <strong>English</strong> &nbsp;|&nbsp; <a href=".github/README_zh.md">简体中文</a>
</p>

## About

ExHyperV is a Hyper-V desktop management platform built with WinUI 3, covering a wide range of features for working with Hyper-V virtual machines.

If you want to integrate it into your own apps, we provide [ExHyperV.Core](src/ExHyperV.Core/) along with its [API documentation](https://exhyperv.com/api/). For AI agents, we also offer [ExHyperV.Mcp](src/ExHyperV.Mcp/README.md) for fast and convenient VM control. For remote users and command-line servers, combining [ExHyperV.Server](src/ExHyperV.Server/README.md) with [ExHyperV.WoW](src/ExHyperV.WoW/) + [WinOnWeb](https://github.com/Justsenger/WinOnWeb) gives you a great experience!

Due to limited personal time and hardware environments, some scenarios may not be covered yet. If you run into issues, feel free to report them via [Issues](https://github.com/Justsenger/ExHyperV/issues) or join our groups for further help.

[Desktop download](https://github.com/Justsenger/ExHyperV/releases/latest) | [Online Demo](https://demo.exhyperv.com/desktop/)

**Hyper-V for AI agents** runs independently of the desktop app. Download the standalone MCP server for Windows [x64](https://github.com/Justsenger/ExHyperV/releases/download/V2.0.0-Beta1216/ExHyperV.Mcp_V2.0.0-Beta1216_win-x64.zip) or [ARM64](https://github.com/Justsenger/ExHyperV/releases/download/V2.0.0-Beta1216/ExHyperV.Mcp_V2.0.0-Beta1216_win-arm64.zip) (V2.0.0 Beta1216). [Connect your agent](src/ExHyperV.Mcp/README.md) / [中文接入指南](src/ExHyperV.Mcp/README_zh.md).

<p align="center">
  <img alt="ExHyperV preview" src=".github/assets/preview.png" width="100%" />
</p>

## Architecture

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/assets/modules-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset=".github/assets/modules-light.svg" />
    <img alt="ExHyperV Architecture" src=".github/assets/modules-light.svg" width="100%" />
  </picture>
</p>

## License

| Module | License | Description |
| --- | --- | --- |
| `ExHyperV.App` | [GPL-3.0](LICENSE) | WinUI 3 desktop application and tests |
| `ExHyperV.Core` | [MIT](src/ExHyperV.Core/LICENSE) | Core management library and tests |
| `ExHyperV.Mcp` | [MIT](src/ExHyperV.Mcp/LICENSE) | MCP server and tests |
| `ExHyperV.Server` | [MIT](src/ExHyperV.Server/LICENSE) | Remote management server and tests |
| `ExHyperV.WoW` | [GPL-3.0](LICENSE) | Web application |

By submitting a Pull Request to this repository, you agree to the [Contributor License Agreement (CLA)](.github/CLA.md). For vulnerability reporting and trust boundaries, please read our [Security Policy](.github/SECURITY.md).

Third-party operating system and hardware vendor icons included in the UI are used solely for identifying guest systems and hardware. They are excluded from the repository's GPL-3.0 and MIT licenses, remain the property of their respective owners, and do not imply any affiliation or endorsement.

## 🎖️ Sponsors

Thank you to all our sponsors for your support! Your generosity powers ExHyperV's continuous updates.

<!-- SPONSORS:START -->
### 👑 God Tier
<a href="https://afdian.com/a/saniye"><img src="https://img.shields.io/badge/GOD-User--1A4FE-black?style=for-the-badge&logo=kingstontechnology&logoColor=FFD700&labelColor=black&color=FFD700" width="300px" /></a> <a href="https://afdian.com/a/saniye"><img src="https://img.shields.io/badge/GOD-ANONYMOUS-333333?style=for-the-badge&logo=cyberdefenders&logoColor=C0C0C0&labelColor=black&color=C0C0C0" width="300px" /></a>
<a href="https://github.com/Soryux"><img src="https://img.shields.io/badge/GOD-Soryux-black?style=for-the-badge&logo=kingstontechnology&logoColor=FFD700&labelColor=black&color=FFD700" width="300px" /></a>

---

### 🌌 Legend Tier
![](https://img.shields.io/badge/LEGEND-USER--09837-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)
<a href="https://github.com/PIKACHUIM"><img src="https://img.shields.io/badge/LEGEND-PIKACHUIM-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF" /></a>
![](https://img.shields.io/badge/LEGEND-USER--d6636-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)
![](https://img.shields.io/badge/LEGEND-Ermo-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)

---

### 🏅 Expert Tier
![](https://img.shields.io/badge/EXPERT-User--6b017-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-死都不怕还怕活着？-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-LinearKF-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--7bdd5-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-Glushkov-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-Cz-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--wHTu-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--05ddd-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--呱叽呱叽-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--.Hello-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/EXPERT-User--a7b11-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)

---

### 🔹 Beginner Tier
![](https://img.shields.io/badge/BEGINNER-癞蛤蟆-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-激进娘-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--FaTM-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
<a href="mailto:miooiio@outlook.jp"><img src="https://img.shields.io/badge/BEGINNER-User--53EDF-0078D4?style=flat-square&logo=hyperledger&logoColor=white" /></a>
![](https://img.shields.io/badge/BEGINNER-User--56652-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--2b965-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-苏芸晴或i-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-tiwatezhanshen-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--_tpuJ-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-零度原点ZeroPointDev-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--e9738-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--1ab90-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-EFP001-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-侠魔-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--8d19f-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--PEnX-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/BEGINNER-User--15374-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
<!-- SPONSORS:END -->
