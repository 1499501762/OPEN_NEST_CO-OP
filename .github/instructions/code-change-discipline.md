---
name: "代码修改纪律"
description: "Use when modifying any source code in this repo (game logic / sync modules / Harmony patches). Enforces: root-cause-first with doc+log evidence, no blind edit→revert cycles, no touching systems the user said are working/unrelated, no repeated long diagnostic runs requested from the user, and a written rationale for every edit. Based on repeated hard corrections from the user."
applyTo: "src/**"
---

# 代码修改纪律（Code Change Discipline）

编辑本仓库任意源码（`src/**`）前自动加载。以下是用户多次硬纠正后定下的规则——违反任何一条即视为错误，不要等用户发火再纠正。

## 硬性规则（违反即错）

1. **先彻底搞清机制，再改一行代码（根因导向）**
   - 改任何同步/交互/装填/开火逻辑前：读 `docs/INTERACTABLES.md`（实体术语）＋相关 `docs/` ＋仓库记忆（`/memories/repo/`）确认该组件真实职责、数据流、谁负责什么。
   - IL2CPP 方法体看不到 → 用 `scripts/interopdump`（Mono.Cecil）反编译**字段/方法签名**取证，或读两端 `sync.log` 的真实事件顺序取证。
   - **没确认"哪个用户动作 → 触发哪个事件/方法"前，禁止改机制**。宁可先陈述证据让用户拍板，也不许猜。

2. **禁止"改 → 回退 → 改"循环（瞎回退）**
   - 一次修复必须建立在**一条确凿日志/文档证据**上，一次改对。
   - 撤销任何改动也要有明确依据（日志证明原假设错误），不许无凭据反复横跳。
   - 一次只解决一个根因；禁止连锁改动多个文件后失败再整体回退。

3. **禁止乱动"用户说正常 / 与本案无关"的系统**
   - 用户明确说过与当前问题无关或正常的东西（例如：拉绳同步是对的、弹舱组件正常、Arm 是组件不是装弹、不关 V2 的事）→ **不要为了修别的问题去动它们**。
   - 不要把问题归咎于无关项当挡箭牌。"膛内无弹所以不能开火"这类要分清是**现象还是根因**——用日志铁证说话，不许脑补。

4. **先看日志 / 文档 / 历史，再动手**
   - 改前 `git log`/`git diff` 查该文件最近改过什么、注释里写的理由。
   - 改前读两端最新 `sync.log` 该症状的实际事件顺序，不要凭记忆。

5. **每次改动做记录**
   - 每轮改动写进记录：改哪个文件、**依据哪条日志/文档**、结论、预期效果。不做记录 = 违规。
   - 高风险/机制类改动先给用户看证据与方案，确认后再改。

6. **不让用户反复跑诊断长测**
   - 优先用已有日志/文档/静态分析定位。
   - 确需新日志：一次到位、字段齐全、低负担，并讲清要用户做什么。
   - 用户说"我不会为你测试"→ **不许再要求诊断测试**，只能靠已有证据得出结论并直接修复。

## 机制认知纪律（重要）

- 本仓库游戏机制复杂且**术语极易混**（如：装填 ≠ 弹舱 ≠ 膛内弹 ≠ Arm 预备激发组件 ≠ 开火前置；用户多次纠正过这类混淆）。
- **不要把机制结论写死在本指令里**——机制事实以 `docs/INTERACTABLES.md`、`docs/ARCHITECTURE.md`、`docs/IMPACT_ASSESSMENT.md` 及仓库记忆 `/memories/repo/open-nest-coop-facts.md`、会话记录 `/memories/session/` 为准，且每次改动前都要**重新核对**，禁止沿用上轮记忆。
- 若对某组件职责/数据流不确定，**把机制问题摆给用户确认**（用户是作者能一句话点破），不要用改代码去试错，更不要把未经证实的推测当结论写进代码注释或指令。

## 调试纪律（吸取自 fire-sync 多轮教训）

- 症状排查先列证据链（主机日志 → 客机日志 → 断点），每一步结论标注"铁证/推测"。
- 不确定游戏机制时，把机制问题摆给用户（用户是作者，能一句话点破），**不要用改代码去试错**。
- 完整调试记录见 `/memories/session/fire-sync-debug.md`（每轮：依据、改动、结论）。
