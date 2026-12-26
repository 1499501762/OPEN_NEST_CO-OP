---
name: "文档维护准则"
description: "Use when editing docs/ files, updating or writing project documentation, keeping docs in sync with code, adding changelog/update-record entries, or creating a new docs page. Covers doc-code consistency, update records, and verification."
applyTo: "docs/**"
---

# 文档维护准则（Docs Maintenance）

本文件在**编辑 `docs/` 下任何文档**时自动加载。项目文档是长期记忆，必须与当前代码一致、可追溯。

## 硬性规则

1. **以代码为准，禁止凭记忆**
   - 编辑文档前，用 grep_search / read_file 核对相关源码（模块名、MsgType、方法名、实体路径、常量值）。
   - 发现文档与代码不符时：**改文档使其符合当前代码**。若代码本身才是 bug，先修代码并在此文档记一笔。
   - 不沿用旧表述、不照抄其他文档的说法——逐个事实核对。

2. **更新记录（每次必加）**
   - 修改任何文档，都要在**头部「更新记录」**追加一行：
     `- YYYY-MM-DD <改动摘要>`（格式参照 `INTERACTABLES.md` 头部既有条目）。
   - 不删旧记录，保留可追溯历史。

3. **状态标注统一**
   - 问题表状态列用：`✅ 已修/未复现`、`🔄 进行中/待复测`、`❌ 未解决`。
   - 明确区分「已确认事实」与「推测/待验证」。

4. **文档间互引，不复制内容**
   - 相关内容用相对链接互引（如 `docs/IMPACT_ASSESSMENT.md`、`docs/INTERACTABLES.md`），不要把整份内容复制进另一篇。

5. **保持术语一致**
   - 交互实体名、同步模块名、MsgType、路径用**代码里的准确名称**（如 `Button Dispencer (N)`、`ChargeButtonSync`、MsgType=143）。
   - 不用自己发明的别名；若用户叫法不同，用「用户说法 ↔ 实体」对照表（见 `INTERACTABLES.md` 末节）说明。

## 常见动作

- **加新实体** → `INTERACTABLES.md` 术语表 + 问题表（若涉及）。
- **改同步模块/消息** → `ARCHITECTURE.md`（模块清单）+ `API.md`（消息协议表）+ `DECOUPLING.md`（解耦状态）。
- **修了问题** → 对应文档问题表标 `✅`，并在版本记录（`INTERACTABLES.md` 第十节）补一行。
- **新模块/新机制** → 建 `docs/<主题>.md`，并在 `copilot-instructions.md` 的 docs/ 索引 + 映射表登记。
- **着弹/炮弹/照片** → `IMPACT_ASSESSMENT.md`。

## 反例（不要做）

- 只改代码不碰文档（文档过期 → 用户判定"不可信"）。
- 用模糊表述（"大概""可能走某个同步"）代替已核实事实——能核实就核实，不能核实标"待确认"。
- 改动文档却不在头部加更新记录。
