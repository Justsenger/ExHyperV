<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/banner-light.svg" />
    <img alt="ExHyperV" src="assets/banner-light.svg" width="100%" />
  </picture>
</p>

<p align="center">
  為 Windows 上的 Hyper-V，帶來現代化桌面體驗。
</p>

<p align="center">
  <a href="https://github.com/Justsenger/ExHyperV/releases/latest"><img src="https://img.shields.io/github/v/release/Justsenger/ExHyperV.svg?style=flat&amp;label=Release&amp;labelColor=162032&amp;color=2563eb" alt="Latest release" /></a>
  <a href="https://github.com/Justsenger/ExHyperV/releases"><img src="https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Faged-moon-0505.shalingye.workers.dev%2F&amp;query=string(%2F%2F*%5Blocal-name()%3D%22text%22%5D%5Blast()%5D)&amp;label=Downloads&amp;style=flat&amp;labelColor=162032&amp;color=15803d" alt="Downloads" /></a>
  <a href="https://t.me/ExHyperV"><img src="https://img.shields.io/badge/-Telegram-0284c7.svg?style=flat&amp;logo=telegram&amp;logoColor=white&amp;labelColor=162032" alt="Telegram" /></a>
  <a href="https://qm.qq.com/q/DzHU1Xkjfy"><img src="https://img.shields.io/badge/-QQ-be123c.svg?style=flat&amp;logo=qq&amp;logoColor=white&amp;labelColor=162032" alt="QQ Group" /></a>
  <a href="../LICENSE"><img src="https://img.shields.io/github/license/Justsenger/ExHyperV.svg?style=flat&amp;label=License&amp;labelColor=162032&amp;color=b45309" alt="License" /></a>
</p>

<p align="center">
  <a href="https://trendshift.io/repositories/22275?utm_source=repository-badge&amp;utm_medium=badge&amp;utm_campaign=badge-repository-22275" target="_blank" rel="noopener noreferrer"><img src="https://trendshift.io/api/badge/repositories/22275" alt="Justsenger/ExHyperV | Trendshift" width="250" height="55" /></a>
</p>

<p align="center">
  <a href="../README.md">English</a> &nbsp;|&nbsp; <a href="README_zh.md">简体中文</a> &nbsp;|&nbsp; <strong>繁體中文</strong>
</p>

## 介紹

ExHyperV 是基於 WinUI 3 打造的 Hyper-V 桌面管理平台，涵蓋了使用 Hyper-V 虛擬機的海量功能。

如果您希望整合到自己應用中，我們提供了 [ExHyperV.Core](../src/ExHyperV.Core/) 和對應的 [API 文件](https://exhyperv.com/api/)。對於 AI Agent，我們還提供了優秀的 [ExHyperV.Mcp](../src/ExHyperV.Mcp/README_zh.md) 用於方便快捷地操作虛擬機。對於遠端使用者和命令列伺服器，嘗試將 [ExHyperV.Server](../src/ExHyperV.Server/README.md) 以及 [ExHyperV.WoW](../src/ExHyperV.WoW/) + [WinOnWeb](https://github.com/Justsenger/WinOnWeb) 組合將帶來不錯的體驗！

由於個人精力和硬體環境有限，部分情境可能尚未涵蓋。如果在使用中遇到問題，歡迎透過 [Issues](https://github.com/Justsenger/ExHyperV/issues) 回報，或加入群組獲得進一步的協助。

[下載](https://github.com/Justsenger/ExHyperV/releases/latest) | [線上體驗](https://demo.exhyperv.com/desktop/)

<p align="center">
  <img alt="ExHyperV 介面預覽" src="assets/preview.png" width="100%" />
</p>

## 架構

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/modules-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="assets/modules-light.svg" />
    <img alt="ExHyperV 架構" src="assets/modules-light.svg" width="100%" />
  </picture>
</p>

## 授權條款

| 模組 | 授權 | 說明 |
| --- | --- | --- |
| `ExHyperV.App` | [GPL-3.0](../LICENSE) | WinUI 3 桌面應用及對應測試 |
| `ExHyperV.Core` | [MIT](../src/ExHyperV.Core/LICENSE) | 核心管理函式庫及對應測試 |
| `ExHyperV.Mcp` | [MIT](../src/ExHyperV.Mcp/LICENSE) | MCP 服務及對應測試 |
| `ExHyperV.Server` | [MIT](../src/ExHyperV.Server/LICENSE) | 遠端管理服務及對應測試 |
| `ExHyperV.WoW` | [GPL-3.0](../LICENSE) | 網頁端應用 |

向本儲存庫提交 Pull Request 即視為同意 [貢獻者授權協議（CLA）](CLA.md)。有關安全漏洞私密回報與信任邊界說明，請參閱 [安全政策](SECURITY.md)。

## 🎖️ 致謝名單

非常感謝所有贊助者的支持！你們的慷慨資助是 ExHyperV 持續更新的核動力。

<!-- SPONSORS:START -->
### 👑 神
<a href="https://afdian.com/a/saniye"><img src="https://img.shields.io/badge/神-User--1A4FE-black?style=for-the-badge&logo=kingstontechnology&logoColor=FFD700&labelColor=black&color=FFD700" width="300px" /></a> <a href="https://afdian.com/a/saniye"><img src="https://img.shields.io/badge/神-ANONYMOUS-333333?style=for-the-badge&logo=cyberdefenders&logoColor=C0C0C0&labelColor=black&color=C0C0C0" width="300px" /></a>
<a href="https://github.com/Soryux"><img src="https://img.shields.io/badge/神-Soryux-black?style=for-the-badge&logo=kingstontechnology&logoColor=FFD700&labelColor=black&color=FFD700" width="300px" /></a>

---

### 🌌 傳說
![](https://img.shields.io/badge/傳說-USER--09837-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)
<a href="https://github.com/PIKACHUIM"><img src="https://img.shields.io/badge/傳說-PIKACHUIM-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF" /></a>
![](https://img.shields.io/badge/傳說-USER--d6636-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)
![](https://img.shields.io/badge/傳說-Ermo-24292e?style=for-the-badge&logo=starship&logoColor=BE64FF&labelColor=24292e&color=BE64FF)

---

### 🏅 達人
![](https://img.shields.io/badge/達人-User--6b017-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-死都不怕还怕活着？-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-LinearKF-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--7bdd5-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-Glushkov-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-Cz-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--wHTu-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--05ddd-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--呱叽呱叽-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--.Hello-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)
![](https://img.shields.io/badge/達人-User--a7b11-24292e?style=for-the-badge&logo=expertsexchange&logoColor=FFBF00&labelColor=24292e&color=FFBF00)

---

### 🔹 初心
![](https://img.shields.io/badge/初心-癞蛤蟆-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-激进娘-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--FaTM-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
<a href="mailto:miooiio@outlook.jp"><img src="https://img.shields.io/badge/初心-User--53EDF-0078D4?style=flat-square&logo=hyperledger&logoColor=white" /></a>
![](https://img.shields.io/badge/初心-User--56652-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--2b965-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-苏芸晴或i-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-tiwatezhanshen-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--_tpuJ-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-零度原点ZeroPointDev-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--e9738-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--1ab90-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-EFP001-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-侠魔-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--8d19f-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--PEnX-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
![](https://img.shields.io/badge/初心-User--15374-0078D4?style=flat-square&logo=hyperledger&logoColor=white)
<!-- SPONSORS:END -->
