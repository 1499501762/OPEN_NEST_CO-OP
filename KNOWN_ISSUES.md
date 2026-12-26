# 已知问题（Known Issues）

> 未修复/待验证问题清单，按优先级分级。更新于各轮测试后。
> **2026-08-23（v0.1.9）**：绝大多数历史问题已解决（见文末「已解决归档」），
> 本节只保留**当前仍待复测/待验证**的项。状态权威来源：`docs/INTERACTABLES.md` 第九节问题表 + 各主题文档。
> **2026-12-27**：新增归档「主机进任务、客机没同步进任务」（`MissionSync` 静默失败误判成功，见 T3 归档）。

## 优先级定义
- **T0 严重**：影响核心玩法（装填/发射/开火），必须优先
- **T1 高**：电源/灯光/动力系统
- **T2 中**：战术地图桌 / 标记 / Token
- **T3 低**：其他（猫、唱片等次要交互）

---

## 一、当前待验证 / 待复测（🔄）

### T0 — 装填 / 发射

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| 方向角拉杆→Gear 动量保持（停下后 0.1° 差异） | 方向角（拉杆控制 Gear 转速） | 已改转速双通道（rotVel 高频 + 角度静止兜底）+ 停止后 `ValueSync.ForceSend("__turret/rotation")` 强制广播 + 角度 set 加 busy 检查 | 🔄 已加停止后强制同步，待复测 |
| 装药实体/拉杆不同步 + 开局误激活 | Charge Rammer / Button Dispencer / ChargeButtonSync | 已移除 Tick 补激活链（激活完全交给 ChargeButtonSync 权威掩码 143）+ 掩码 3s 周期补发 | 🔄 已改，待复测 |
| 着弹/侦察照片偶发多触发 | 着弹（ImpactTracker/ShellVisual）/ 侦察照片 | 开火层正常（2 发）；偶发 `EvaluateImpact` 3 次（第 3 次 5s 后、位置不同）。已建 `docs/IMPACT_ASSESSMENT.md` + ImpactDiag 堆栈诊断 | 🔄 偶发，待继续观察 |

### T1 — 电源 / 灯光 / 动力

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| 怀表时间不同步 | GunStopwatch / GenericTimerSceneSync | 无同步模块，纯本地计算 | 🔄 待 F9 确认怀表实际组件 |

### T2 — 战术地图桌 / 标记 / Token

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| 地图桌三按钮（重置击杀令牌 / 删除所有测量 / 重置标记令牌） | ButtonClickSync | 已改 `OnClickDown` patch（关键词 Reset/Delete/Measure/Kill） | 🔄 待验证是否被捕获 |

### T3 — 其他

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| 仰角锁止（Wheel/Handle Blocker）同步归属 | Interactable | 非 LookAtTarget，不走点击同步，需确认用 Interactable 事件 | 🔄 2026-08-22 新发现 |
| 引擎扳手轮 `.Dial core` 同步归属 | .Dial core（DialInteractable） | 可能已有命中，需确认走哪个同步 | 🔄 2026-08-22 新发现 |
| Starter Chain 事件待查 | .Starter chain parent.001 | 与 Trigger Chain 相同非必须同步，但需找引擎启动/重启事件 | 🔄 2026-08-22 新发现 |
| 任务内容随机种子两端一致 | MissionSync | 主机广播 seed（`_hostSeed` 稳定不漂移），客机 `useFixedSeed` | 🔄 待验证目标位置/数量/照片不再漂移 |
| 任务过渡事件（完成/失败/重载/回菜单） | MissionEventSync（MsgType=130） | Harmony patch MissionManager 6 方法 → 主机权威广播 → 对端执行（防环） | 🔄 待验证两端一致 |
| 发射台 Switch 事件同步被吞 | ButtonClickSync | pending 队列同 id 去重合并 + 超时丢弃日志 + toggle 型不合并丢弃 + 单 toggler SetBool 对齐 | 🔄 待验证 |
| SaftySwitch 安全开关同步 | SaftySwitch (N) | `ShouldTrack` 移除 GetActive 检查 + Keywords 加 `Safty` + 单 toggler SetBool 对齐 | 🔄 待验证 |
| 玩家化身朝向（body vs 名字标签） | PlayerSync / DefaultPlayerVisualProvider | 化身用 `pose.Yaw`，名字标签独立 billboard | 🔄 待验证 |
| 自动加入时暂停游戏 | AutoJoin / CoopBehaviour | 加入期间 `RequestGlobalPause`，成功/失败 `ReleaseGlobalPause` | 🔄 待验证 |
| 补给/征用点显示同步 | RequisitionSync | 弹药/发射药/库存/购买已同步；**征用点 interop 只读**（`req/points` 主机只读广播，客机界面点数不更新） | 🔄 需专门设计（写回 AntiTamper 或客机本地执行购买） |

### UI / ModMenu 右栏（2026-09-13）

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| **右侧块没有固定最大尺寸，把外面的块撑开了** | `src/OpenNestModMenu/UI/UIKitIntegration.cs` | 右栏内容（详情/设置/诊断）直接摊进右栏子流，`Columns` 行高由内容决定（诊断页 50+ 行）→ 整页/窗口被顶高（`page.Size(1180,700)` 只是首选尺寸，拦不住）。修：右栏内容包进固定 470 高的内嵌 `List`（`mm.right`，与左栏同高） | ✅ 已修并实测（`zones` 出现 `mm.right-viewport/mm.right-scrollbar`，窗口仍 1180x700） |
| **诊断页没有点击复制** | 同上 + 新增 `Core/Clipboard.cs` | 顶部/底部各加一个「复制全部」→ `CopyDiag` 直接读 `UiPageDef.Rows` 拼纯文本进剪贴板（剥 TMP 标签、跳过按钮行、带模组标识与时间戳）。剪贴板走 **Win32 主路径**（`GUIUtility.systemCopyBuffer` 在 IL2CPP 下不可靠） | ✅ 已实测：`Get-Clipboard` 拿到 8 个分组的完整纯文本诊断 |
| （观察项）切页签后 `zones` 残留一批 `[hidden]` 旧热区 | UIKit 页面重建 | `HitTop` 会跳过（`activeInHierarchy=false`）⇒ 不误点，但反复切页会累积；属页面重建时的热区回收 | 🔄 待处理（低优先） |

### UI / 悬浮聊天层（2026-09-13）

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| **Chat 左侧框没有聊天记录**（列表里有行数却一条看不见） | `UiList.ApplyLayout` + `UiChatOverlay.SetExpanded` | 两处根因：① `ApplyLayout` 里 `SetRect(Content, …, ContentHeight)` 用的是**上一轮** `ContentHeight`，`ClearRows()` 归零后写下去的是 **0 高内容区** → `RectMask2D` 把行整片裁掉；固定尺寸宿主（浮窗宽度不变）下 `MaybeRelayout` 直接 return ⇒ 永不收敛。② `SetExpanded` 把 `sizeDelta.x` 写成**绝对宽** `PanelW-16`，而列表是水平拉伸 anchor ⇒ 实际宽 = 父宽 + 324，居中 pivot 把内容推到面板边界外。修：高度算完后再落定一次；宽度写相对增减 `-16` + 改高后立即 `ApplyLayout()` | ✅ 已修并实机验证（`chat-list rows=6 … 可见行=6#1~#6`，截图 `shots\chat collapsed.png`） |
| **失去聚焦（收起）态背景不够透明** | `UiChatOverlay` | `_inputBg = _panelBg`（同一个 Image）：`SetExpanded` 末尾那次“输入框色”赋值把面板 alpha 覆盖成不透明（收起态本应 `0.34`）。修：删掉共享，输入框背景由 `UiTextInput` 自管 | ✅ 已修并实测（`面板背景alpha=0.34` 收起 / `0.94` 展开，两张截图） |
| **Chat 失去焦点后无法与菜单交互；滚动不在最底、滚轮不生效、无法点击** | `UiPointerRouter` + `UiChatOverlay` | ① **真因（滚轮/点击）= 指针路由没开**：`UiPointerRouter.Tick` 首行 `if (!Active) return;`，而 `Activate()` 只在菜单/原生页打开时调 ⇒ 菜单关着时浮窗热区全死。② “点浮窗展开”热区覆盖整块且后登记=优先 ⇒ 抢菜单/列表的点击。③ 展开把视口 160→116（可滚 593.4），偏移仍停在 549.4。④ `Clear()` 只销毁画布、**从不注销热区** ⇒ 反复进出会话累积死热区。修：浮窗存活时 `Tick` 兵底 `Activate()`；`chat-open` 在菜单打开/展开时禁用；改高后 `ScrollBy(MaxFloat)`；`Clear()` 先 `Remove` 再 Destroy | ✅ 已修并实机验证（收起态滚轮 `发给 'chat-list-viewport'` 549.4→423.4；`tap:chat-open`→`展开=True`；展开态 `593.4/593.4`（在底）；菜单打开时 `展开热区=禁用`） |
| **Chat 聚焦再失焦后菜单组件全部点不动**（用户：“Chat 聚焦在失去聚焦之后就会导致菜单组件都没法接受点击”） | `UiInputGuard`（`_textRc` 泄漏） | **真因**：聚焦打字时临时压住外部 `GraphicRaycaster`（**实测 60 个**），而 `SetTextCapture(false)` / `Restore()` / `EnsureReleasedWhenIdle()` 三处**都没还原它们**，`_textRc` 只增不减 ⇒ 游戏自己的射线器**永久 disabled**，游戏 UI（ESC 菜单/原生菜单）再也接不到点击。修：新增 `RestoreTextRaycasters()` 在三处调用 + 纳入空闲残留判定；探针新增 `聚焦临时压住射线器=N` | ✅ 已修并实测（聚焦后 `60` → 失焦后 `0`） |
| （复盘）上一轮“穿透拦截无残留”结论**方法不够** | 同上 | 当时只看了 `widgetprobe` 的“游戏输入模块 启用/停用”（那两项本来就正常），没看没被探针覆盖的 `_textRc` ⇒ 误判“不复现”。教训：**探针没覆盖到的东西等于没验证** | ✅ 已补探针并更正结论 |

### 性能 / 帧率

| 问题 | 归属 | 分析 | 状态 |
|---|---|---|---|
| **创建 Steam 大厅后主机掉到个位数 FPS**（间歇性；本地模式不掉；菜单关掉仍卡；只报主机） | `NetManager` / `SteamLobby` / `UIKitIntegration` | 2026-09-13 定位：`frame.log` 实测 `Steam.Probe` 8–14 ms/s（每帧 2 次 Steam IPC）、`ControlSync` 35–39 ms/s、菜单整页重建；静态复核排除了每帧重注册/自播/每帧 `SetLobbyData`/`BlockerSync`（3s 缓存）。已落 3 处修复：① `SteamLobby.HostSteamId` 由“每次读都调 `GetLobbyOwner`”改为缓存（进/退房 + 房主变更时失效）；② 联机菜单刷新改 **0.6s 节流 + 状态指纹去重 + 非当前页跳过**；③ `Steam.Probe` 降频 2Hz。**修后复跑未复现**：稳态 `fps=105–109 avg=9.2ms worst=19ms`，`Steam.Probe`/`UiKitRefresh` 均掉出榜单（<2.47 ms/s） | 🔄 已修，2026-09-13 复跑未复现；待长时间使用确认（诊断手法见 `docs/FRAME_DIAG.md` §三.5） |

### 自定义任务（CSM）— 结算 / 床交互（2026-08-30 调试归档）

> **结论**：自定义任务完成后的**原生结算/床交互仍未打通**（用户判定"还是不行"后归档停止）。
> 已排查根因、应用两版修复（见下），但**未最终验证有效**；`examples/csm_selftest` + 本会话代码已提交 `348d3b1`。

| 问题 | 归属 | 根因分析（已排查） | 状态 |
|---|---|---|---|
| Core 格式任务完成后**无原生结算界面**（EndOfMissionUIController 不弹） | `OncMissionBridge.TryNativeReturn` | 早期方案"设 `CurrentMissionState.Complete=true` 等玩家上床"**无效**——程序集里无独立 Bed 组件，"床"是原生引擎任务完成后的结束交互；Core 导出图的原生引擎驱动不可靠（停在 n2）。docs §D2 定案：完成时构造原生上下文（`CurrentOperation`/`CurrentMission`）+ 调 `MarkMissionComplete/Failed(true)` 触发结算界面 | 🔄 已改 D2 方案（0.8s 后触发），未验证 |
| 原生格式任务（StartNative）**图不推进**（`current=(no state)`、打字机/床不活） | `OncMissionBridge.StartNative` | 用 **2-arg StartOperation**（无 checkpoint）→ 不触发 `StartMissionRuntime` → 原生引擎不驱动图；`graph.Run()` 建的执行线**下一帧被重置为 no state**（日志：`after Run() state=n2` → `current=(no state)` 持续） | 🔄 已改 3-arg `StartOperation + checkpoint`，未验证 |
| n8 打字机无输出（Core 任务） | 任务时序 | Core runtime 已 DONE n8 但原生打字机未打印——原生图停在 n2 未推进到 n8；任务完成太快被结算中断 | 🔄 随上图推进修复待验证 |
| 任务场景选择 | 任务 JSON `SceneName` | 用户确认 `Mission Chill` 为进阶空壳场景（曾黑屏）；`MissionBase` 为完整场景；`csm_native/01_01_defend` 用 Mission Chill | 🔄 待确认 3-arg StartOperation 是否生成内容 |

> **调试备忘**：日志 `OpenNestLogs/mission.log`（ModLog 启动清空）；验证 DLL 需 **UTF16** 搜索（IL2CPP 字符串 UTF8 搜不到）；`graph.Run()` 建执行线需 `StartMissionRuntime` 持续驱动才持久。

> ⚠️ **部署提醒**：游戏运行中无法覆盖 DLL——需关闭游戏后部署双端。
> `ReloadSync` 消息格式（idx + stateIndex + charges），**两端必须同版本 dll**。

---

## 二、已解决归档（✅，2026-08-23 前累计）

> 以下问题均已确认解决/用户确认正常，保留一行归档；详细根因与方案见 `docs/` 各主题文档。

### 联机菜单 / 聊天 / 输入（T3）
- ✅ **中文输入（真汉字）**：原生 Win32 IME P/Invoke（`ImmGetCompositionStringW` GCS_RESULTSTR 读 OS 提交真汉字，主通道）+ `GCS_COMPSTR` 组合判定 + 首字符缓冲（消闪烁/重复）—— 不再依赖被 IL2CPP 破坏的 Unity 输入管线。→ `docs/LOBBY.md`
- ✅ **通用输入框 `CoopInputBox`**（普通类，非 MonoBehaviour——IL2CPP 泛型 AddComponent 崩）：值/密码掩码/占位/光标/聚焦/提交回调，房间名(1)/密码(2)/弹窗(3) 复用。→ `docs/LOBBY.md`
- ✅ 聊天框接入真汉字 + 首字母不重复 + 空格确认不误触回车 + 退格长按自动重复（0.45s 起每 0.06s）+ 候选窗定位到输入框旁
- ✅ 踢人/封禁（MsgType=32 + `_banned`）、Steam 邀请 overlay、回车呼出聊天、聊天面板独立驱动（不受 `_menuOpen` 门控）
- ✅ 角色徽章/本地化走语言键；版本+加载器标识独立行右对齐（不挡邀请/离开按钮）

### T0 — 装填 / 发射
- ✅ 装填状态跳步/不同步：纯事件驱动（`LookAtTarget.OnClickDown` + `OnChargeButtonPressed`/`OnLoadChargesPressed` patch），不写 currentStateIndex
- ✅ 装药拉杆/塞装药：事件链转发 + 对端模拟点击按钮
- ✅ 仰角锁止拉杆（Arm Left/Right）：`ArmSync`（MsgType=140 事件解耦，不依赖按钮 active）
- ✅ 切换弹药种类：`ShellSync`（MsgType=109，主机权威弹舱 csv + 1.5s 心跳）
- ✅ 第一发直接装填、推弹头字节错位、装填状态回拉（事件驱动）、选药量差 1（删强制覆盖 currentSelectedCharges）

### T1 — 电源 / 灯光 / 动力
- ✅ 主电源拉杆：`ButtonClickSync`（Switch 关键词）+ `M3EnvSync` engine/running
- ✅ 开局停电：`env/*` 全部 `ClientNoSend=true`（主机权威，client 只接收不上行）
- ✅ 多人失焦暂停：patch `PauseManager.OnApplicationFocus` + `PauseOnFocusLoss=false` + `runInBackground=true`

### T2 — 地图桌 / 标记 / Token
- ✅ **铁巢（TurretController）位置同步**（v0.2.0）：主机权威 patch `MoveTurret`/`SetTurretLocation`（MsgType=146）——铁巢坐标两端一致 → 追踪器轨迹 / 炮弹落点 / 打字机 `[GRID <turret>]` 一致。→ `docs/INTERACTABLES.md`
- ✅ **追踪器（Map Table_ Shell Trajectory display）**（v0.2.0）：铁巢位置同步后本地轨迹自然一致，移除独立 144 同步（TrajectoryDisplaySync）
- ✅ **铁巢 Token 开局错位**（v0.2.0）：铁巢 token 是可拖拽标记需同步，但开局 forceFull 全量跳过（游戏摆位两端同 seed 天然一致），只有玩家拖拽才广播——不再把"未摆位/摆位中"位置广播覆盖对端开局状态
- ✅ MapToken 拖动 / T/F/S1-10 / 位置同步（编号+路径组合区分同名、首全量对齐+变化广播）
- ✅ 铁巢 Token / 杀伤范围标盘、Token 初始位置错位（首全量对齐）
- ✅ 地图标记擦除同步（MapMarkerSync 107 标志字节 + `DetectLocalErase` + `_applyingRemove` 防环）
- ✅ 免虚拟机双开自动联机（`AutoJoin` + 本地回环 `--local` + `dualtest.ps1 -Local`）

### T3 — 其他
- ✅ 猫同步 v2/v3（主机 AI 权威决策软同步 + 交互事件 133 + 活动类型/动画同步 + `NavMeshAgent.Warp` 硬同步 + 抱起放下）—— 用户 2026-08-11 确认全部正常
- ✅ **主机进任务、客机没同步进任务**（2026-12-27，v0.2.1-Alpha-5 后实机发现）：客机 `MissionSync.TryLoadMissionScene` 命中 `MapCard` 后 `ActivateMission()` 静默 no-op（`FindObjectsOfTypeAll` 返回未激活/待卸载副本）却被判定成功 → `_lastAppliedScene` 置位 → 主机 2s 保活重发全被跳过；现改为「激活中的卡片优先 + 调用后 `MissionStarted()` 校验 + 未生效继续试回退/等保活重试」，并加 `--coop-selftest=reenter` 回归场景。→ `docs/DEVELOPMENT.md` 更新记录 2026-12-27（一）
- ✅ 仰角拉杆被 GunElevationLink 锁定（T3-2）、弹道计算机响声（`NoHeartbeat` 跳过 Charge/Pressure 心跳）
- ✅ 方向角/仰角曲柄：只同步 Lever/Gear 值 + 事件（用户拍板抛弃状态插值，T3-5）
- ✅ 方向角不同步：改同步 `DesiredRotation`（有界角度）+ 补 `current.Add(rotId)`（T3-6）
- ✅ 楼梯盖板手柄卡住（HatchSync 双向查找 + toggle 状态轮询 135 校正回弹）
- ✅ 打字机通知灯（即时 `BroadcastNotificationLights` + 主机权威单向，T3-8b）
- ✅ 打字机内容/位置/打字针/指示灯（TeleprinterSync 134 + reveal mask + 反射兜底）—— 用户确认全部正常
- ✅ 主机卡顿（日志刷屏降频 + 扫描周期放宽，T3-11）
- ✅ 人物临时模型朝向（移除 180 翻转，T4-3）
- ✅ 任务内容随机种子漂移（MissionSync `_hostSeed` 稳定，T4-2）
- ✅ 补给/征用（T4-1）：弹药（ShellSync）、发射药选择（ReloadSync）、发射药库存（RequisitionSync）、购买事件（PurchaseSync 132 主机权威 + 幂等去重）—— 征用点显示仍待验证（见上）
- ✅ 发射台 Switch 状态跳变（主机权威 + 事件/数值分离，消息 110 ev 字节）

### 性能 / 架构（2026-08-13~15）
- ✅ 主机卡顿/FPS 下降：`CoopLog` 日志门面（等级过滤 + 按 key 节流）+ ControlSync Rescan 守卫/降频 + ValueSync Dictionary + EntitySync 聚合发送（56 包/s→2 包/s）+ 节流日志
- ✅ EntitySync 缺实体补齐（客户端 FireMission.CreateMapEntity + Register + 节流 5s/实体）
- ✅ V1 死代码清理（该注释的注释保留）；V1 默认方案回归通过

---

## 诊断日志 / 部署提醒
- `ButtonClickSync` 检测 = **`LookAtTarget.OnClickDown` patch**（统一点击/拉杆）+ `OnChargeButtonPressed`/`OnLoadChargesPressed` patch；`OnLocalClick`/`BroadcastClick` 已加 try/catch
- 转盘（Dial）读取源：**小写 `accumulatedValue`**（大写 `AccumulatedValue` IL2CPP 读 0）
- 装填：**纯事件驱动**（OnClickDown + powder），**不写 currentStateIndex**（写索引触发游戏状态机自动推进）
- 名字调试工具：**默认开启**（准星对准可交互物品显示名字+路径+组件）
- `ReloadSync` 消息格式（idx + stateIndex + charges），**两端必须同版本 dll**
- 反编译工具 `scripts/interopdump/` 与 `ref/` 下闭源模组**不进 git 仓库**（含代码注释中的相关提及，已中性化）
- 版本号发版 5 处同步 bump（`scripts/package.ps1` / 两个 csproj / `NetConfig.cs` / `MelonModEntry.cs`）
