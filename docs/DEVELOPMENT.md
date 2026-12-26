# 开发文档（Development Guide）

本文件整理原 README 中的开发/技术细节，供开发者参考。

---

## 更新记录

- 2026-12-27（一）：**修实机 bug「主机进任务、客机没有同步进任务」+ 新增 `reenter` 回归场景**：用户本地双开实测时主机进任务（`@m:IronRoad` phase=2）、客机 `TryLoad` 命中任务卡片 `card.ActivateMission()` 没抛异常但游戏没进任务（无 `GenerateMission fired`、`curScene` 一直为空），而 `MissionSync.TryLoadMissionScene` 旧实现只要没抛异常就 `return true` →
  `_lastAppliedScene = '@m:IronRoad'` 被错误置位 → 之后主机每 2s 的保活重发全被 `scene == _lastAppliedScene` 跳过 → 客机永久停在选任务界面。
  **根因**：`Resources.FindObjectsOfTypeAll<MapCard>()` 会返回未激活/待卸载的卡片副本（客机刚 `LoadMainMenu` → `EnterBrowsingMap` 时旧主菜单实例还在卸载），对这类卡片调 `ActivateMission()` 是**静默 no-op**（不抛异常、phase 不变），旧代码把它当成加载成功。
  **修复**（`MissionSync` + `MissionSyncV2` 同步改）：① 命中卡片先按 `gameObject.activeInHierarchy` 排序（激活中的优先）；② 每次 `ActivateMission()` / `StartOperation(campaign)` / `StartOperation(op)` 之后立刻用 `MissionStarted(m, scene, phaseBefore)` 校验（任务标识 `MissionIdentity.MatchesScene` 命中，或 GamePhase 真的从非任务相位变成 `MissionActive(2)`——用 `phaseBefore` 排除"客机本来就在 phase=2"的误判）；③ 没生效就继续试下一张卡片 / 下一条回退（记 `card activate had NO effect ... active=... campaignBound=...`）；④ 全部没生效返回 false，`_lastAppliedScene` 保持为空 → 下一次主机 2s 保活重发自动重试（客机本地**已在**目标任务时仍走 `MatchesScene` 分支直接标记已应用，不会重复激活）。
  **自测**：新增 `--coop-selftest=reenter` 场景——主机进任务 → `MissionManager.LoadMainMenu()` 回主菜单 → 2s 后重开地图并**在 0.75s 内**选卡片再进任务（`_mapSettle` 默认 5s，`reenter` 第二轮调小以模拟玩家快速点击），客机必须在第二轮再次跟进（`PASS reenter.synced`、`VAL reenter.firstId/secondId` 两端一致）；`verify-dualtest.ps1` 对 `reenter` 追加断言客机日志含 `[CoopTest] PASS reenter.synced`；`dualtest.ps1` 对 `reenter` 把 verify 超时放宽到 420s（`CoopSelfTest` 总超时同步放宽），`selftest-all.ps1` 默认场景列表加入 `reenter`（共 9 个）。实机验证：`reenter` 单场景 PASS（两轮均一次成功，日志新增 `ActivateMission started ... phase=2 curScene='MissionBase'` 确认行）、`selftest-all.ps1` 9 场景全 PASS、headless 479 项通过。
- 2026-12-26（八）：**游戏内自测扩到 8 场景（新增 `shell` / `authority` / `snapshot`）**：①`shell`（`ShellSync`：`TurretController.guns[i].artilleryReloadController.cylinderShellSelector` 定位弹舱，主机 `ReplaceAllShells([AP,NULL,AP,APHE,AP,APHE])` → 客机跟随且空槽索引保留 → 客机本地篡改成全 `AP` 不上行、被主机 1.5s 心跳修回；prefab 目录用 `Resources.FindObjectsOfTypeAll<ShellDefinition>().BlueprintPrefab` 解析，场景 `shellPrefabs` 为空时自动 `EnsureInitialized`）；②`authority`（`MissionEventSync`/`SessionAuthority`：客机调 `MissionManager.MarkMissionComplete(false, null)` 被前缀拦下（`HasMissionEnding=False`、phase 仍 2）；客机调 `ReloadCurrentMission()` → `PrepareLocalMissionNavigation` 先 `LeaveSession()`（客机 state=Idle + 日志 `[MissionEvent] guest local navigation`），主机 phase/任务 ID 不变）；③`snapshot`（`StateSnapshotSync` 中途快照：客机改本地实体 `Health`(1→2) → `RequestSnapshot()`（msg 31）→ 主机 `SendSnapshot(mapOnly=true)`（`modules=2`：entity+maptoken）→ 客机 0.4s 内回到主机值，`snap.entity`/`snap.hp` 两端一致）。`verify-dualtest.ps1`：`snapshot` 场景要求主机日志含 `[StateSnapshot] received resend request`、`authority` 场景要求客机日志含 `[MissionEvent] guest local navigation`；`authority` 无跨端 VAL（本地传输不报告客机离开，主机 Roster 仍列出该成员）；修 `verify-dualtest.ps1` 日志基线：加文件 `LastWriteTimeUtc` 判据（同一场景连跑两份几乎相同日志时，长度/尾部锚点相同会被误判"没有新行"→ 现在 mtime 变新且长度 ≤ 基线即视为整份重写）。实机验证：`selftest-all.ps1` 8 场景全 PASS。
- 2026-12-26（七）：**游戏内自测扩到 5 场景 + 一键跑全部**：新增 `token`（`MapTokenSync`：`Draggable Surface` 下自建 `MapToken_CoopSelfTest`，主机非拖拽移动 → 客机跟到同一位置；客机非拖拽本地改写不上行、主机位置不变，覆盖 fork 第一档的"归属"规则）+ `teleprinter`（`TeleprinterSync`：两端 `_currentFullRich` 文本长度 + FNV-1a 哈希一致；客机本地清空 `_currentFullRich`/`_tmp.text` 后被主机 3s 心跳 `EvState` 修回，实测 1.1s 修回）。`verify-dualtest.ps1` 加 `token.*` 容差 ±0.02。新增 `scripts/selftest-all.ps1`（逐个场景起停双开 + 汇总，`-Scenarios`/`-Deploy`/`-NoVerify`，全过退出码 0）。实机验证：`selftest-all.ps1` 五个场景全 PASS（mission 5 VAL / counterbattery 7 / elevation 1 / token 4 / teleprinter 3）。
- 2026-12-26（六）：**游戏内自测首次实机跑通（3 场景全过）**：①`CoopSelfTest` 主机进入任务流程改为玩家真实链路——先等客机进会话（`Net.Roster.Count >= 2`）→ `MainMenuController.OpenCampaignBoard()` → `MainMenuController.OpenMap(CampaignEntry, false)`（绑定 `MapCardManager.Campaign` + `UpdateMapCards`，卡片 `Campaign` 非空）→ 在 `BrowsingMap`（phase=1）停留 5s 让客机 `MissionSync` 跟随 `EnterBrowsingMap` → 选卡 `MapCard.ActivateMission()`（`@m:` 精确匹配）；`FindObjectsOfTypeAll<CampaignEntry>` 需通过 `MainMenuController.Campaigns` 反射获取（`CampaignEntry` 类型非公开）。②`counterbattery` 场景改为自包含：原生任务场景没有反炮兵计时器时（只有带该机制的任务才有），自测运行时创建 `CoopSelfTestTimer`（`CounterBatteryTimer`）+ `CoopSelfTestSpawner`（`CounterBatteryCinematicImpactSpawner`，`impactPrefab`=`CoopSelfTestImpact`，`timer`=自建计时器）。③`scripts/dualtest.ps1`：`Invoke-DualVerify` 不再 `exit (Invoke-DualVerify ...)`（原来把函数输出数组喂给 `exit`，verify 输出被吞且只看得到 `True`），改为函数内 `exit $code`；`Wait-PortOpen` 返回值不再泄漏到输出。④`scripts/verify-dualtest.ps1` 基线改为「长度 + 末 64 字节十六进制锚点」：游戏启动截断 `LogOutput.log`/`Latest.log` 时锚点不匹配即从 0 读全部（原来只比长度，日志变长时会把启动段 marker 跳过）。实机验证：`-Local -SelfTest mission -Verify`（5 VAL）、`counterbattery`（7 VAL）、`elevation`（1 VAL）均 `VERIFY PASS`；`-Local -Verify` 普通模式 PASS；headless 479 项通过。
- 2026-12-26（五）：**游戏本体再更新（Steam build 27094988 → 27455958）核查，无需改代码**：G 盘 BepInEx / `MLLoader` 桥 / D 盘 MelonLoader 三套 interop 均按新程序集重生成；签名级对比相对 12/7 仅移除 `MissionSaveManager.GetCheckpointCandidates(string)`/`GetPath(string)`（模组未引用），所有 patch 目标与反射成员不变；新增成员集中在主菜单（`MainMenuController`/`CampaignNewspaper`）与打孔卡选择器等。验证：11 个工程编译 0 错误、`InteropContractChecks` 双端 67 targets + 59 critical members 通过、headless 479 项通过、双端冒烟日志无新警告且主菜单联机入口注入正常。
- 2026-12-26（四）：新增**游戏内自测驱动** `Core/CoopSelfTest.cs`（`--coop-selftest=<scenario>`）：主机/客机按角色执行真实游戏状态操作并输出 `[CoopTest] START|INFO|PASS|FAIL|VAL key=value|DONE scenario=... pass=N fail=M` 到主日志；`dualtest.ps1 -SelfTest <scenario> -Verify` 透传参数并由 `verify-dualtest.ps1 -ExpectSelfTest` 断言两端无 FAIL、均有 DONE，并比对 `VAL` 键值（数值容差：`cb.total` ±0.01、`cb.remaining` ±3、`elev.*` ±0.5，其余精确）。首批 3 个全自动场景：`mission`（原生任务卡 `@m:` 身份 + `MapImageLoader` 背景地图签名两端一致）、`counterbattery`（`CounterBatteryTimer` Init/Start/Pause/Unpause 原子同步、客机本地 SetTime/Pause/AddTime 被守卫、主机 `SpawnOne` 一次客机复现一次、客机再调 `SpawnOne` 被拦、`PermanentlyStop` 同步）、`elevation`（`__gun/<name>/elevation` 注册 + 主机→客机 17.5° / 客机→主机 33.25° 双向同步）。
- 2026-12-26（三）：**3 个既有 Harmony 偏差清零**：①`TurretController.OnEnable` 在 interop 中不存在（ControlSync 已由场景切换+30s Rescan 兜底）→ 移除该 `TryPatch`；②`TurretController.MoveTurret` 改按 12/7 interop 的 `(Vector3 worldPos, bool dodgeCounterBattery)` 显式签名 patch（prefix/postfix 仍按 `worldPos` 参数名绑定）；③`MissionManager.StartOperation` 两个重载（2 参 / 3 参带 `MissionSaveData`）在 `OncMissionHooks.TryPatch` 中显式分别挂载，不再 `AccessTools.Method` Ambiguous；`OncMissionBridge.TryStartOverride` 对"正在启动中的同一自定义任务"返回 false（放行 `StartNative` 自身的 StartOperation，避免递归），已在运行则仍拦截。`InteropContractChecks` 与 `verify-dualtest.ps1` 移除 3 项白名单，现在任何 Harmony 目标缺失/歧义或 patch 失败都会直接 FAIL（headless 479 项全过）。
- 2026-12-26（二）：新增两类"链到实际客户端"的检查：①headless 检查工程加 `InteropContractChecks`——不启动 Unity，直接用 `System.Reflection.Metadata` 读 `$GameDir\BepInEx\interop` 与 `$ClientGame\MelonLoader\Il2CppAssemblies` 的 `Assembly-CSharp.dll`，校验源码里全部 `TryPatch` / `AccessTools.Method` 目标（类型、方法、显式重载参数）与关键成员契约（`CounterBatterySaveData` / `CaptureMissionState` / `RestoreMissionState` / `rotationPending` / `MissionManager.MarkMission*` 等）；未设置 `GameDir`/`ClientGame` 时跳过。②`scripts/dualtest.ps1 -Verify` 启动后在超时内轮询日志（基线偏移只读新行），由 `scripts/verify-dualtest.ps1` 断言 `[Registry] flushed`、`[CounterBatteryClockSync] registered`、关键 Harmony 已打、主机/客机会话建立、`[NetLagSim] configured`、无 mod 错误/未白名单 patch 失败，输出 `VERIFY PASS/FAIL` 并用退出码返回。
- 2026-12-26：游戏本体 2026-12-07 更新适配（G 端 BepInEx interop 与 D 端 MelonLoader interop 均已按 12/7 游戏重生成，D 端游戏副本已同步到 12/7）：猫/宠物行为迁到新基类 `PetController`（`CatController : PetController`，新增 `FoxController : PetController`；`CatPickUpHandler.ExecutePickUp/ExecuteDrop` 参数改为 `PetController`），`CatSync` / `CatSyncV2` / `HarmonyPatches` 改挂 `PetController.*` 并按 `PetController` 枚举（猫+狐狸都同步）；同时移除 `#if MELONLOADER` 旧 interop 回退（`CounterBatteryClockSync` / `ShellSync` / `OncMissionBridge`）。另修两处 12/7 签名变化：`MissionManager.MarkMissionComplete/Failed` 新增 `(bool, MapEntity)` 重载 → `TryPatch` 支持显式 `parameters`（`HarmonyPatches` + `OncMissionEventHooks`）改挂新重载；`FireMission.MoveMapEntity` 4/6 参 → 5/7 参（末尾 `MapEntity instigator`）。
- 2026-12-26：移植 acsokis fork 第一档 V1 同步修复（`CounterBatteryClockSync` / `MissionIdentity` / `MissionSync` / `ShotSync` / `MapTokenSync` / `ControlSync` / `ShellSync` / `MissionEventSync` / `EntitySync` / `StateSnapshotSync` / `CounterBatterySync` / `M3EnvSync` / `TeleprinterSync` / `HarmonyPatches`）。MelonLoader 旧 interop 缺 `CounterBatterySaveData` / `CaptureMissionState` / `RestoreMissionState` / `rotationPending`；ClientGame 已更新到新游戏版本并重生成 ML interop 后，临时回退已移除、`OncMissionBridge` 恢复 3-arg `StartOperation`。headless 检查工程新增 `MissionIdentity` / `ScoutStateCodec` / `WorldControlCommand` / `GunKeyOrder` / `NetworkGovernor`（丢包率/RTT 基线/档位滞回）/ `NetLagSim`（延迟队列/抖动/单包上限/令牌桶/丢包模拟）/ `DocumentPacketCodec` 校验用例（共 227 项）。
- 2026-11-06：**本机绝对路径与第三方模组名出仓**。csproj 删除 `GameDir`/`ClientGame` 的本机默认值，改由环境变量（`scripts/env.ps1`）或仓库根 `Directory.Build.local.props`（gitignore）提供，缺失时 `Directory.Build.targets` 报 `ONC001`/`ONC002`；`scripts/package.ps1` 不再硬编码回退路径（缺 `$GameDir`/`$ClientGame` 直接抛错）；文档中的 `G:\…`/`D:\…` 改为 `<GameDir(BepInEx)>`/`<GameDir(MelonLoader)>` 占位符。
- 2026-09-12：新增**独立模组 `OpenNestModMenu`**（模组菜单：列表 / 启停 / 统一设置中心 / 统一加载顺序 / 调试面板）——
  工程 `src\OpenNestModMenu`（BepInEx 壳）+ `src\OpenNestModMenu.MelonMod`（ML 壳）+ `src\OpenNestModMenu.API`（第三方契约程序集，纯 .NET）；
  **不依赖 OpenNestCore / OpenNestCoop**（UI/日志基建以「拷入 `Vendor/` + 改独立命名空间」方式复用）。`deploy.ps1` 已接入双端部署。设计与标准见 `docs/MOD_MENU.md`。
- 2026-08-25：`deploy.ps1` 改为**默认双端部署**（BepInEx 版 → G 盘 `BepInEx\plugins\`；MelonLoader 版 → D 盘 `Mods\`+`UserLibs\`），`-BepOnly`/`-MllOnly` 只部署一端；修复 `HarmonyPatches.cs` MLL 端缺 `using Localisation = Il2CppLocalisation;`。
- 2026-08-25 **帧/网络性能优化（日志降级）**：用户反馈帧性能差 + 网络轻微问题。排查日志发现大量**高频诊断日志**用 `CoopRuntime.LogSource?.LogInfo` 直调（不走 CoopLog，无等级过滤/节流，Release 默认 Info 下每次执行字符串格式化+写盘 → 日志 I/O 卡帧；网络 RTT 400-500ms 与帧率低同源——Update 变慢拖长 Ping/Pong 往返）。**修复**：批量把 30+ 处高频诊断日志（`[Net] recv batch`/`[Net] flush`/`[ControlSync] dial-diag/charge-dial/registered/reg`/`[ValueSync] diag`/`[CatSync] host AI state`/`[GunLinkSync] scan`/`[RecordItemSync]/[PunchcardSync] host send`/`[ChargeButtonSync]/[ChargeInventorySync] broadcast`/`[Requisition] powder/points`/`[Teleprinter]` 全套/`[MapMarker] erase` 及 V2 对应）从 `LogInfo` 转 `CoopLog.Debug(key, Func, interval)`——**默认关闭（Release=Info），Func 惰性求值零开销**，需要时命令行开 Debug 级。保留 Info 的关键联机摘要：`MissionSync/MissionSyncV2 host broadcast`（2s 保活）、`NetGovernor UP/DOWN`（1s 分级评估）、`[Net] stats 10s`、会话事件。教训：**诊断日志一律走 CoopLog.Debug（默认关），不得用 LogInfo 直调高频路径**；`CoopLog` 已全局 using（`global using OpenNestCore.Logging`）。
- 2026-08-25 **独立日志系统（ModLog + 路由）**：新增 `OpenNestCore/Logging/ModLog.cs`——**独立文件日志**（StringBuilder 缓冲 + 1s 间隔批量落盘，性能好，不附加主日志/控制台）。`CoopLog.RouteToFile(keyPrefix, file)` 按 key 前缀路由：诊断/联机日志写到 `游戏目录/OpenNestLogs/*.log`（frame.log/net.log/sync.log），**主日志只留会话/错误 → 控制台不刷屏 → 帧性能提升**。`CoopRuntime.InitFileLogs` 注册路由（frame/net./Net./各联机模块前缀→sync）；`CoopBehaviour.Update` 每帧 `ModLog.Flush`。
- 2026-08-25 **帧性能定位与优化（frame.log 取证）**：主机 F9 帧诊断显示 22fps 时 `ControlSync` 每帧 ~21ms（`ValueSync` 每帧遍历 71 绑定调 `IsBusy()`/`GetValue()`——**IL2CPP interop 调用开销大**）+ `TickAll` ~13ms（`PunchcardSync`/`RecordItemSync` 每 0.2s 全场景 `FindObjectsOfType`、`TeleprinterSync` 打印中 0.1s 扫描）+ 其他 ≈46ms/帧 → 帧率 10-30。**修复**：①`ValueSync` 拖拽检测**降频 0.05s** + **跳过无 `IsBusy` 语义的绑定**（IsBusy IL2CPP 调用 20 倍降，释放 settle ~1 帧延迟可接受）；②`PunchcardSync`/`RecordItemSync`/`TeleprinterSync` 加**实例缓存**（`FindObjectsOfType` 从每 tick 移到 `CacheRefreshSec=3s` + 场景 buildIndex 变化刷新——全场景扫描降 ~10-20 倍）。教训：**IL2CPP 下每帧遍历大量绑定调属性/委托开销极大；`FindObjectsOfType` 全场景扫描是 TickAll 大头——一律实例缓存 + 低频刷新**。
- 2026-08-25 **帧性能二轮（ControlSync 仍 350ms/s）**：元凶 = `ValueSync` 低频 tick（0.2s）遍历 71 绑定全量 `GetValue`（IL2CPP 属性访问）。修复：①低频 tick **0.2s→0.5s**（静止/非拖拽控件 GetValue 降 2.5 倍）；②高频 tick（0.033s）用缓存的 **`PrevDragging`**（非每帧 IsBusy）同时处理**正在拖拽的普通控件**——拖拽中控件仍 30Hz 实时跟随（不牺牲交互精度），静止控件 0.5s 低频。
- 2026-08-25 **铁巢位置两端不同步修复**：`PlayerSync` 位置包（普通帧 unreliable + 2s 心跳 reliable）**无 seq**——unreliable 位置帧先发后到覆盖心跳（reliable）权威位置 → 对端铁巢回跳/不同步。修复：`PlayerPos` 加 **seq**（发送端 `_posSeq` 递增，心跳与普通帧共用；接收端按 pid 记录 `_recvSeq` + `IsNewer` 去旧）。包格式变更：`PlayerPos = type, pid, seq(ushort), hb, x, y, z, yaw, moveFwd, moveStrafe, speed`。
- 2026-08-25 **铁巢初始位置对齐**：`PlayerSync.CreateAvatar` 时 `TargetPos` 默认 0,0,0 → 新玩家加入/场景切换后化身（对方铁巢角色）初始在错误位置（直到心跳 2s 才纠正）。修复：①缓存各 pid 最后位置 `_lastKnownPos`（OnPacket 更新，Avatar 创建时用 `TargetPos=缓存` 初始对齐）；②`SyncRoster` 检测到新成员 → `_forcePosSend` 下帧立即发本地位置（不等 0.1s tick/心跳）；③场景 `buildIndex` 变化 → `_forcePosSend`（场景切换后立即广播自己的 spawn 位置）。
- 2026-08-25 **铁巢（炮台）位置同步**：铁巢可移动（大部分固定）——炮弹发射位置/战术地图基于铁巢位置，两端铁巢位置不同 → 炮弹发射位置在地图上不同（且地图实体位置也随之偏，因 `FireMission.ToLocalSpace`/`PositionInRootSpace` 换算基准=铁巢/根空间）。修复：`ControlSync.RegisterTurret` 加 **3 个 ValueSync 位置绑定**（`__turret/posX/Y/Z`，`Get=transform.position`、`Set=ApplyTurretPos`、deadzone 0.05m）——**主机权威（`ClientNoSend`，2026-08-25 修正）**：由主机 `HostTick` 检测位置变化广播，客机只接收应用（避免“谁操作谁权威”导致两端互覆盖震荡）。低频 0.5s 检测 + 2s 心跳对齐。加 **`[TurretPosDiag]` 5s 诊断**（sync.log，ControlSync.Tick）对比两端 TurretController 位置（确认铁巢=TurretController.transform 及同步是否生效）。

## 技术栈

| 组件 | 选型 | 说明 |
|------|------|------|
| 加载器 | BepInEx 6 IL2CPP | 已随游戏安装，内置 HarmonyX + Cpp2IL |
| 传输 | Steamworks `SteamNetworking` P2P | 经典 P2P API，字节数组直发，Steam 中继自动打洞 |
| 大厅 | Steamworks `SteamMatchmaking` | 创建/浏览/加入/邀请 |
| 序列化 | LiteNetLib `NetDataWriter/Reader` | 仅用其可靠二进制序列化 |
| UI | Unity UGUI + TMP（ScreenSpaceOverlay） | 高 sortingOrder（32766），走游戏自身 EventSystem |
| 补丁 | Harmony | 游戏方法挂钩（FireShell/RequestFire/MissionManager/Teleprinter/Cat 等）；`TurretController.HandleInput` 已不再拦截——炮塔控制走 ControlSync 值同步（30Hz HighFreq），谁操作谁权威 |

> 说明：IL2CPP 游戏无法注入 Mirror/Netcode 等需编译进工程的网络库；
> Steamworks 已是游戏的一部分，是最优"轮子"。

---

## 目录结构

```
src/OpenNestCoop/            BepInEx 插件（壳）+ 平台无关核心源码
  Plugin.cs                  BepInEx 入口壳（BasePlugin：注入日志 → CoopRuntime.Startup）
  MelonModEntry.cs           MelonLoader 入口壳（#if MELONLOADER 编译）
  GlobalUsings.cs / PlatformUsings.cs  平台命名空间适配（如 using SleepyNodes = Il2CppSleepyNodes）
  Core/                      CoopRuntime（平台无关核心：Net 全局管理器 + 模块注册）、CoopBehaviour(Update)、NetConfig
  Net/                       NetManager(状态机/EnqueueBatch)、SteamLobby、SteamTransport、NetProtocol(MsgType)、
                             AutoJoin(--autohost/--autojoin/--sync)、LocalTransport、NetLagSim、PlayerSession
  GameSync/                  V1 同步：CoopSyncRegistry / ValueSync / ControlSync / TurretSync / PlayerSync /
                             RecordPlayerSync / ReloadSync / MapSync / MapMarkerSync / 各 ISyncedModule
                             （CoffeeSync/MissionSync/StateSnapshotSync/MissionEventSync/NotificationSync/
                               TeleprinterSync/CounterBatterySync/EntitySync/ReconPhotoSync/CatSync/RecordItemSync/
                               ShellSync/SequenceSync/HatchSync/ButtonClickSync/ArmSync/CylinderActionSync/
                               ChargeInventorySync/ChargeButtonSync/MapTokenSync/GunLinkSync/PunchcardSync/
                               M3EnvSync/RequisitionSync/PurchaseSync）
                             + 玩家化身 provider（AnimatorAvatar/CatCrew/ExternalModel/Humanoid/Default）
  SyncV2/                    V2 分层同步（--sync new）：HostDataLayer / ValueLayer / EventLayer / ButtonLayer
                             + 各模块 V2 版（PlayerSyncV2 / ReloadSyncV2 / ShellSyncV2 / ... / SyncV2Bootstrap）
  Patches/                   HarmonyPatches（开火/装填/任务/打字机/猫等挂钩）
  UI/                        CoopUIManager / CoopMenuUI（UGUI 联机菜单）、CoopLoc（本地化）
  Debug/                     InteractableNameTool（F9 交互名调试）
src/OpenNestCoop.MelonMod/   MelonLoader 版壳（#if MELONLOADER 编译）
src/OpenNestCore/            平台无关核心库（Avatar/IPlayerVisualProvider、AvatarPose、CrewRole、Logging/CoopLog 等）
src/OpenNestModMenu/        模组菜单模组（**独立**；BepInEx 壳 + Core/ + Vendor/ 自带源码副本，见 docs/MOD_MENU.md）
src/OpenNestModMenu.API/    模组菜单第三方契约程序集（纯 .NET，无 Unity/游戏依赖，双端同一份）
src/OpenNestModMenu.MelonMod/ 模组菜单 MelonLoader 版壳（链接 ../OpenNestModMenu 源码，排除 Plugin.cs）
tools/AsmDump/               程序集侦察工具（游戏类型 / Steam API 结构）
scripts/                     package.ps1（打包 4 包）、dualtest.ps1（双端测试）、deploy.ps1（单机 BepInEx 部署）、env.ps1、env.example.ps1
docs/                        API.md（扩展 API 文档）、本文件、SYNC_V2_DEV.md 等
```

> 构建产物与本地私有文件**不随仓库分发**（见 `.gitignore`）。

---

## 构建与部署

### 环境变量（全局变量表）

所有开发环境参数集中在 `scripts/env.ps1`（由 `env.example.ps1` 复制并填写本机路径）：

| 变量 | 含义 |
|------|------|
| `$GameDir` | 游戏安装目录（主机 / BepInEx 打包源） |
| `$ClientGame` | 第二个游戏安装（本地双开客户端 / MelonLoader 打包源）；`deploy.ps1` 的 MLL 端部署目标（`Mods\`+`UserLibs\`） |
| `$SteamAppId` | 2950790 |
| `$BuildConfig` | Release / Debug |
| `$PluginName` | 部署目录名（OpenNestCoop） |
| `$SteamExe` | 游戏可执行名（Iron Nest Heavy Turret Simulator.exe） |
| `$LocalTestPort` / `$LocalTestLagMs` / `$LocalTestLagJitterMs` | dualtest.ps1 -Local 回环端口 / 延迟 / 抖动（默认 170ms + 50ms） |
| `$LobbyFile` | dualtest Steam 模式共享大厅文件 |
| `$BepInEx6Zip` / `$MLLZip` | package.ps1 Standalone 用加载器 zip 路径 |
| `$BepInExDir` / `$GamePluginsDir` | 派生路径（一般无需改） |

`deploy.ps1` / `package.ps1` / `dualtest.ps1` 都会自动点源 `env.ps1`，并把 `$GameDir` / `$ClientGame` 导出为 MSBuild 环境变量，
供各 csproj 的 `$(GameDir)` / `$(ClientGame)` / `$(BepInExDir)` 引用（interop 路径）。

> **仓库内不保存任何本机绝对路径**：csproj 没有 `GameDir` 默认值。直接 `dotnet build`（不经脚本）时需要二选一：
> 1. 先 `. .\scripts\env.ps1`（点源后同进程内构建）；或
> 2. 在**仓库根**建 `Directory.Build.local.props`（已 gitignore），内容为
>    `<Project><PropertyGroup><GameDir>…</GameDir><ClientGame>…</ClientGame></PropertyGroup></Project>`。
>
> 两者都没有时，需要游戏 interop 的工程会在构建前报 `ONC001`（缺 `GameDir`）/ `ONC002`（缺 `ClientGame`），
> 而不是落到“找不到某个 dll”的误导性错误上（实现见仓库根 `Directory.Build.props` / `Directory.Build.targets`）。

### 构建 / 部署 / 打包

```powershell
# 双端快速构建 + 部署（开发迭代用：BepInEx 端 → $GameDir，MelonLoader 端 → $ClientGame）
.\scripts\deploy.ps1
# 只部署 BepInEx 端 / 只部署 MelonLoader 端
.\scripts\deploy.ps1 -BepOnly
.\scripts\deploy.ps1 -MllOnly
# 或手动只构建 BepInEx 版并部署
cd src\OpenNestCoop
dotnet build -c Release -p:DeployToGame=true

# 双平台发布打包：构建 BepInEx + MelonLoader 两版，生成 release/ 下 4 个 zip
#   OpenNestCoop-<ver>-BepInEx-Mod.zip / -MelonLoader-Mod.zip
#   OpenNestCoop-<ver>-BepInEx-Standalone.zip / -MelonLoader-Standalone.zip
.\scripts\package.ps1
```

- `deploy.ps1`（默认双端）：
  - **BepInEx 版**（`src\OpenNestCoop`）→ G 盘 `$GamePluginsDir`（`游戏目录\BepInEx\plugins\`）；
  - **MelonLoader 版**（`src\OpenNestCoop.MelonMod`）→ D 盘 `$ClientGame`：`Mods\OpenNestCoop.MelonMod.dll` + `UserLibs\LiteNetLib.dll / SharpGLTF.Core.dll / SharpGLTF.Runtime.dll`；
  - 两端都同步 `model\player.bundle` 到游戏 `Models\`；`-BepOnly`/`-MllOnly` 只部署一端。
  - **OpenNestModMenu 也随 `deploy.ps1` 双端部署**：BepInEx 版 → `BepInEx\plugins\OpenNestModMenu.dll` + `OpenNestModMenu.API.dll`；
    MLL 版 → `Mods\OpenNestModMenu.MelonMod.dll` + `UserLibs\OpenNestModMenu.API.dll`（由各自 csproj 的 `DeployToGame`/`DeployToMods` 目标完成）。
- `package.ps1`：双平台构建（`src\OpenNestCoop` + `src\OpenNestCoop.MelonMod`）→ staging → 4 个 zip；版本号默认 0.1.9（`-Version` 可覆盖，注意与 5 处版本号同步）。
- ⚠️ MLL 版构建依赖 G 端 `MLLoader`（MelonMod.csproj 的 `MLBase`/`MLCore` 引用 interop）；覆盖 DLL 时需先关闭游戏，否则文件被占用。
- ⚠️ 双平台 `#if MELONLOADER` 坑：MLL 端需 `using Localisation = Il2CppLocalisation;` / `using SleepyNodes = Il2CppSleepyNodes;` 等 interop 别名（`HarmonyPatches.cs` 曾漏 → CS0246）。

---

## 测试步骤

### 本地双端测试（推荐，无需两台电脑/两个 Steam 账号）

```powershell
# 本地回环双开（同一台机器两个游戏安装，不经 Steam；默认模拟 170ms 延迟 + 50ms 抖动）
.\scripts\dualtest.ps1 -Local
# 局域网模式双开（生产同一条代码路径：--lan host / --lan join；主机绑 0.0.0.0）
.\scripts\dualtest.ps1 -Lan                  # 客机连 127.0.0.1:29507（走 0.0.0.0 监听）
.\scripts\dualtest.ps1 -Lan -LanIp 192.168.1.5   # 跨机：只启客机时加 -ClientOnly
# 关闭延迟模拟：加 -Lag 0；覆盖延迟/抖动：-Lag 100 -LagJitter 30
# 只起一端：-HostOnly / -ClientOnly；指定同步方案：-Sync new（两端都传 --sync new）
# 启动后自动校验日志并输出 VERIFY PASS / FAIL（退出码 0 / 1）：
.\scripts\dualtest.ps1 -Local -Verify
.\scripts\dualtest.ps1 -Local -Verify -VerifyTimeoutSec 120
# 游戏内自测（CoopSelfTest）+ 自动校验：mission / counterbattery / elevation / token / teleprinter / shell / authority / snapshot / reenter
.\scripts\dualtest.ps1 -Local -SelfTest mission -Verify
.\scripts\dualtest.ps1 -Local -SelfTest counterbattery -Verify
.\scripts\dualtest.ps1 -Local -SelfTest elevation -Verify
.\scripts\dualtest.ps1 -Local -SelfTest token -Verify
.\scripts\dualtest.ps1 -Local -SelfTest teleprinter -Verify
.\scripts\dualtest.ps1 -Local -SelfTest shell -Verify
.\scripts\dualtest.ps1 -Local -SelfTest authority -Verify
.\scripts\dualtest.ps1 -Local -SelfTest snapshot -Verify
.\scripts\dualtest.ps1 -Local -SelfTest reenter -Verify
# 一次跑完全部场景（逐个起停 + 汇总，全过退出码 0）：
.\scripts\selftest-all.ps1
```

`-Verify` 由 `scripts\verify-dualtest.ps1` 实现：启动前记录日志基线（长度 + 末 64 字节十六进制锚点 + `LastWriteTimeUtc`，
游戏启动截断/重写日志或同一场景连跑两份几乎相同的日志时都能识别并整份当作新日志），只扫描本次新增行；断言
`[Registry] flushed`、`[CounterBatteryClockSync] registered`、关键 Harmony patch（`GunController.RequestFire` /
`CounterBatteryCinematicImpactSpawner.SpawnOne` / `MissionManager.MarkMissionComplete`）、主机会话就绪 + 客机
`received host welcome` + 主机 `new member joined`、启用模拟时的 `[NetLagSim] configured`；出现 mod `Error` 或任何
Harmony patch 失败则 FAIL（3 个更新前既有偏差已修，无白名单）。`-ExpectSelfTest` 时另按场景追加断言：
`snapshot` 需主机日志 `[StateSnapshot] received resend request`，`authority` 需客机日志 `[MissionEvent] guest local navigation`
（且该场景不要求 VAL 对），`reenter` 需客机日志 `[CoopTest] PASS reenter.synced`（主机回主菜单后第二轮再进任务时客机必须跟上）。

### Headless 检查（不启动游戏，含 interop 契约校验）

```powershell
. .\scripts\env.ps1    # 可选：设置 GameDir/ClientGame 后才会启用 interop 契约检查
dotnet run --project tests\MapSnapshotCodec.Checks\MapSnapshotCodec.Checks.csproj
```

- 纯逻辑/编解码/协议/传输/丢包与延迟模拟（`DocumentNetworkChecks` / `LocalTransportChecks` / `GovernorChecks` / `NetLagSimChecks`）不依赖游戏。
- `InteropContractChecks`：读两端真实 interop DLL 元数据，校验源码里全部 `TryPatch` / `AccessTools.Method` 目标与关键成员
  （`CounterBatterySaveData` / `CaptureMissionState` / `RestoreMissionState` / `rotationPending` 等）；未设 `GameDir`/`ClientGame` 时跳过。
- 它只能证明"游戏 API 契约 + 纯逻辑"，不能替代 `dualtest.ps1 -Verify` 的真实进程行为验证。

### 游戏内自测（CoopSelfTest，`--coop-selftest=<scenario>`）

`src/OpenNestCoop/Core/CoopSelfTest.cs` 由 `CoopBehaviour.Update` 驱动（未传参数时零开销）。主机进入任务走玩家真实链路：
等客机进会话（`Net.Roster.Count >= 2`）→ `MainMenuController.OpenCampaignBoard()` → `MainMenuController.OpenMap(CampaignEntry, false)`
（这一步才把 `MapCardManager.Campaign`/`MapCard.Campaign` 绑上，`ActivateMission` 才会生效）→ 停在选任务相位（phase=1）5s 让客机
`MissionSync` 跟随 `EnterBrowsingMap` → 选卡 `MapCard.ActivateMission()`（优先"同 Unity 场景名但不同 MissionID"的卡片，覆盖 `@m:` 精确匹配）；客机由 `MissionSync` 跟随加载。
每步输出 `[CoopTest] PASS/FAIL <name> <detail>`；关键数值用 `[CoopTest] VAL key=value` 输出，由 `verify-dualtest.ps1`
两端比对。`DONE scenario=<name> pass=N fail=M` 表示场景结束。

| 场景 | 主机动作 | 客机动作 | 断言 / VAL |
|---|---|---|---|
| `mission` | 选原生 `MapCard` 并 `ActivateMission()`；等任务场景 + `MapImageLoader` 精灵就绪 | 等 `MissionSync` 跟随加载 | `mission.id` / `mission.scene` / `mission.refScene` / `mission.phase` / `map.images` 两端一致；`PASS mission.ready`、`PASS mission.map-images` |
| `counterbattery` | 关 spawner.Update → `Init(120)`+`StartTimer` → 4s `PauseTimer` → 3s `UnpauseTimer` → `SpawnOne` → `PermanentlyStop` | 等 `IsRunning && >10s` 后调 `SetTime(5)/PauseTimer/AddTime(-30)`（应被守卫）；等生成后自己调 `SpawnOne`（应被拦） | `cb.client-timer-guard`、`cb.total-sync`、`cb.impacts-received`、`cb.client-spawn-guard`、`cb.stopped-sync`；`cb.total/remaining/running/expired/stopped/spawners/impacts` 两端比对 |
| `elevation` | 取 `TurretController.Instance.guns[0]`，确认 `ValueSync.Has("__gun/<name>/elevation")` 后设 `17.5°` | 等到 17.5° 后设 `33.25°` | `elev.registered`（两端）、`elev.host-to-client`、`elev.client-to-host`；`elev.<gun>` 值两端差 ≤0.5 |
| `token` | `Draggable Surface` 下建 `MapToken_CoopSelfTest`（两端同名同路径）→ 移动 `localPosition += (0.05, 0.03, 0)`（非拖拽） | 等位置跟到主机值；再把本地 token 改到 `+(0.20, 0.20, 0)`（非拖拽） | `token.created`、`token.host-to-client`、`token.guest-local-blocked`（客机本地改写不上行、主机位置不变）；`token.name` 精确 + `token.x/y/z` 差 ≤0.02 |
| `teleprinter` | 找 ptype 最小且有文本的打字机，等文本稳定（3s 不变）后保持不动（主机 3s 心跳 `EvState` 持续重发） | 找同款打字机，等文本稳定（2s 不变）→ 本地把 `_currentFullRich`/`_tmp.text` 清空 → 等主机心跳修回 | `tp.found`、`tp.host-settled`、`tp.received`、`tp.heartbeat-repair`；`tp.ptype`/`tp.len`/`tp.sig`（FNV-1a 文本哈希）两端一致 |
| `shell` | 取 `guns[i].artilleryReloadController.cylinderShellSelector`，`ReplaceAllShells([A, NULL, A, B, A, B])`（含空槽，长度 = 原槽数） | 等弹舱跟随到主机布局；再 `ReplaceAllShells(全 A)` 本地篡改（重试到观测到生效） | `shell.found`、`shell.host-layout`（必含 `NULL` 且 != 初始 csv）、`shell.host-unaffected`、`shell.client-follow`、`shell.client-tampered`、`shell.client-restored`；`shell.gun`（`GunController` 路径）/ `shell.slots` / `shell.csv` 两端一致 |
| `authority` | 等 22s，断言 phase 仍 2 且 `CurrentMission.MissionID` 不变 | `MarkMissionComplete(false, null)` → 断言 `HasMissionEnding=False` 且 phase 仍 2；再 `ReloadCurrentMission()` → 断言 `Net.State != Joined` | 本地断言 + 日志断言：客机 `[MissionEvent] guest local navigation`（verify 必查）。**无跨端 VAL**（该场景按设计不比对数值） |
| `snapshot` | 取 `FireMission.Entities` 中 ID 字典序最小的存活实体（`Health > 0`），保持不动 | 取同一实体 → 把 `Health` 改成 `1/2` 另一值（确认生效）→ `StateSnapshotSync.RequestSnapshot()` → 等 `Health` 回到主机值 | `snap.found`、`snap.tampered`、`snap.restored`；`snap.entity` / `snap.hp` 两端一致；verify 另查主机日志 `[StateSnapshot] received resend request` |
| `reenter` | 进任务（`HostMissionPrelude`）→ 25s 后 `MissionManager.LoadMainMenu()` 回主菜单 → 2s 后重开地图（`_mapSettle=0.75s` 快速点卡片）再进任务 | 第一次跟随进任务 → 等离开任务（`phase != 2`）→ 等第二轮**再次**进任务（`phase==2` + 场景就绪 + 任务 ID 非空） | `reenter.host-first`/`reenter.host-second`/`reenter.synced`；`reenter.firstId` / `reenter.secondId` 两端一致；verify 另查客机日志 `[CoopTest] PASS reenter.synced`（回归“主机进任务、客机没同步进任务”） |

> 说明：自测仅覆盖"真实游戏进程里模块接线 + 同步行为"的自动断言；不替代人工看渲染/输入手感。`elevation` 依赖所选任务场景里有
> `TurretController`（找不到时日志打 `FAIL elev.gun-missing`）；`counterbattery` 若任务场景里没有反炮兵计时器/生成器（只有带该机制的任务才有），
> 自测会在两端各建一套同名测试对象（`CoopSelfTestTimer` / `CoopSelfTestSpawner` / `CoopSelfTestImpact`），下游 `CounterBatteryClockSync`、
> `CounterBatterySync`、`HarmonyPatches.PreSpawnOne` 都按 `CounterBatteryTimer.Instance` / `FindObjectsOfType<...>()` 现取，行为等价。
> `token` 若场景里没有 `Draggable Surface` 会自建同名根对象，token 本体也是运行时创建（普通 `GameObject`，`MapTokenSync.IsToken` 按名字含 `MapToken` 判定）；
> `teleprinter` 的客机判定按"文本连续 N 秒不变"而不是 `IsPrinting`（客机打字机可能长期 `IsPrinting=true` 卡在打印中，属已知现象）。
> `shell` 的 prefab 目录来自 `Resources.FindObjectsOfTypeAll<ShellDefinition>().BlueprintPrefab`（场景 `shellPrefabs` 为空时先 `EnsureInitialized()`）；
> `shell` 客机篡改后 0.35s 内观测（主机 1.5s 心跳可能盖掉，最多重试 8 次）；`authority` 用 12/7 interop 的 `(bool, MapEntity)` 重载触发
> `MarkMissionComplete`（旧 `(bool)` 重载无游戏内调用方、未 patch）；`snapshot` 场景若走了 5s 心跳而非快照，verify 的
> `[StateSnapshot] received resend request` 断言会失败。

一次性跑完全部场景（逐个起停双开、输出汇总、全过返回 0）：

```powershell
.\scripts\selftest-all.ps1                 # mission, counterbattery, elevation, token, teleprinter, shell, authority, snapshot, reenter
.\scripts\selftest-all.ps1 -Scenarios mission,snapshot
.\scripts\selftest-all.ps1 -Deploy         # 先双端构建+部署（需要游戏已关闭）
```

**尚未自动覆盖的缺口（按优先级）**：

1. `ShotSync`：炮弹发射参数 / 原生 `startedAt` / 非法弹道拒绝 —— 需要实机真正走一次「装填 → 预备激发 → TriggerFire」，
   目前只有 headless 覆盖不到（`ShotSync.cs` 依赖 Unity 类型，未链入 headless 工程）。
2. `MissionEventSync` 主机→客机方向：主机 `MarkMissionComplete/Failed/ReloadCurrentMission` 广播 → 客机跟随
   （`authority` 只覆盖了客机本地被拦 / 离会）。
3. `MapTokenSync` 玩家拖拽路径（`DraggableItem.IsBeingDragged`、拖拽中实时、释放最终态）；`token` 场景只覆盖
   非拖拽移动 + 客机归属。
4. `M3EnvSync` 新增绑定 `env/power-lever/position`、`env/pressure`、`env/engine/running` 未断言
   （`env/cbattery/*` 已注释，语义由 `counterbattery` 场景覆盖）。
5. `TeleprinterSync` 的逐字揭示/遮罩对齐（`teleprinter` 只断言文本哈希 + 心跳修回）。
6. `MissionSync` 客机已在目标任务时的 skip 分支、自定义任务 `@c:` 路径（`OncMission*` 家族）、`CatSync`/`PetController`、
   `PunchcardSync`/`RequisitionSync`/`PurchaseSync`/`RecordItemSync` 等模块（「主机回主菜单 → 再进任务」的客机跟随已由 `reenter` 覆盖；
   `ActivateMission` 静默 no-op 的**重试**路径只在实机现场才易触发，自测两次运行均一次成功，只能靠 `card activate had NO effect` /
   `ActivateMission started` 日志确认走的是哪条分支）。
7. 真正的中途加入（客机晚于任务开始才入会）；`snapshot` 场景用 `RequestSnapshot()`（msg 31）模拟了地图类快照重发路径。
8. `docs/KNOWN_ISSUES.md` 22 条 🔄 项大多依赖人工观察（方向角 / 装药 / 着弹照片 / 怀表 / 锁止 / Steam FPS），
   需要半自动（截图 + 日志断言）才能纳入自测。
9. 多客户端（>2 人）、LAN / Steam 传输模式未自动跑（当前仅本地回环双开）。

- 主机 G 端日志 `BepInEx\LogOutput.log`、客机 D 端日志 `MelonLoader\Latest.log`（直接读这两个，勿依赖 runlog 拷贝）。
- 本地回环模式下 Steam P2P 被绕过（TCP loopback），可单 Steam 会话双开。
- **局域网模式**（`-Lan`）：主机监听 `0.0.0.0:<端口>`（真实局域网可连），客机 TCP 直连；同 Steam 账号双开时主机自动派生
  唯一身份（`Fake#xxxx`）→ 可正常双开测试；详见 `docs/LAN.md`。首次运行 Windows 防火墙可能弹窗，需允许（专用网络）。

### UI 自检开关（免手点，2026-09-12 新增）

给游戏进程加命令行参数即可自检，结果都落在 `BepInEx\LogOutput.log` / `MelonLoader\Latest.log`：

| 参数 | 作用 | 看什么日志 |
|---|---|---|
| `--lantab` | 菜单打开时**直接选中“局域网联机”选项卡**（免点击） | 面板布局/内容 |
| `--copytest` | 启动时写一次系统剪贴板并回读 | `[Clipboard] self-test set=… via=win32|unity readback='…'` |

```powershell
# 例：自检剪贴板 + 直接看局域网面板（BepInEx 端）
Start-Process "<GameDir(BepInEx)>\Iron Nest Heavy Turret Simulator.exe" `
  -ArgumentList '--copytest','--lantab' -WorkingDirectory "<GameDir(BepInEx)>"
```

面板里点“复制”后的日志为 `[UI] clipboard copy ok=True via=win32 text='192.168.x.x:29507'`；
若 `ok=False` 会在面板显示红字（`ErrCopyFailed`，通常=剪贴板被别的程序占用）。

### Steam 双账号测试（跨机 / 跨账号）

> 所有参与者都必须安装本 mod，并**通过 Steam 启动游戏**（否则 Steam API 不可用）。

1. **主机**：Steam 启动游戏 → 左上角「联机菜单」→ 设置房间名/人数 → 创建房间。
2. **客户端**：另一台电脑/另一个 Steam 账号 → 打开菜单 → 刷新大厅列表 → 加入。
3. 双方互相出现在成员列表；聊天互发；延迟(ms)显示。
4. 主机关闭/离开后，客户端应提示主机已离开并回到大厅。
5. 好友邀请：Steam 好友列表右键 → 邀请加入游戏。

---

## 扩展点总览（详见 docs/API.md）

| 扩展点 | 用途 |
|--------|------|
| `CoopSyncRegistry.RegisterFloat/Int/Bool` | 设备数值状态同步 |
| `CoopSyncRegistry.RegisterModule(ISyncedModule)` | 自定义组件/事件同步 |
| `PlayerVisualRegistry.Register(IPlayerVisualProvider)` | 角色模型/骨架/动画 |

---

## 玩家化身（远端玩家 3D 模型 / 动作）

游戏没有玩家模型（只有 FirstPersonController），远端玩家可视化由 `PlayerSync` + `IPlayerVisualProvider` 提供（V1/V2 都复用 `PlayerVisualRegistry`）。
提供者按优先级选择（`PlayerSync.ResolveProvider`）：

1. **注册的自定义 provider**（`PlayerVisualRegistry.Register`，其他模组注入，位于 `OpenNestCore.Avatar`）。
2. **AnimatorAvatarVisualProvider（方案 A，推荐）**：加载 `player.bundle`（AssetBundle），用 **Unity Animator
   原生引擎**驱动真骨骼动画。bundle 由 `tools/playerbundle/` 离线工程用与游戏相同的 Unity **6000.3.21f1** 打包
   （模型 Rig=Humanoid + Mixamo 动画 + AnimatorController）。运行时只调游戏已含的
   `UnityEngine.AnimationModule` / `AssetBundleModule`，IL2CPP 安全。查找位置：
   `ONC_BUNDLE` env → `<游戏>/Models/player.bundle` → `<游戏>/player.bundle` → 插件目录。
3. **ExternalModelProvider（方案 B）**：SharpGLTF 手搓 SkinnedMeshRenderer + 自采样动画（Soldier.glb = bundle 模型源）。
4. **CatCrewVisualProvider**：克隆游戏猫船员（Unity 真 Animator 动画）——外部模型/猫船员二选一，
   由环境变量 `ONC_PROVIDER` 选择（`soldier` / `cat` / `humanoid`，默认士兵优先、失败回退猫）。
5. **HumanoidVisualProvider（兜底）**：程序化胶囊人 + 程序化走路/待机动画。

调试开关（`Models/oncmodel.txt` 或环境变量 `ONC_MODEL`，优先级：配置 > 环境变量）：`1` 强制模型，`0` 强制骨架；`--local` 本地测试默认骨架。

