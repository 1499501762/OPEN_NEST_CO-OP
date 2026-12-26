# Open Nest Co-op 项目指令

本模组是 Iron Nest: Heavy Turret Simulator 的联机 Co-op 模组（Unity IL2CPP / BepInEx + MelonLoader）。
**本指令对所有任务自动生效。**

## 代码修改纪律（硬规则，全任务生效）

> 详细版见 `.github/instructions/code-change-discipline.md`（编辑 `src/**` 时自动加载）。以下为底线：

1. **先彻底搞清机制再改**：改同步/交互/装填/开火逻辑前，先读 `docs/INTERACTABLES.md` 及相关文档/记忆，用 `scripts/interopdump` 反编译或读 `sync.log` 取证。**没确认"哪个用户动作 → 触发哪个事件/方法"前，禁止改机制。**
2. **禁止"改 → 回退 → 改"循环**：一个修复必须基于一条确凿日志/文档证据，一次改对；撤销也要有依据。
3. **禁止乱动"用户说正常/无关"的系统**（用户明确过：拉绳同步是对的、弹舱组件正常、Arm 是组件不是装弹、不关 V2 的事）。不要把问题归咎于无关项当挡箭牌。
4. **每次改动做记录**：改哪个文件、依据哪条日志/文档、结论、预期效果。
5. **不让用户反复跑诊断长测**：优先用已有日志/文档/静态分析定位；用户说"不会为你测试"= 只能用现有证据下结论并直接修。

## 核心工作流：文档优先

1. **任务前**：先阅读 `docs/` 下的相关文档（见下方索引），理解现状、实体术语、同步架构后再动手。
2. **任务中**：记录关键发现（新增实体/同步模块/问题根因/回归）。
3. **任务后**：把结果/改动/待办写入对应 `docs/` 文档；**没有对应文档则创建**。文档是本项目的长期记忆，务必保持更新。

## docs/ 索引（按需阅读）

| 文档 | 内容 |
|---|---|
| `docs/INTERACTABLES.md` | **可交互实体术语表**：每个按钮/拉杆/Dial 的真实名 ↔ 功能 ↔ 同步归属。改交互代码前必读 |
| `docs/DECOUPLING.md` | 实体耦合 vs 事件解耦评估：哪些已解耦、哪些待解耦、解耦标准 |
| `docs/ARCHITECTURE.md` | 同步架构总览 |
| `docs/TELEPRINTER_MISSION.md` | 打字机 + MissionManager 同步实现 + 组件属性 |
| `docs/API.md` | 网络协议/API |
| `docs/DEVELOPMENT.md` | 开发指南（构建/部署/双端测试） |
| `docs/SYNC_V2_DEV.md` / `docs/SYNC_V2_TASKS.md` | V2 分层同步方案（`--sync new`）开发记录 |
| `docs/OPEN_NEST_CORE*.md` | OpenNestCore 提取说明 |
| `docs/NATIVE_UI.md` | 游戏原生 UI 研究 + `OpenNestCore.UI` 抽象（本地化/通知/ESC/主菜单/光标 + UGUI 工具集 UiKit + 桥接 IronNestNativeUi） |
| `docs/LATE_JOIN_PLAN.md` | 中途加入方案 |
| `docs/NETWORK_GOVERNOR.md` | 网络负载分级调控器（NetworkGovernor：Steam P2P 硬限制下的分级/动态负载控制） |
| `docs/FRAME_DIAG.md` | 帧性能诊断（FrameProfiler + F7 菜单：每模块 CPU 开销统计，排查占帧） |
| `docs/PLAYER_BUNDLE_ROUTE.md` | player.bundle 资源路径 |
| `docs/IMPACT_ASSESSMENT.md` | 着弹评估（炮弹/落点/侦察照片/反炮兵）+ ImpactDiag 诊断 |
| `docs/LOBBY.md` | Steam 联机大厅（房间密码 + 模组版本核对/标识 + 握手协议） |
| `docs/TASK_SYSTEM.md` | 游戏任务系统研究（SleepyNodes 图引擎 + MissionManager 流程控制） |
| `docs/CUSTOM_MISSION.md` | Core 自定义任务框架（JSON/脚本定义 + 图运行时 + 桥接 + 前置后置 + 同步序号） |
| `docs/MOD_MENU.md` | 模组菜单 `OpenNestModMenu` 设计（模组列表/启停/统一设置中心/统一加载顺序/调试面板 + 加载器来源标记与桥接兼容） |
| `docs/CONFIG.md` | **模组配置文件**（`CoopConfig`：标准 INI / 路径 / 热重载 / 设置项清单 / 新增项步骤 / 双端一致性）——加开关或排障“功能开关了没”必读 |
| `docs/LAN.md` | **局域网联机**（`LanTransport` TCP / `LanDiscovery` UDP 发现 / 身份与认证：SteamID 优先、否则 FakeID 落盘 / 菜单选项卡 / 配置项 / 排障） |
| `docs/LOCALIZATION.md` | **语言键 / 本地化**（外部 `OpenNestCoop.lang.ini` 文案文件 / 键清单 / 热重载 / 加键加语言 / 错误键 `@Key` 约定）——改界面文案必读 |
| `docs/UI_KIT.md` | **原生 UI 库 `OpenNestUIKit` 设计**（独立模组：动态布局引擎 + 基础组件集 + 多级菜单页面栈 + 原生菜单注入多级页面项 + 原生观感主题 + 第三方契约 API）——改 UI 库必读 |
| `docs/UI_KIT_TEST.md` | **UI 库测试模组与 CLI 自动化**（`OpenNestUIKit.Test`：模拟点击/拖拽/断言脚本 + 报告 + 回归步骤）——改 UI 库后回归必读 |
| `docs/UI_KIT_SLICE.md` | **九宫格切片工具与切片定义**（`tools/slice_tool.py` 离线 GUI/CLI + `OpenNestUIKit.slices.ini` 格式 + 库侧采用优先级与热重载）——调按钮/面板边框观感必读 |
| `docs/UI_KIT_API.md` | **UI 库第三方契约**（`OpenNestUIKit.API`：provider/页面/行模型/命名空间/宿主控制/原生入口/聊天层/生命周期/打包规则）——改契约或写第三方页必读；公开仓同内容英文版 `docs/API.md` |

## 文档同步（硬规则，改代码必须同步文档）

⚠️ **任何代码修改，若影响以下任何一项，必须同步更新对应 `docs/` 文档，不得只改代码：**
- 新增/改名/删除同步模块、消息类型（MsgType）、Harmony patch 的实体或方法
- 改变同步机制（事件解耦、权威方、频率/心跳、掩码/快照、防环）
- 新增/改名可交互实体、其路径或同步归属
- 修复/复现/回归了某个问题（更新问题表 + 版本记录）
- 出现新文档主题（新模块/新机制）→ **创建新文档**

### 文档 ↔ 代码映射表（改哪 → 必更哪）

| 代码改动 | 必更文档 |
|---|---|
| 同步模块 / 消息类型 / MsgType / 网络协议 | `docs/ARCHITECTURE.md`（模块清单）、`docs/API.md`（消息协议表）、`docs/DECOUPLING.md`（解耦状态） |
| 关键包保护表（`NetManager.RegisterCriticalType` / Critical·High 优先级） | `docs/API.md`（§3.1）、`docs/ARCHITECTURE.md` |
| 网络负载调控（`Net/NetworkGovernor.cs` / `--nettier`） | `docs/NETWORK_GOVERNOR.md`、`docs/ARCHITECTURE.md` |
| 帧性能诊断（`Core/FrameProfiler.cs` / `Debug/FrameDiagUI.cs` F7） | `docs/FRAME_DIAG.md` |
| 可交互实体（按钮/拉杆/Dial/路径/归属/关键词表） | `docs/INTERACTABLES.md` |
| 中途加入快照 / StateSnapshotSync | `docs/LATE_JOIN_PLAN.md` |
| V2 分层（`SyncV2/`） | `docs/SYNC_V2_DEV.md`、`docs/SYNC_V2_TASKS.md` |
| 玩家化身 / 视觉 provider / 资源 bundle | `docs/OPEN_NEST_CORE*.md`、`docs/PLAYER_BUNDLE_ROUTE.md` |
| 原生 UI / 本地化 / 通知 toast / ESC 菜单 / UGUI 构建（`OpenNestCore.UI` / `IronNestNativeUi`） | `docs/NATIVE_UI.md`、`docs/OPEN_NEST_CORE*.md` |
| 原生 UI 库模组（`src/OpenNestUIKit/`、`src/OpenNestUIKit.API/`、`src/OpenNestUIKit.MelonMod/`：布局引擎/组件/菜单页面栈/原生注入/主题） | `docs/UI_KIT.md` |
| UI 库第三方契约（`src/OpenNestUIKit.API/` 的公开类型、`Menu/UiPageCatalog.cs` 收编逻辑、`samples/` 示例模组） | `docs/UI_KIT_API.md`、`docs/UI_KIT.md` |
| 独立公开仓库发布（版本号/打包/Release/编码坑） | 公开仓 `<UIKit 公开仓目录>\docs\PUBLISH.md`（不在本仓） |
| UI 库测试模组 / CLI 自动化（`src/OpenNestUIKit.Test*`：模拟点击脚本、探针、报告） | `docs/UI_KIT_TEST.md` |
| 九宫格切片（`src/OpenNestUIKit/Theme/UiSlice.cs`、`UiSkin` 定义优先、`tools/slice_tool.py`、`*.slices.ini`） | `docs/UI_KIT_SLICE.md`、`docs/UI_KIT.md` §7.2 |
| 打字机 / 通知 / 任务 | `docs/TELEPRINTER_MISSION.md` |
| 任务系统研究 / Core 自定义任务框架（`OpenNestCore.Tasks` / `OncMissionBridge`） | `docs/TASK_SYSTEM.md`、`docs/CUSTOM_MISSION.md` |
| 着弹 / 炮弹 / 侦察照片 / 反炮兵 | `docs/IMPACT_ASSESSMENT.md` |
| Steam 联机大厅（房间密码/版本核对/握手） | `docs/LOBBY.md` |
| 局域网联机（`Net/LanTransport.cs`、`Net/LanDiscovery.cs`、`Core/Identity.cs`、菜单选项卡） | `docs/LAN.md` |
| 构建 / 部署 / 测试脚本 | `docs/DEVELOPMENT.md` |
| 扩展 API（`RegisterFloat/Module`/`PlayerVisualRegistry`） | `docs/API.md`、`docs/DEVELOPMENT.md`（扩展点总览） |
| 模组菜单 / 加载器来源探测 / 第三方注册 API（`src/OpenNestModMenu/`、`src/OpenNestCore/ModMenu/`） | `docs/MOD_MENU.md` |
| 配置文件 / 设置项 / 同步功能开关（`Core/Config/CoopConfig.cs`、`[Sync]`/`[Interactables]` 键） | `docs/CONFIG.md`（+ 被门控模块的归属文档） |
| 界面文案 / 语言键 / 本地化文件（`Core/Loc/LocFile.cs`、`UI/CoopLoc.cs`、错误与拒绝文案） | `docs/LOCALIZATION.md` |

### 文档质量要求（防过期）

1. **以代码为准**：修订/新增文档前，用 grep/read_file **核对实际代码**（模块名、MsgType、方法名、实体路径），禁止沿用旧表述或凭记忆；文档与代码不一致时，改文档使其符合代码（除非代码本身是 bug 需先修）。
2. **更新记录**：每次修改文档，在头部「更新记录」加一行 `- YYYY-MM-DD <改动摘要>`（格式参照 `docs/INTERACTABLES.md` 头部）。
3. **问题状态**：修复/复现/回归的问题，写入对应文档问题表（如 `INTERACTABLES.md` 第九节），状态标注 ✅（已修/未复现）/ 🔄（进行中/待复测）。
4. **版本记录**：发版/大迭代后更新版本记录表（如 `INTERACTABLES.md` 第十节）。
5. **新主题建文档**：没有对应文档的新模块/机制 → 创建 `docs/<主题>.md`，并在下方 docs/ 索引 + 本映射表登记。
6. **文档间互引**：用相对链接互引（如 `docs/IMPACT_ASSESSMENT.md`），不把整份内容复制进别的文档。

## 关键约定

- **版本号位置**（发版时 5 处同步 bump）：`scripts/package.ps1`、`src/OpenNestCoop/OpenNestCoop.csproj`、`src/OpenNestCoop/Core/NetConfig.cs`、`src/OpenNestCoop/MelonModEntry.cs`、`src/OpenNestCoop.MelonMod/OpenNestCoop.MelonMod.csproj`
- **打包**：`.\scripts\package.ps1`（4 包）；**双端测试**：`.\scripts\dualtest.ps1 -Local`（默认 170ms 延迟 + 50ms 抖动，可 `-Lag 0` 关闭）
- **双平台编译**：BepInEx 版 `src\OpenNestCoop`、MelonLoader 版 `src\OpenNestCoop.MelonMod`（`#if MELONLOADER` + `PlatformUsings.cs` 命名空间适配，如 `using SleepyNodes = Il2CppSleepyNodes;`）
- **同步方案**：默认 V1（`--sync old`），V2 在 `SyncV2/`（`--sync new` 测试版）
- **日志**：主机 G 端 `BepInEx\LogOutput.log`、客机 D 端 `MelonLoader\Latest.log`（本地双端测试直接读这两个，勿依赖 runlog 拷贝）

## 文档更新要求

- 每次任务结束，若引入新的可交互实体/同步模块/问题，**同步更新 `docs/`**（实体加进 `INTERACTABLES.md`、解耦变更更新 `DECOUPLING.md`、新模块建文档）
- 问题状态更新（已修/待修/回归）写进对应文档的问题表
- 发版后更新版本记录表（如 `INTERACTABLES.md` 第十节）
