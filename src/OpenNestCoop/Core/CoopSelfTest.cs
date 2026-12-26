using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using OpenNestCoop.GameSync;
using OpenNestCoop.Net;
using UnityEngine;

namespace OpenNestCoop.Core;

/// <summary>
/// 游戏内自测驱动（`--coop-selftest=&lt;scenario&gt;`）：host / client 各自执行真实游戏状态操作并输出
/// `[CoopTest] START|INFO|PASS|FAIL|VAL key=value|DONE scenario=... pass=N fail=M` 行；
/// `scripts/verify-dualtest.ps1` 收集两端主日志，断言无 FAIL、有 DONE，并按容差比对两端 VAL 键值。
///
/// 场景：
/// - `mission`：任务按 `@m:&lt;MissionID&gt;` 精确匹配 + 两端背景地图（MapImageLoader sprite）一致；
/// - `counterbattery`：反炮兵计时器原子同步（Init/Start/Pause/Unpause/Stop）+ 客机本地计时守卫 +
///   主机 SpawnOne 一次、客机复现一次、客机再调 SpawnOne 被拦；
/// - `elevation`：炮管仰角直连绑定 `__gun/&lt;name&gt;/elevation` 主机→客机、客机→主机双向同步；
/// - `token`：地图令牌（`Draggable Surface` 下单 token）主机→客机位置同步 + 客机未拖拽的本地改写不上行（归属）；
/// - `teleprinter`：打字机文本两端一致 + 客机本地清空后被主机 3s 心跳（EvState 重发）修回；
/// - `shell`：弹舱（CylinderShellSelector）主机权威：主机改弹舱（含空槽）→ 客机跟随且槽位索引保留；
///   客机本地篡改不上行，等主机 1.5s 心跳修回；
/// - `authority`：客机本地任务结果/导航守卫：客机 `MarkMissionComplete` 被拦（任务不结束）、
///   客机 `ReloadCurrentMission` 先 `LeaveSession()` 且主机任务不受影响；
/// - `snapshot`：中途快照（StateSnapshotSync）：客机本地改实体血量 → `RequestSnapshot()`（msg 31）→
///   主机回地图类快照 → 客机血量被快照修回主机值；
/// - `reenter`：主机进任务 → 回主菜单 → 2s 内重新选卡片进任务，客机必须跟着进任务（回归
///   “主机进任务、客机没同步进任务”：客机刚到选任务界面时 `MapCard.ActivateMission()` 会静默 no-op）。
///
/// 仅命令行显式开启时运行，正常启动零开销。
/// </summary>
public static class CoopSelfTest
{
    private const float OverallTimeoutSec = 240f;
    private const float CbTimerTotalSec = 120f;
    private const float HostElevationDeg = 17.5f;
    private const float ClientElevationDeg = 33.25f;

    private static bool _init, _done;
    private static string _scenario = "";
    private static int _phase, _pass, _fail;
    private static float _startAt, _phaseAt, _mapReadyAt;
    private static bool? _hostCache;

    // mission prelude / scenario state
    private static MapCard _card;
    private static string _targetId = "", _targetScene = "", _targetCard = "";
    private static bool _ambiguous, _enteredBrowsing, _openedMap, _fallbackStart, _loggedOpenMap, _sessionLogged;
    private static int _mStep;
    private static float _mStepAt, _browsingAt;
    /// <summary>打开地图后的等待秒数（默认 5s 稳妥；`reenter` 第二轮改小以模拟玩家 2s 内快速点卡片）。</summary>
    private static float _mapSettle = 5f;

    // counter-battery scenario state
    private static CounterBatteryTimer _timer;
    private static CounterBatteryCinematicImpactSpawner _spawner;
    private static GameObject _impactPrefab;
    private static int _spawnerCount, _baseImpacts = -1, _afterSpawn = -1;
    private static bool _spawnerOff, _createdObjects;

    // elevation scenario state
    private static GunController _gun;
    private static string _gunName = "", _elevBinding = "", _elevValKey = "";

    // map-token scenario state
    private static Transform _tokenT;
    private static string _tokenName = "";
    private static Vector3 _tokenBase;
    private static readonly Vector3 TokenHostDelta = new Vector3(0.05f, 0.03f, 0f);
    private static readonly Vector3 TokenGuestDelta = new Vector3(0.20f, 0.20f, 0f);

    // teleprinter scenario state
    private static Teleprinter _tp;
    private static int _tpPtype = -1;
    private static string _tpText = "", _tpSeen = "";
    private static float _tpIdleAt, _tpBlankAt, _tpSeenAt;

    // shell scenario state
    private static CylinderShellSelector _cyl;
    private static string _shellGunKey = "", _shellBaseCsv = "", _shellHostCsv = "", _shellClientCsv = "", _shellSeenCsv = "";
    private static GameObject _shellPrefabA, _shellPrefabB;
    private static float _shellSeenAt;
    private static int _shellSlots;

    // authority scenario state
    private static string _authMissionId = "";

    // snapshot scenario state
    private static MapEntity _snapEnt;
    private static string _snapId = "";
    private static int _snapHp = -1;

    public static bool Active => !string.IsNullOrEmpty(AutoJoin.SelfTestScenario);

    public static void Tick(float dt)
    {
        if (_done || !Active) return;
        float now = Time.realtimeSinceStartup;
        try
        {
            if (!_init) Initialize(now);
            if (_done) return;
            var net = CoopRuntime.Net;
            if (net == null) return;
            bool? host = DetectHost();
            if (host == null) return;
            if (now - _startAt > (_scenario == "reenter" ? 420f : OverallTimeoutSec))
            {
                Fail("timeout", $"scenario={_scenario} phase={_phase}");
                Finish();
                return;
            }
            switch (_scenario)
            {
                case "mission": if (host.Value) TickMissionHost(now); else TickMissionClient(now); break;
                case "counterbattery": if (host.Value) TickCounterBatteryHost(now); else TickCounterBatteryClient(now); break;
                case "elevation": if (host.Value) TickElevationHost(now); else TickElevationClient(now); break;
                case "token": if (host.Value) TickTokenHost(now); else TickTokenClient(now); break;
                case "teleprinter": if (host.Value) TickTeleprinterHost(now); else TickTeleprinterClient(now); break;
                case "shell": if (host.Value) TickShellHost(now); else TickShellClient(now); break;
                case "authority": if (host.Value) TickAuthorityHost(now); else TickAuthorityClient(now); break;
                case "snapshot": if (host.Value) TickSnapshotHost(now); else TickSnapshotClient(now); break;
                case "reenter": if (host.Value) TickReenterHost(now); else TickReenterClient(now); break;
                default: Fail("unknown-scenario", _scenario); Finish(); break;
            }
        }
        catch (Exception ex)
        {
            Fail("exception", ex.GetType().Name + ": " + ex.Message);
            Finish();
        }
    }

    private static void Initialize(float now)
    {
        _init = true;
        _scenario = NormalizeScenario(AutoJoin.SelfTestScenario);
        _startAt = now;
        _phaseAt = now;
        Log($"START scenario={_scenario}");
    }

    private static string NormalizeScenario(string s)
    {
        switch ((s ?? "").Trim().ToLowerInvariant())
        {
            case "cb":
            case "counter-battery":
            case "counter_battery": return "counterbattery";
            case "elev":
            case "elevation-gun": return "elevation";
            case "missions": return "mission";
            case "tokens":
            case "maptoken": return "token";
            case "tp":
            case "printer": return "teleprinter";
            case "shells":
            case "magazine": return "shell";
            case "nav":
            case "outcome": return "authority";
            case "snap": return "snapshot";
            case "rejoin":
            case "roundtrip": return "reenter";
            default: return (s ?? "").Trim().ToLowerInvariant();
        }
    }

    private static bool? DetectHost()
    {
        if (_hostCache.HasValue) return _hostCache;
        bool wantHost = AutoJoin.WantHost || AutoJoin.WantLocalHost || AutoJoin.WantLanHost;
        bool wantClient = AutoJoin.WantJoin || AutoJoin.WantLocalJoin || AutoJoin.WantLanJoin;
        if (wantHost && !wantClient) return (_hostCache = true).Value;
        if (wantClient && !wantHost) return (_hostCache = false).Value;
        var net = CoopRuntime.Net;
        if (net != null && (net.State == SessionState.Hosting || net.State == SessionState.Joined))
            return (_hostCache = net.IsHost).Value;
        return null;
    }

    // ---------------- logging ----------------

    private static void Log(string msg) => CoopRuntime.LogSource?.LogInfo("[CoopTest] " + msg);
    private static void Info(string msg) => Log("INFO " + msg);
    private static void Pass(string name, string detail = "")
    {
        _pass++;
        Log(detail.Length > 0 ? "PASS " + name + " " + detail : "PASS " + name);
    }
    private static void Fail(string name, string detail = "")
    {
        _fail++;
        Log(detail.Length > 0 ? "FAIL " + name + " " + detail : "FAIL " + name);
    }
    private static void Val(string key, string value) => Log("VAL " + key + "=" + (value ?? ""));
    private static void Val(string key, int value) => Log("VAL " + key + "=" + value.ToString(CultureInfo.InvariantCulture));
    private static void Val(string key, float value) => Log("VAL " + key + "=" + F(value));
    private static void Val(string key, bool value) => Log("VAL " + key + "=" + (value ? "true" : "false"));

    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static void Finish()
    {
        if (_done) return;
        _done = true;
        try { if (_spawnerOff && _spawner != null) { _spawner.enabled = true; _spawnerOff = false; } } catch { }
        Log($"DONE scenario={_scenario} pass={_pass} fail={_fail}");
    }

    private static void NextPhase(float now)
    {
        _phase++;
        _phaseAt = now;
        _mapReadyAt = 0f;
    }

    // ---------------- session / mission helpers ----------------

    private static bool IsHostSession()
    {
        var n = CoopRuntime.Net;
        return n != null && n.IsHost && n.State == SessionState.Hosting;
    }

    private static bool IsClientSession()
    {
        var n = CoopRuntime.Net;
        return n != null && !n.IsHost && n.State == SessionState.Joined;
    }

    private static MissionManager MM()
    {
        try { return MissionManager.Instance; } catch { return null; }
    }

    private static int MissionPhase()
    {
        try { var mm = MM(); return mm == null ? -1 : (int)mm.CurrentPhase; } catch { return -1; }
    }

    private static string CurrentMissionId()
    {
        try { var mm = MM(); return mm != null && mm.CurrentMission != null ? (mm.CurrentMission.MissionID ?? "") : ""; } catch { return ""; }
    }

    private static bool MissionSceneReady()
    {
        try { return MM()?.CurrentMission != null && TurretController.Instance != null; } catch { return false; }
    }

    private static string CardTitle(MapCard card)
    {
        try { return card.Text_Title != null ? (card.Text_Title.text ?? "") : ""; } catch { return ""; }
    }

    private static string CardScene(MapCard card)
    {
        try
        {
            var m = card != null ? card.Mission : null;
            if (m == null) return "";
            var sr = m.SceneReference;
            return sr != null ? (sr.sceneName ?? "") : "";
        }
        catch { return ""; }
    }

    private static bool PickMissionCard()
    {
        try
        {
            var cards = new List<MapCard>();
            void AddCards(IEnumerable<MapCard> src)
            {
                if (src == null) return;
                foreach (var c in src) { if (c != null && !cards.Contains(c)) cards.Add(c); }
            }
            try
            {
                var mgrs = Resources.FindObjectsOfTypeAll<MapCardManager>();
                if (mgrs != null && mgrs.Length > 0)
                {
                    var live = GetProp(mgrs[0], "MapCards");
                    if (live is System.Collections.IEnumerable en)
                    {
                        foreach (var o in en) { if (o is MapCard mc) AddCards(new[] { mc }); }
                    }
                }
            }
            catch { }
            try { AddCards(Resources.FindObjectsOfTypeAll<MapCard>()); } catch { }
            if (cards.Count == 0) return false;

            var candidates = new List<MapCard>();
            var sceneIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var c in cards)
            {
                if (c == null || c.Mission == null) continue;
                string id = "";
                try { id = c.Mission.MissionID ?? ""; } catch { }
                if (id.Length == 0) continue;
                candidates.Add(c);
                string scene = CardScene(c);
                if (scene.Length == 0) continue;
                if (!sceneIds.TryGetValue(scene, out var set)) sceneIds[scene] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(id);
            }
            if (candidates.Count == 0) return false;

            int bound = 0;
            foreach (var c in candidates)
            {
                if (GetProp(c, "Campaign") != null) bound++;
                if (_scenario != "counterbattery") continue;
                string cid = "";
                try { cid = c.Mission.MissionID ?? ""; } catch { }
                Info($"mission card '{CardTitle(c)}' id='{cid}' scene='{CardScene(c)}' bound={GetProp(c, "Campaign") != null}");
            }

            bool IsAmbiguous(MapCard c)
            {
                string scene = CardScene(c);
                return scene.Length > 0 && sceneIds.TryGetValue(scene, out var set) && set.Count >= 2;
            }
            bool IsBound(MapCard c) => GetProp(c, "Campaign") != null;

            MapCard pick = null;
            bool ambiguous = false;
            foreach (var c in candidates) { if (IsAmbiguous(c) && IsBound(c)) { pick = c; ambiguous = true; break; } }
            if (pick == null) foreach (var c in candidates) { if (IsAmbiguous(c)) { pick = c; ambiguous = true; break; } }
            if (pick == null) foreach (var c in candidates) { if (IsBound(c)) { pick = c; break; } }
            if (pick == null) pick = candidates[0];

            _card = pick;
            _targetId = pick.Mission.MissionID ?? "";
            _targetScene = CardScene(pick);
            _targetCard = CardTitle(pick);
            _ambiguous = ambiguous;
            bool hasCampaign = IsBound(pick);
            Info($"mission pick card='{_targetCard}' id='{_targetId}' scene='{_targetScene}' ambiguousScene={ambiguous} candidates={candidates.Count} bound={bound} campaign={hasCampaign}");
            return true;
        }
        catch (Exception ex) { Info("PickMissionCard error: " + ex.Message); return false; }
    }

    private static void HostFallbackStart()
    {
        try
        {
            var mm = MM();
            if (mm == null || _card == null || _card.Campaign == null) { Info("mission fallback StartOperation skipped"); return; }
            mm.StartOperation(_card.Campaign, _card.Mission);
            Info("mission fallback StartOperation called");
        }
        catch (Exception ex) { Info("mission fallback StartOperation error: " + ex.Message); }
    }

    private static MainMenuController MainMenu()
    {
        try
        {
            var arr = Resources.FindObjectsOfTypeAll<MainMenuController>();
            return arr != null && arr.Length > 0 ? arr[0] : null;
        }
        catch { return null; }
    }

    private static object FindCampaignEntryObject(MainMenuController mmc)
    {
        try
        {
            var t = mmc.GetType();
            var p = t.GetProperty("Campaigns");
            if (p == null) { Info("mission Campaigns property missing"); return null; }
            var val = p.GetValue(mmc, null);
            var list = new List<object>();
            if (val is System.Collections.IEnumerable en)
            {
                foreach (var o in en) { if (o != null) list.Add(o); }
            }
            Info("mission Campaigns count=" + list.Count);
            foreach (var o in list)
            {
                bool hasOp = false;
                try
                {
                    var op = o.GetType().GetProperty("Operation");
                    hasOp = op != null && op.GetValue(o, null) != null;
                }
                catch { }
                if (hasOp) return o;
            }
            var ap = t.GetProperty("activeCampaign");
            if (ap != null) { var a = ap.GetValue(mmc, null); if (a != null) return a; }
            return list.Count > 0 ? list[0] : null;
        }
        catch (Exception ex) { Info("FindCampaignEntry error: " + ex.Message); return null; }
    }

    private static void TryOpenCampaignMap()
    {
        var mmc = MainMenu();
        if (mmc == null) { Info("mission main-menu controller missing"); return; }
        MethodInfo openMap = null;
        try { openMap = mmc.GetType().GetMethod("OpenMap"); } catch { }
        if (openMap == null) { Info("mission OpenMap method missing"); return; }
        var ps = openMap.GetParameters();
        string sig = ps.Length.ToString();
        for (int i = 0; i < ps.Length; i++) sig += " " + ps[i].ParameterType.Name;
        Info("mission OpenMap params=" + sig);
        var entry = FindCampaignEntryObject(mmc);
        Info("mission campaignEntry=" + (entry != null));
        if (entry == null || ps.Length != 2) return;
        try
        {
            openMap.Invoke(mmc, new object[] { entry, false });
            Info("mission OpenMap called");
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException ?? ex;
            Info("mission OpenMap invoke error: " + inner.GetType().Name + ": " + inner.Message);
        }
    }

    private static object GetProp(object o, string name)
    {
        try
        {
            if (o == null) return null;
            var p = o.GetType().GetProperty(name);
            return p != null ? p.GetValue(o, null) : null;
        }
        catch { return null; }
    }

    private static int CountEnumerable(object v)
    {
        if (v == null) return -1;
        if (v is System.Collections.IEnumerable en)
        {
            int n = 0;
            foreach (var _ in en) n++;
            return n;
        }
        try
        {
            var p = v.GetType().GetProperty("Count");
            if (p != null) return Convert.ToInt32(p.GetValue(v, null));
        }
        catch { }
        return -1;
    }

    private static void LogMapDiagnostics()
    {
        var mmc = MainMenu();
        string state = "?";
        var act = GetProp(mmc, "state");
        if (act != null) state = act.ToString();
        bool activeCampaign = GetProp(mmc, "activeCampaign") != null;
        int mgrCount = 0; bool mgrCampaign = false; int mgrCards = -1;
        try
        {
            var mgrs = Resources.FindObjectsOfTypeAll<MapCardManager>();
            mgrCount = mgrs != null ? mgrs.Length : 0;
            if (mgrs != null && mgrs.Length > 0)
            {
                mgrCampaign = GetProp(mgrs[0], "Campaign") != null;
                mgrCards = CountEnumerable(GetProp(mgrs[0], "MapCards"));
            }
        }
        catch { }
        Info($"mission diag phase={MissionPhase()} menuState={state} activeCampaign={activeCampaign} cardMgrs={mgrCount} mgrCampaign={mgrCampaign} mgrCards={mgrCards}");
    }

    /// <summary>Host prelude: wait hosting → open campaign map (MainMenuController.OpenMap) → pick native MapCard → ActivateMission → wait mission scene + turret ready.</summary>
    private static bool HostMissionPrelude(float now)
    {
        switch (_mStep)
        {
            case 0:
                if (!IsHostSession()) return false;
                if (!_sessionLogged) { _sessionLogged = true; Info("session hosting"); }
                if (_mStepAt <= 0f) _mStepAt = now;
                int roster = 0;
                try { roster = CoopRuntime.Net.Roster != null ? CoopRuntime.Net.Roster.Count : 0; } catch { }
                if (roster >= 2)
                {
                    Info("mission client joined roster=" + roster);
                    _mStep = 1; _mStepAt = now;
                }
                else if (now - _mStepAt > 60f)
                {
                    Info("mission roster-timeout roster=" + roster + " (continue)");
                    _mStep = 1; _mStepAt = now;
                }
                return false;
            case 1: // open the campaign map (board + map), settle, then pick a native MapCard and activate it
                if (!_enteredBrowsing)
                {
                    _enteredBrowsing = true;
                    var mmc0 = MainMenu();
                    if (mmc0 != null)
                    {
                        try
                        {
                            var ob = mmc0.GetType().GetMethod("OpenCampaignBoard");
                            if (ob != null) { ob.Invoke(mmc0, null); Info("mission OpenCampaignBoard called"); }
                        }
                        catch (Exception ex) { Info("OpenCampaignBoard error: " + (ex.InnerException ?? ex).Message); }
                    }
                    _mStepAt = now;
                    return false;
                }
                if (MissionPhase() == 1 && _browsingAt <= 0f) { _browsingAt = now; Info("mission phase=1 (board)"); }
                if (now - _mStepAt < 1.5f) return false;
                if (!_openedMap)
                {
                    _openedMap = true;
                    try { TryOpenCampaignMap(); }
                    catch (Exception ex) { Info("TryOpenCampaignMap error: " + ex.Message); }
                    _mStepAt = now;
                    return false;
                }
                if (MissionPhase() == 1 && _browsingAt <= 0f) { _browsingAt = now; Info("mission phase=1 (map)"); }
                if (now - _mStepAt < _mapSettle) return false;
                if (!_loggedOpenMap)
                {
                    _loggedOpenMap = true;
                    LogMapDiagnostics();
                }
                if (!PickMissionCard())
                {
                    if (now - _mStepAt > 20f) { Fail("mission.no-cards", "MapCard resources empty"); Finish(); }
                    return false;
                }
                try { _card.ActivateMission(); Info("mission ActivateMission called phase=" + MissionPhase()); }
                catch (Exception ex) { Info("mission ActivateMission error: " + ex.Message); }
                _mStep = 2;
                _mStepAt = now;
                return false;
            case 2:
                if (MissionPhase() == 2 && CurrentMissionId() == _targetId && TurretController.Instance != null)
                {
                    Pass("mission.ready", "id=" + _targetId);
                    _mStep = 3;
                    return true;
                }
                if (now - _mStepAt > 8f && !_fallbackStart)
                {
                    _fallbackStart = true;
                    Info($"mission waiting cur='{CurrentMissionId()}' phase={MissionPhase()}");
                    HostFallbackStart();
                }
                if (now - _mStepAt > 75f)
                {
                    Fail("mission.load-timeout", $"target='{_targetId}' cur='{CurrentMissionId()}' phase={MissionPhase()}");
                    Finish();
                }
                return false;
            default:
                return true;
        }
    }

    private static bool ClientWaitMission(float now)
    {
        if (IsClientSession() && MissionSceneReady() && CurrentMissionId().Length > 0)
        {
            Pass("mission.synced", "id=" + CurrentMissionId());
            return true;
        }
        if (IsClientSession() && now - _phaseAt > 130f)
        {
            Fail("mission.sync-timeout", $"cur='{CurrentMissionId()}' phase={MissionPhase()}");
            Finish();
        }
        return false;
    }

    // ---------------- map background (MapImageLoader) ----------------

    private static bool MapImagesReady()
    {
        try
        {
            var loaders = UnityEngine.Object.FindObjectsOfType<MapImageLoader>(true);
            if (loaders == null) return false;
            for (int i = 0; i < loaders.Length; i++)
            {
                var l = loaders[i];
                if (l == null) continue;
                try { if (l.Image_Map != null && l.Image_Map.sprite != null) return true; } catch { }
            }
            return false;
        }
        catch { return false; }
    }

    private static string MapImageSignature()
    {
        try
        {
            var loaders = UnityEngine.Object.FindObjectsOfType<MapImageLoader>(true);
            var parts = new List<string>();
            if (loaders != null)
            {
                for (int i = 0; i < loaders.Length; i++)
                {
                    var l = loaders[i];
                    if (l == null) continue;
                    string type = "";
                    string path = "";
                    string sprite = "";
                    try { type = l.ImageType.ToString(); } catch { }
                    try { path = l.resourcePath ?? ""; } catch { }
                    try { if (l.Image_Map != null && l.Image_Map.sprite != null) sprite = l.Image_Map.sprite.name ?? ""; } catch { }
                    if (type.Length == 0 && path.Length == 0 && sprite.Length == 0) continue;
                    parts.Add(type + "|" + path + "|" + sprite);
                }
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }
        catch { return ""; }
    }

    private static bool WaitMapImages(float now, float timeout)
    {
        bool ready = MapImagesReady();
        if (ready && _mapReadyAt <= 0f) _mapReadyAt = now;
        if (ready && now - _mapReadyAt >= 2.5f)
        {
            Pass("mission.map-images", "bytes=" + MapImageSignature().Length);
            CollectMissionVals();
            return true;
        }
        if (now - _phaseAt >= timeout)
        {
            Fail("mission.map-images-timeout", "spriteLoaded=" + ready);
            CollectMissionVals();
            return true;
        }
        return false;
    }

    private static void CollectMissionVals()
    {
        var mm = MM();
        string id = "", scene = "", refScene = "";
        try
        {
            var cm = mm != null ? mm.CurrentMission : null;
            if (cm != null)
            {
                id = cm.MissionID ?? "";
                var sr = cm.SceneReference;
                if (sr != null) refScene = sr.sceneName ?? "";
            }
            if (mm != null) scene = mm.CurrentMissionSceneName ?? "";
        }
        catch { }
        Val("mission.id", id);
        Val("mission.scene", scene);
        Val("mission.refScene", refScene);
        Val("mission.phase", MissionPhase());
        Val("map.images", MapImageSignature());
    }

    // ---------------- scenario: mission ----------------

    private static void TickMissionHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (WaitMapImages(now, 30f)) NextPhase(now);
                break;
            case 2:
                if (now - _phaseAt >= 10f) Finish();
                break;
        }
    }

    private static void TickMissionClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (WaitMapImages(now, 30f)) NextPhase(now);
                break;
            case 2:
                if (now - _phaseAt >= 4f) Finish();
                break;
        }
    }

    // ---------------- scenario: counterbattery ----------------

    private static bool FindCounterBatteryObjects()
    {
        try
        {
            if (_timer == null)
            {
                _timer = CounterBatteryTimer.Instance;
                if (_timer == null)
                {
                    var inactive = UnityEngine.Object.FindObjectsOfType<CounterBatteryTimer>(true);
                    int cnt = inactive != null ? inactive.Length : 0;
                    if (cnt > 0) { _timer = inactive[0]; Info($"cb timer taken from inactive scan ({cnt})"); }
                }
            }
            if (_spawner == null)
            {
                var active = UnityEngine.Object.FindObjectsOfType<CounterBatteryCinematicImpactSpawner>();
                var all = UnityEngine.Object.FindObjectsOfType<CounterBatteryCinematicImpactSpawner>(true);
                _spawnerCount = active != null ? active.Length : 0;
                int allCount = all != null ? all.Length : 0;
                if (_spawnerCount > 0) _spawner = active[0];
                else if (allCount > 0) { _spawner = all[0]; _spawnerCount = allCount; }
                if (_spawner != null) Info($"cb spawner active={_spawnerCount} all={allCount} prefab='{PrefabName()}' parentFlag={_spawner.parentSpawnedImpactsToThis}");
            }
            return _timer != null && _spawner != null;
        }
        catch { return false; }
    }

    private static string PrefabName()
    {
        try { return _spawner != null && _spawner.impactPrefab != null ? (_spawner.impactPrefab.name ?? "") : ""; } catch { return ""; }
    }

    /// <summary>当前任务场景没有反炮兵计时器/生成器时（只有带该机制的任务才有），自测自行创建同名的测试
    /// CounterBatteryTimer + CounterBatteryCinematicImpactSpawner + impact prefab，让同步/VAL 语义仍可断言。</summary>
    private static bool EnsureCounterBatteryObjects()
    {
        if (_createdObjects) return _timer != null && _spawner != null;
        _createdObjects = true;
        try
        {
            if (_timer == null)
            {
                var go = new GameObject("CoopSelfTestTimer");
                _timer = go.AddComponent<CounterBatteryTimer>();
                try { _timer.verbose = false; } catch { }
                Info("cb timer created (runtime)");
            }
            if (_spawner == null)
            {
                var prefab = new GameObject("CoopSelfTestImpact");
                _impactPrefab = prefab;
                var sgo = new GameObject("CoopSelfTestSpawner");
                _spawner = sgo.AddComponent<CounterBatteryCinematicImpactSpawner>();
                try { _spawner.impactPrefab = prefab; } catch (Exception ex) { Info("cb set impactPrefab error: " + ex.Message); }
                try { _spawner.timer = _timer; } catch (Exception ex) { Info("cb set timer error: " + ex.Message); }
                try { _spawner.verbose = false; } catch { }
                _spawnerCount = 1;
                Info($"cb spawner created (runtime) prefab='{PrefabName()}'");
            }
            return _timer != null && _spawner != null;
        }
        catch (Exception ex) { Info("cb create error: " + ex.Message); return false; }
    }

    private static bool TryDisableSpawner()
    {
        if (_spawner == null) return false;
        try { _spawner.enabled = false; _spawnerOff = true; return true; }
        catch (Exception ex) { Info("spawner disable error: " + ex.Message); return false; }
    }

    private static int CountSpawnedImpacts()
    {
        try
        {
            if (_spawner == null) return -1;
            string prefabName = PrefabName();
            if (prefabName.Length == 0) return -1;
            int count = 0;
            var transforms = UnityEngine.Object.FindObjectsOfType<Transform>(true);
            if (transforms == null) return -1;
            for (int i = 0; i < transforms.Length; i++)
            {
                var t = transforms[i];
                if (t == null) continue;
                string n = t.name ?? "";
                if (n.Length == 0) continue;
                if (n == prefabName || n.StartsWith(prefabName + "(", StringComparison.Ordinal) || n.StartsWith(prefabName + " (", StringComparison.Ordinal))
                    count++;
            }
            return count;
        }
        catch { return -1; }
    }

    private static void TryTimer(Action action, string name)
    {
        try { action(); Info("cb " + name + " called"); }
        catch (Exception ex) { Info("cb " + name + " error: " + ex.Message); }
    }

    private static string CbState()
    {
        if (_timer == null) return "timer=null";
        try
        {
            return $"total={F(_timer.totalDurationSeconds)} rem={F(_timer.TimeRemaining)} running={_timer.IsRunning} expired={_timer.IsExpired} stopped={_timer.IsPermanentlyStopped}";
        }
        catch { return "timer=err"; }
    }

    private static void CollectCounterBatteryVals()
    {
        if (_timer == null) return;
        Val("cb.total", _timer.totalDurationSeconds);
        Val("cb.remaining", _timer.TimeRemaining);
        Val("cb.running", _timer.IsRunning);
        Val("cb.expired", _timer.IsExpired);
        Val("cb.stopped", _timer.IsPermanentlyStopped);
        Val("cb.spawners", _spawnerCount);
        Val("cb.impacts", CountSpawnedImpacts());
    }

    private static void TickCounterBatteryHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                bool hostFound = FindCounterBatteryObjects();
                if (!hostFound && now - _phaseAt > 5f) hostFound = EnsureCounterBatteryObjects();
                if (hostFound)
                {
                    TryDisableSpawner();
                    _baseImpacts = CountSpawnedImpacts();
                    Info($"cb host objects base={_baseImpacts} {CbState()}");
                    Pass("cb.objects-found", "spawners=" + _spawnerCount + " prefab=" + PrefabName());
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f)
                {
                    Fail("cb.objects-missing", $"timer={_timer != null} spawners={_spawnerCount} mission='{_targetId}' card='{_targetCard}'");
                    Finish();
                }
                break;
            case 2:
                try { _timer.Init(CbTimerTotalSec); Info("cb host Init called"); _timer.StartTimer(); Info("cb host StartTimer called"); }
                catch (Exception ex) { Fail("cb.timer-start", ex.Message); Finish(); break; }
                NextPhase(now);
                break;
            case 3:
                if (now - _phaseAt >= 4f) { TryTimer(() => _timer.PauseTimer(), "PauseTimer"); NextPhase(now); }
                break;
            case 4:
                if (now - _phaseAt >= 3f) { TryTimer(() => _timer.UnpauseTimer(), "UnpauseTimer"); NextPhase(now); }
                break;
            case 5:
                if (now - _phaseAt >= 3.5f)
                {
                    if (_timer.IsRunning && !_timer.IsExpired && !_timer.IsPermanentlyStopped)
                        Pass("cb.host-running", CbState());
                    else Fail("cb.host-running", CbState());
                    NextPhase(now);
                }
                break;
            case 6:
                try { _spawner.SpawnOne(_timer); Info("cb host SpawnOne called"); }
                catch (Exception ex) { Info("cb host SpawnOne error: " + ex.Message); }
                NextPhase(now);
                break;
            case 7:
                if (now - _phaseAt >= 3f)
                {
                    _afterSpawn = CountSpawnedImpacts();
                    if (_baseImpacts >= 0 && _afterSpawn > _baseImpacts)
                        Pass("cb.host-spawned", $"base={_baseImpacts} after={_afterSpawn}");
                    else
                        Fail("cb.host-spawned", $"base={_baseImpacts} after={_afterSpawn} prefab='{PrefabName()}'");
                    NextPhase(now);
                }
                break;
            case 8:
                TryTimer(() => _timer.PermanentlyStop(), "PermanentlyStop");
                NextPhase(now);
                break;
            case 9:
                if (now - _phaseAt >= 3f)
                {
                    if (_timer.IsPermanentlyStopped && !_timer.IsRunning) Pass("cb.host-stopped", CbState());
                    else Fail("cb.host-stopped", CbState());
                    CollectCounterBatteryVals();
                    NextPhase(now);
                }
                break;
            case 10:
                if (now - _phaseAt >= 12f) Finish();
                break;
        }
    }

    private static void TickCounterBatteryClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                bool clientFound = FindCounterBatteryObjects();
                if (!clientFound && now - _phaseAt > 5f) clientFound = EnsureCounterBatteryObjects();
                if (clientFound)
                {
                    TryDisableSpawner();
                    _baseImpacts = CountSpawnedImpacts();
                    Info($"cb client objects base={_baseImpacts} {CbState()}");
                    Pass("cb.objects-found", "spawners=" + _spawnerCount + " prefab=" + PrefabName());
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f)
                {
                    Fail("cb.objects-missing", $"timer={_timer != null} spawners={_spawnerCount} mission='{_targetId}' card='{_targetCard}'");
                    Finish();
                }
                break;
            case 2:
                if (_timer.IsRunning && _timer.TimeRemaining > 10f)
                {
                    float before = _timer.TimeRemaining;
                    try { _timer.SetTime(5f); } catch { }
                    try { _timer.PauseTimer(); } catch { }
                    try { _timer.AddTime(-30f); } catch { }
                    bool blocked = _timer.IsRunning && _timer.TimeRemaining > 10f;
                    if (blocked) Pass("cb.client-timer-guard", $"before={F(before)} after={F(_timer.TimeRemaining)}");
                    else Fail("cb.client-timer-guard", $"before={F(before)} {CbState()}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 120f) { Fail("cb.running-timeout", CbState()); Finish(); }
                break;
            case 3:
                if (Math.Abs(_timer.totalDurationSeconds - CbTimerTotalSec) < 0.5f)
                {
                    Pass("cb.total-sync", "total=" + F(_timer.totalDurationSeconds));
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f) { Fail("cb.total-sync", "total=" + F(_timer.totalDurationSeconds)); Finish(); }
                break;
            case 4:
                if (_baseImpacts >= 0 && CountSpawnedImpacts() > _baseImpacts)
                {
                    _afterSpawn = CountSpawnedImpacts();
                    Pass("cb.impacts-received", $"base={_baseImpacts} after={_afterSpawn}");
                    try { if (_spawner != null) { _spawner.SpawnOne(_timer); Info("cb client SpawnOne attempted (expect blocked)"); } }
                    catch (Exception ex) { Info("cb client SpawnOne call error: " + ex.Message); }
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f) { Fail("cb.impacts-timeout", $"base={_baseImpacts} now={CountSpawnedImpacts()}"); Finish(); }
                break;
            case 5:
                if (now - _phaseAt >= 1.5f)
                {
                    int count = CountSpawnedImpacts();
                    if (count == _afterSpawn) Pass("cb.client-spawn-guard", "count=" + count);
                    else Fail("cb.client-spawn-guard", $"before={_afterSpawn} after={count}");
                    NextPhase(now);
                }
                break;
            case 6:
                if (_timer.IsPermanentlyStopped)
                {
                    Pass("cb.stopped-sync", CbState());
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 120f) { Fail("cb.stopped-timeout", CbState()); Finish(); }
                break;
            case 7:
                if (now - _phaseAt >= 2f) { CollectCounterBatteryVals(); NextPhase(now); }
                break;
            case 8:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: elevation ----------------

    private static string SanitizeKey(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (char c in name ?? "")
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
            sb.Append(ok ? c : '_');
        }
        return sb.Length > 0 ? sb.ToString() : "gun";
    }

    private static bool FindElevationGun()
    {
        try
        {
            var tt = TurretController.Instance;
            if (tt == null || tt.guns == null || tt.guns.Count == 0) return false;
            var g = tt.guns[0];
            if (g == null) return false;
            string nm = g.name ?? "";
            if (nm.Length == 0) nm = "gun0";
            _gun = g;
            _gunName = nm;
            _elevBinding = "__gun/" + nm + "/elevation";
            _elevValKey = "elev." + SanitizeKey(nm);
            return true;
        }
        catch { return false; }
    }

    private static void TickElevationHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (FindElevationGun())
                {
                    Info($"elev gun='{_gunName}' binding='{_elevBinding}' desired={F(_gun.DesiredElevationAngle)}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f) { Fail("elev.gun-missing", ""); Finish(); }
                break;
            case 2:
                if (!ValueSync.Has(_elevBinding)) ControlSync.ForceRescanNow();
                if (ValueSync.Has(_elevBinding)) { Pass("elev.registered", "host " + _elevBinding); NextPhase(now); break; }
                if (now - _phaseAt > 45f) { Fail("elev.not-registered", "host " + _elevBinding); Finish(); }
                break;
            case 3:
                try { _gun.SetDesiredElevation(HostElevationDeg); Info($"elev host SetDesiredElevation({F(HostElevationDeg)})"); }
                catch (Exception ex) { Info("elev host set error: " + ex.Message); }
                NextPhase(now);
                break;
            case 4:
                if (Math.Abs(_gun.DesiredElevationAngle - ClientElevationDeg) < 0.5f)
                {
                    Pass("elev.client-to-host", "angle=" + F(_gun.DesiredElevationAngle));
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f) { Fail("elev.client-to-host-timeout", "angle=" + F(_gun.DesiredElevationAngle)); Finish(); }
                break;
            case 5:
                if (now - _phaseAt >= 2f) { Val(_elevValKey, _gun.DesiredElevationAngle); NextPhase(now); }
                break;
            case 6:
                if (now - _phaseAt >= 3f) Finish();
                break;
        }
    }

    private static void TickElevationClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (FindElevationGun())
                {
                    Info($"elev gun='{_gunName}' binding='{_elevBinding}' desired={F(_gun.DesiredElevationAngle)}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f) { Fail("elev.gun-missing", ""); Finish(); }
                break;
            case 2:
                if (!ValueSync.Has(_elevBinding)) ControlSync.ForceRescanNow();
                if (ValueSync.Has(_elevBinding)) { Pass("elev.registered", "client " + _elevBinding); NextPhase(now); break; }
                if (now - _phaseAt > 90f) { Fail("elev.not-registered", "client " + _elevBinding); Finish(); }
                break;
            case 3:
                if (Math.Abs(_gun.DesiredElevationAngle - HostElevationDeg) < 0.5f)
                {
                    Pass("elev.host-to-client", "angle=" + F(_gun.DesiredElevationAngle));
                    try { _gun.SetDesiredElevation(ClientElevationDeg); Info($"elev client SetDesiredElevation({F(ClientElevationDeg)})"); }
                    catch (Exception ex) { Info("elev client set error: " + ex.Message); }
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 120f) { Fail("elev.host-to-client-timeout", "angle=" + F(_gun.DesiredElevationAngle)); Finish(); }
                break;
            case 4:
                if (now - _phaseAt >= 3f) { Val(_elevValKey, _gun.DesiredElevationAngle); NextPhase(now); }
                break;
            case 5:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: token (MapTokenSync) ----------------

    /// <summary>在 "Draggable Surface" 下准备一个自测令牌（两端同名同路径同名次 → MapTokenSync 的 TokenId 一致）。</summary>
    private static Transform EnsureTestToken()
    {
        try
        {
            var map = GameObject.Find("Draggable Surface");
            if (map == null)
            {
                map = new GameObject("Draggable Surface");
                Info("token created 'Draggable Surface' (runtime)");
            }
            Transform found = null;
            for (int i = 0; i < map.transform.childCount; i++)
            {
                var c = map.transform.GetChild(i);
                if (c != null && c.name == "MapToken_CoopSelfTest") { found = c; break; }
            }
            if (found == null)
            {
                var go = new GameObject("MapToken_CoopSelfTest");
                go.transform.SetParent(map.transform, false);
                found = go.transform;
                Info("token created token object (runtime)");
            }
            _tokenT = found;
            _tokenName = found.name ?? "";
            _tokenBase = new Vector3(0.02f, 0.02f, 0f);
            try { found.localPosition = _tokenBase; } catch { }
            return found;
        }
        catch (Exception ex) { Info("token ensure error: " + ex.Message); return null; }
    }

    private static Vector3 TokenPos()
    {
        try { return _tokenT != null ? _tokenT.localPosition : new Vector3(-999f, -999f, -999f); }
        catch { return new Vector3(-999f, -999f, -999f); }
    }

    private static bool TokenNear(Vector3 a, Vector3 b, float tol)
    {
        return Math.Abs(a.x - b.x) <= tol && Math.Abs(a.y - b.y) <= tol && Math.Abs(a.z - b.z) <= tol;
    }

    private static void EmitTokenVals()
    {
        var p = TokenPos();
        Val("token.name", _tokenName);
        Val("token.x", p.x);
        Val("token.y", p.y);
        Val("token.z", p.z);
    }

    private static void TickTokenHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (EnsureTestToken() == null)
                {
                    if (now - _phaseAt > 20f) { Fail("token.create-failed", "Draggable Surface missing"); Finish(); }
                    break;
                }
                Pass("token.created", "name=" + _tokenName + " base=" + F(_tokenBase.x) + "," + F(_tokenBase.y));
                NextPhase(now);
                break;
            case 2:
                if (now - _phaseAt >= 3f)
                {
                    try { _tokenT.localPosition = _tokenBase + TokenHostDelta; } catch (Exception ex) { Info("token host move error: " + ex.Message); }
                    Info("token host moved to " + F(TokenPos().x) + "," + F(TokenPos().y));
                    NextPhase(now);
                }
                break;
            case 3:
                if (now - _phaseAt >= 2.5f) { EmitTokenVals(); NextPhase(now); }
                break;
            case 4:
                if (now - _phaseAt >= 4f)
                {
                    var want = _tokenBase + TokenHostDelta;
                    var cur = TokenPos();
                    if (TokenNear(cur, want, 0.001f))
                        Pass("token.guest-local-blocked", "host=" + F(cur.x) + "," + F(cur.y));
                    else
                        Fail("token.guest-local-blocked", "host=" + F(cur.x) + "," + F(cur.y) + " want=" + F(want.x) + "," + F(want.y));
                    NextPhase(now);
                }
                break;
            case 5:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    private static void TickTokenClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (EnsureTestToken() == null)
                {
                    if (now - _phaseAt > 20f) { Fail("token.create-failed", "Draggable Surface missing"); Finish(); }
                    break;
                }
                Pass("token.created", "name=" + _tokenName + " base=" + F(_tokenBase.x) + "," + F(_tokenBase.y));
                NextPhase(now);
                break;
            case 2:
                {
                    var want = _tokenBase + TokenHostDelta;
                    var cur = TokenPos();
                    if (TokenNear(cur, want, 0.02f))
                    {
                        Pass("token.host-to-client", "pos=" + F(cur.x) + "," + F(cur.y));
                        NextPhase(now);
                        break;
                    }
                    if (now - _phaseAt > 60f) { Fail("token.host-to-client-timeout", "pos=" + F(cur.x) + "," + F(cur.y) + " want=" + F(want.x) + "," + F(want.y)); Finish(); }
                }
                break;
            case 3:
                if (now - _phaseAt >= 1.5f) { EmitTokenVals(); NextPhase(now); }
                break;
            case 4:
                if (now - _phaseAt >= 1.5f)
                {
                    try { _tokenT.localPosition = _tokenBase + TokenGuestDelta; } catch (Exception ex) { Info("token client override error: " + ex.Message); }
                    Info("token client local override (not dragging) to " + F(TokenPos().x) + "," + F(TokenPos().y));
                    NextPhase(now);
                }
                break;
            case 5:
                if (now - _phaseAt >= 1.5f) NextPhase(now);
                break;
            case 6:
                if (now - _phaseAt >= 3f) Finish();
                break;
        }
    }

    // ---------------- scenario: teleprinter (TeleprinterSync) ----------------

    private static string TpRich(Teleprinter tp)
    {
        try { return tp != null ? (tp._currentFullRich ?? "") : ""; } catch { return ""; }
    }

    private static string FnvHex(string s)
    {
        uint h = 2166136261u;
        unchecked
        {
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619u; }
        }
        return h.ToString("x8", CultureInfo.InvariantCulture);
    }

    private static bool FindTeleprinter()
    {
        try
        {
            var all = Resources.FindObjectsOfTypeAll<Teleprinter>();
            if (all == null) return false;
            Teleprinter best = null;
            byte bestType = 255;
            string bestRich = "";
            foreach (var tp in all)
            {
                if (tp == null) continue;
                string rich = TpRich(tp);
                if (rich.Length == 0) continue;
                byte pt = 0;
                try { pt = (byte)(int)tp.TeleprinterType; } catch { }
                if (best == null || pt < bestType) { best = tp; bestType = pt; bestRich = rich; }
            }
            if (best == null) return false;
            _tp = best;
            _tpPtype = bestType;
            _tpText = bestRich;
            _tpSeen = bestRich;
            _tpSeenAt = Time.realtimeSinceStartup;
            return true;
        }
        catch { return false; }
    }

    private static bool TpIdle()
    {
        try { return _tp != null && !_tp.IsPrinting; } catch { return false; }
    }

    /// <summary>文本连续 secs 秒没变化（客机打字机 IsPrinting 可能长期为 true —— 已知"卡在打印中"，
    /// 所以按文本稳定性而不是 IsPrinting 判定就绪）。</summary>
    private static bool TpSettle(float now, float secs)
    {
        string cur = TpRich(_tp);
        if (cur.Length == 0) { _tpSeen = ""; _tpSeenAt = 0f; return false; }
        if (cur != _tpSeen) { _tpSeen = cur; _tpSeenAt = now; return false; }
        return _tpSeenAt > 0f && now - _tpSeenAt >= secs;
    }

    private static void BlankTeleprinter(Teleprinter tp)
    {
        try { tp._currentFullRich = ""; } catch { }
        try
        {
            var f = typeof(Teleprinter).GetField("_tmp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f != null)
            {
                var tmpObj = f.GetValue(tp);
                if (tmpObj != null)
                {
                    var textProp = tmpObj.GetType().GetProperty("text");
                    if (textProp != null) textProp.SetValue(tmpObj, "");
                }
            }
        }
        catch { }
    }

    private static void EmitTeleprinterVals()
    {
        string rich = TpRich(_tp);
        Val("tp.ptype", _tpPtype);
        Val("tp.len", rich.Length);
        Val("tp.sig", FnvHex(rich));
    }

    private static void TickTeleprinterHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (FindTeleprinter())
                {
                    Info($"tp found ptype={_tpPtype} len={_tpText.Length}");
                    Pass("tp.found", $"ptype={_tpPtype} len={_tpText.Length}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f) { Fail("tp.find-timeout", "no teleprinter with text on host"); Finish(); }
                break;
            case 2:
                if (TpSettle(now, 3f))
                {
                    _tpText = TpRich(_tp);
                    Info($"tp host settled len={_tpText.Length} idle={TpIdle()}");
                    Pass("tp.host-settled", $"len={_tpText.Length}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 60f) { Fail("tp.settle-timeout", "host text not stable"); Finish(); }
                break;
            case 3:
                if (now - _phaseAt >= 8f) { EmitTeleprinterVals(); NextPhase(now); }
                break;
            case 4:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    private static void TickTeleprinterClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (FindTeleprinter())
                {
                    Info($"tp found ptype={_tpPtype} len={_tpText.Length}");
                    Pass("tp.found", $"ptype={_tpPtype} len={_tpText.Length}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f) { Fail("tp.find-timeout", "no teleprinter with text on client"); Finish(); }
                break;
            case 2:
                if (TpSettle(now, 2f))
                {
                    _tpText = TpRich(_tp);
                    Pass("tp.received", $"ptype={_tpPtype} len={_tpText.Length}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 60f) { Fail("tp.settle-timeout", "client text not stable len=" + TpRich(_tp).Length); Finish(); }
                break;
            case 3:
                BlankTeleprinter(_tp);
                _tpBlankAt = now;
                Info("tp client local blank len=" + TpRich(_tp).Length);
                NextPhase(now);
                break;
            case 4:
                {
                    string rich = TpRich(_tp);
                    if (rich.Length > 0)
                    {
                        Pass("tp.heartbeat-repair", $"len={rich.Length} in {F(now - _tpBlankAt)}s");
                        NextPhase(now);
                        break;
                    }
                    if (now - _phaseAt > 15f) { Fail("tp.heartbeat-repair-timeout", "text still empty"); Finish(); }
                }
                break;
            case 5:
                if (now - _phaseAt >= 2f) { EmitTeleprinterVals(); NextPhase(now); }
                break;
            case 6:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: shell (ShellSync) ----------------

    private static string PathOfT(Transform t)
    {
        try
        {
            string path = t.name ?? "";
            var p = t.parent;
            while (p != null) { path = (p.name ?? "") + "/" + path; p = p.parent; }
            return path;
        }
        catch { return ""; }
    }

    private static bool FindShellCylinder()
    {
        try
        {
            var turret = TurretController.Instance;
            if (turret == null || turret.guns == null) return false;
            for (int i = 0; i < turret.guns.Count; i++)
            {
                var g = turret.guns[i];
                if (g == null) continue;
                var rl = g.artilleryReloadController;
                if (rl == null) continue;
                var c = rl.cylinderShellSelector;
                if (c == null) continue;
                _cyl = c;
                _shellGunKey = PathOfT(g.transform);
                return true;
            }
        }
        catch (Exception ex) { Info("shell find cyl error: " + ex.Message); }
        return false;
    }

    /// <summary>与 ShellSync.SnapshotCsv 同逻辑（每槽 ShellId / NULL / ?）。</summary>
    private static string CylCsv(CylinderShellSelector c)
    {
        try
        {
            if (c == null || c.bullets == null) return "";
            var sb = new System.Text.StringBuilder();
            int cnt = c.bullets.Count;
            for (int i = 0; i < cnt; i++)
            {
                if (i > 0) sb.Append(',');
                var go = c.bullets[i];
                if (go == null) { sb.Append("NULL"); continue; }
                var bp = go.GetComponent<ShellBlueprint>();
                if (bp == null) bp = go.GetComponentInChildren<ShellBlueprint>(true);
                if (bp == null || bp.shellDefinition == null) { sb.Append("?"); continue; }
                sb.Append(bp.shellDefinition.ShellId ?? "");
            }
            return sb.ToString();
        }
        catch { return ""; }
    }

    private static string ShellPrefabId(GameObject p)
    {
        try
        {
            if (p == null) return "";
            var bp = p.GetComponent<ShellBlueprint>();
            if (bp == null) bp = p.GetComponentInChildren<ShellBlueprint>(true);
            if (bp == null || bp.shellDefinition == null) return "";
            return bp.shellDefinition.ShellId ?? "";
        }
        catch { return ""; }
    }

    private static void AddShellPrefab(GameObject p)
    {
        string id = ShellPrefabId(p);
        if (id.Length == 0) return;
        if (_shellPrefabA == null) { _shellPrefabA = p; return; }
        if (_shellPrefabB == null && ShellPrefabId(_shellPrefabA) != id) _shellPrefabB = p;
    }

    private static bool CollectShellPrefabs()
    {
        _shellPrefabA = null;
        _shellPrefabB = null;
        int defs = 0;
        string defIds = "";
        try
        {
            var allDefs = Resources.FindObjectsOfTypeAll<ShellDefinition>();
            if (allDefs != null)
            {
                foreach (var d in allDefs)
                {
                    if (d == null || string.IsNullOrWhiteSpace(d.ShellId)) continue;
                    defs++;
                    if (defIds.Length < 160) defIds += (defIds.Length > 0 ? "," : "") + d.ShellId;
                    try { var bp = d.BlueprintPrefab; if (bp != null) AddShellPrefab(bp.gameObject); } catch { }
                }
            }
        }
        catch (Exception ex) { Info("shell ShellDefinition scan error: " + ex.Message); }
        try
        {
            bool need = _cyl.shellPrefabs == null || _cyl.shellPrefabs.Length == 0;
            if (!need)
            {
                bool allNull = true;
                for (int i = 0; i < _cyl.shellPrefabs.Length; i++)
                    if (_cyl.shellPrefabs[i] != null) { allNull = false; break; }
                need = allNull;
            }
            if (need) _cyl.EnsureInitialized();
        }
        catch (Exception ex) { Info("shell EnsureInitialized error: " + ex.Message); }
        try
        {
            if (_cyl.shellPrefabs != null)
                foreach (var p in _cyl.shellPrefabs) AddShellPrefab(p);
        }
        catch { }
        try
        {
            if (_cyl.bullets != null)
                for (int i = 0; i < _cyl.bullets.Count; i++) AddShellPrefab(_cyl.bullets[i]);
        }
        catch { }
        Info($"shell prefabs defs={defs} defIds='{defIds}' a='{ShellPrefabId(_shellPrefabA)}' b='{ShellPrefabId(_shellPrefabB)}'");
        return _shellPrefabA != null;
    }

    private static bool ApplyCylLayout(GameObject[] layout)
    {
        try
        {
            var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GameObject>(layout.Length);
            for (int i = 0; i < layout.Length; i++) arr[i] = layout[i];
            _cyl.ReplaceAllShells(arr, false);
            return true;
        }
        catch (Exception ex) { Info("shell ReplaceAllShells error: " + ex.Message); return false; }
    }

    /// <summary>host=true：[A, NULL, A/B 交替]（含空槽、与原布局不同）；host=false：全 A（客机本地篡改用）。</summary>
    private static GameObject[] BuildShellLayout(int len, bool host)
    {
        if (len <= 0) len = 1;
        var layout = new GameObject[len];
        for (int i = 0; i < len; i++)
        {
            if (!host) { layout[i] = _shellPrefabA; continue; }
            if (i == 1) { layout[i] = null; continue; }
            layout[i] = (i % 2 == 0) ? _shellPrefabA : (_shellPrefabB ?? _shellPrefabA);
        }
        if (host && len == 1) layout[0] = _shellPrefabB ?? _shellPrefabA;
        return layout;
    }

    private static void TamperClientShell(float now)
    {
        int len = _cyl.bullets != null ? _cyl.bullets.Count : _shellSlots;
        var layout = BuildShellLayout(len, false);
        bool applied = ApplyCylLayout(layout);
        Info($"shell client tamper applied={applied} want='{LayoutCsv(layout)}' try={_shellTamperTries}");
        _phaseAt = now;
    }

    private static string LayoutCsv(GameObject[] layout)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < layout.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(layout[i] == null ? "NULL" : ShellPrefabId(layout[i]));
        }
        return sb.ToString();
    }

    private static int _shellTamperTries;

    private static void EmitShellVals()
    {
        Val("shell.gun", _shellGunKey);
        Val("shell.slots", _shellSlots);
        Val("shell.csv", CylCsv(_cyl));
    }

    private static void TickShellHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                _phaseAt = now;
                NextPhase(now);
                break;
            case 1:
                if (FindShellCylinder())
                {
                    _shellSlots = _cyl.bullets != null ? _cyl.bullets.Count : 0;
                    _shellBaseCsv = CylCsv(_cyl);
                    Info($"shell host cyl gun='{_shellGunKey}' slots={_shellSlots} csv='{_shellBaseCsv}'");
                    Pass("shell.found", $"slots={_shellSlots}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 30f) { Fail("shell.no-cylinder", "host"); Finish(); }
                break;
            case 2:
                if (now - _phaseAt >= 1.5f)
                {
                    if (!CollectShellPrefabs())
                    {
                        Fail("shell.no-prefab", "host");
                        Finish();
                        break;
                    }
                    var layout = BuildShellLayout(_shellSlots, true);
                    string want = LayoutCsv(layout);
                    bool applied = ApplyCylLayout(layout);
                    Info($"shell host layout applied={applied} want='{want}'");
                    NextPhase(now);
                }
                break;
            case 3:
                if (now - _phaseAt >= 1.5f)
                {
                    _shellHostCsv = CylCsv(_cyl);
                    if (_shellHostCsv == _shellBaseCsv) Fail("shell.host-layout-nochange", _shellHostCsv);
                    else if (_shellHostCsv.IndexOf("NULL", StringComparison.Ordinal) < 0) Fail("shell.host-layout-no-empty-slot", _shellHostCsv);
                    else Pass("shell.host-layout", _shellHostCsv);
                    Info($"shell host csv='{_shellHostCsv}'");
                    NextPhase(now);
                }
                break;
            case 4:
                if (now - _phaseAt >= 14f) NextPhase(now);
                break;
            case 5:
                {
                    string cur = CylCsv(_cyl);
                    if (cur == _shellHostCsv) Pass("shell.host-unaffected", cur);
                    else Fail("shell.host-unaffected", $"host='{cur}' want='{_shellHostCsv}'");
                    EmitShellVals();
                    NextPhase(now);
                }
                break;
            case 6:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    private static void TickShellClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (FindShellCylinder())
                {
                    _shellSlots = _cyl.bullets != null ? _cyl.bullets.Count : 0;
                    _shellBaseCsv = CylCsv(_cyl);
                    Info($"shell client cyl gun='{_shellGunKey}' slots={_shellSlots} csv='{_shellBaseCsv}'");
                    Pass("shell.found", $"slots={_shellSlots}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 60f) { Fail("shell.no-cylinder", "client"); Finish(); }
                break;
            case 2:
                {
                    string csv = CylCsv(_cyl);
                    if (csv.Length > 0 && csv != _shellBaseCsv)
                    {
                        if (_shellSeenCsv != csv) { _shellSeenCsv = csv; _shellSeenAt = now; break; }
                        if (now - _shellSeenAt >= 1.5f)
                        {
                            _shellClientCsv = csv;
                            Pass("shell.client-follow", csv);
                            NextPhase(now);
                            break;
                        }
                        break;
                    }
                    if (now - _phaseAt > 45f)
                    {
                        Fail("shell.client-follow-timeout", $"csv='{csv}' base='{_shellBaseCsv}'");
                        Finish();
                    }
                }
                break;
            case 3:
                if (now - _phaseAt >= 1.5f)
                {
                    if (!CollectShellPrefabs())
                    {
                        Fail("shell.no-prefab", "client");
                        Finish();
                        break;
                    }
                    _shellTamperTries = 0;
                    TamperClientShell(now);
                    NextPhase(now);
                }
                break;
            case 4:
                if (now - _phaseAt >= 0.35f)
                {
                    string cur = CylCsv(_cyl);
                    if (cur != _shellClientCsv)
                    {
                        Pass("shell.client-tampered", cur);
                        NextPhase(now);
                        break;
                    }
                    // 主机 1.5s 心跳可能正好把篡改盖掉 → 再试几次
                    _shellTamperTries++;
                    if (_shellTamperTries < 8) { TamperClientShell(now); break; }
                    Info("shell client tamper never observed (heartbeat race)");
                    NextPhase(now);
                }
                break;
            case 5:
                {
                    string cur = CylCsv(_cyl);
                    if (cur == _shellClientCsv)
                    {
                        Pass("shell.client-restored", $"in {F(now - _phaseAt)}s");
                        NextPhase(now);
                        break;
                    }
                    if (now - _phaseAt > 25f)
                    {
                        Fail("shell.client-restored-timeout", $"csv='{cur}' want='{_shellClientCsv}'");
                        Finish();
                    }
                }
                break;
            case 6:
                if (now - _phaseAt >= 2f) { EmitShellVals(); NextPhase(now); }
                break;
            case 7:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: authority (guest mission outcome/navigation guards) ----------------

    private static bool GameHasMissionEnding()
    {
        try { var mm = MM(); return mm != null && mm.HasMissionEnding; } catch { return false; }
    }

    private static void TickAuthorityHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                _authMissionId = CurrentMissionId();
                Pass("authority.host-ready", $"id={_authMissionId} phase={MissionPhase()}");
                NextPhase(now);
                break;
            case 1:
                if (now - _phaseAt >= 22f)
                {
                    int phase = MissionPhase();
                    string cur = CurrentMissionId();
                    if (phase == 2 && cur == _authMissionId)
                        Pass("authority.host-mission-kept", $"phase={phase} id='{cur}'");
                    else
                        Fail("authority.host-mission-kept", $"phase={phase} id='{cur}' want='{_authMissionId}'");
                    NextPhase(now);
                }
                break;
            case 2:
                // 本场景没有跨端 VAL：本地 TCP 传输在客户端 LeaveSession 后不会通知主机（主机 Roster
                // 仍列着该成员），断言点是「主机任务相位/任务 ID 没被客机导航改动」+ 客机日志断言。
                if (now - _phaseAt >= 3f) Finish();
                break;
        }
    }

    private static void TickAuthorityClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (now - _phaseAt >= 2f)
                {
                    bool called = false;
                    try
                    {
                        var mm = MM();
                        if (mm != null) { mm.MarkMissionComplete(false, null); called = true; }
                    }
                    catch (Exception ex) { Info("authority complete call error: " + ex.Message); }
                    Info($"authority guest MarkMissionComplete called={called} phase={MissionPhase()}");
                    NextPhase(now);
                }
                break;
            case 2:
                if (now - _phaseAt >= 3f)
                {
                    bool ending = GameHasMissionEnding();
                    int phase = MissionPhase();
                    if (!ending && phase == 2) Pass("authority.guest-outcome-blocked", $"phase={phase} ending={ending}");
                    else Fail("authority.guest-outcome-blocked", $"phase={phase} ending={ending}");
                    NextPhase(now);
                }
                break;
            case 3:
                if (now - _phaseAt >= 2f)
                {
                    try { MM()?.ReloadCurrentMission(); Info("authority guest ReloadCurrentMission called"); }
                    catch (Exception ex) { Info("authority reload call error: " + ex.Message); }
                    NextPhase(now);
                }
                break;
            case 4:
                {
                    var net = CoopRuntime.Net;
                    string state = net != null ? net.State.ToString() : "null";
                    if (net == null || net.State != SessionState.Joined)
                    {
                        Pass("authority.guest-left-session", "state=" + state);
                        NextPhase(now);
                        break;
                    }
                    if (now - _phaseAt > 20f)
                    {
                        Fail("authority.guest-left-session", "state=" + state);
                        NextPhase(now);
                    }
                }
                break;
            case 5:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: snapshot (StateSnapshotSync mid-session resend) ----------------

    /// <summary>两端同算法：`FireMission.Entities` 里 ID 字典序最小的存活实体（Health > 0）。</summary>
    private static bool PickSnapshotEntity()
    {
        try
        {
            var fm = FireMission.Instance;
            if (fm == null || fm.Entities == null) return false;
            MapEntity best = null;
            string bestId = null;
            var en = fm.Entities.GetEnumerator();
            while (true)
            {
                bool more;
                try { more = en.MoveNext(); } catch { break; }
                if (!more) break;
                try
                {
                    var e = en.Current.Value;
                    if (e == null) continue;
                    string id = e.ID ?? "";
                    if (id.Length == 0) continue;
                    if (e.Health <= 0) continue;
                    if (best == null || string.CompareOrdinal(id, bestId) < 0) { best = e; bestId = id; }
                }
                catch { }
            }
            if (best == null) return false;
            _snapEnt = best;
            _snapId = bestId;
            _snapHp = best.Health;
            return true;
        }
        catch (Exception ex) { Info("snap pick error: " + ex.Message); return false; }
    }

    private static void EmitSnapshotVals()
    {
        int hp = -1;
        try { hp = _snapEnt != null ? _snapEnt.Health : -1; } catch { }
        Val("snap.entity", _snapId);
        Val("snap.hp", hp);
    }

    private static void TickSnapshotHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (PickSnapshotEntity())
                {
                    Info($"snap host entity='{_snapId}' hp={_snapHp}");
                    Pass("snap.host-entity", $"id={_snapId} hp={_snapHp}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 45f) { Fail("snap.host-no-entity", ""); Finish(); }
                break;
            case 2:
                // 等客机篡改 + RequestSnapshot（主机收到 msg 31 → SendSnapshot mapOnly）
                if (now - _phaseAt >= 18f) NextPhase(now);
                break;
            case 3:
                EmitSnapshotVals();
                NextPhase(now);
                break;
            case 4:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    private static void TickSnapshotClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                NextPhase(now);
                break;
            case 1:
                if (PickSnapshotEntity())
                {
                    Info($"snap client entity='{_snapId}' hp={_snapHp}");
                    Pass("snap.found", $"id={_snapId} hp={_snapHp}");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 60f) { Fail("snap.no-entity", "client"); Finish(); }
                break;
            case 2:
                if (now - _phaseAt >= 1.5f)
                {
                    int tampered = _snapHp == 1 ? 2 : 1;
                    try { _snapEnt.Health = tampered; } catch (Exception ex) { Info("snap tamper error: " + ex.Message); }
                    NextPhase(now);
                }
                break;
            case 3:
                if (now - _phaseAt >= 1f)
                {
                    int hp = -1;
                    try { hp = _snapEnt.Health; } catch { }
                    if (hp != _snapHp) Pass("snap.tampered", $"hp {_snapHp}->{hp}");
                    else Info("snap tamper had no visible effect (hp still " + hp + ")");
                    NextPhase(now);
                }
                break;
            case 4:
                if (now - _phaseAt >= 0.5f)
                {
                    StateSnapshotSync.RequestSnapshot();
                    Info("snap requested snapshot resend (msg 31)");
                    NextPhase(now);
                }
                break;
            case 5:
                {
                    int hp = -1;
                    try { hp = _snapEnt.Health; } catch { }
                    if (hp == _snapHp)
                    {
                        Pass("snap.restored", $"hp={hp} in {F(now - _phaseAt)}s");
                        NextPhase(now);
                        break;
                    }
                    if (now - _phaseAt > 20f)
                    {
                        Fail("snap.restore-timeout", $"hp={hp} want={_snapHp}");
                        Finish();
                    }
                }
                break;
            case 6:
                if (now - _phaseAt >= 1f) { EmitSnapshotVals(); NextPhase(now); }
                break;
            case 7:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }

    // ---------------- scenario: reenter (host leaves the mission and re-enters fast) ----------------

    /// <summary>重置 HostMissionPrelude 的一次性状态，让它能再跑一轮。</summary>
    private static void ResetMissionPrelude()
    {
        _mStep = 0; _mStepAt = 0f;
        _enteredBrowsing = false; _openedMap = false; _loggedOpenMap = false;
        _fallbackStart = false; _browsingAt = 0f;
        _card = null;
        _targetId = ""; _targetScene = ""; _targetCard = "";
    }

    /// <summary>主机：进任务 → 回主菜单 → **2s 内**重新选卡片进任务（复现“客机没同步进任务”的竞态）。</summary>
    private static void TickReenterHost(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!HostMissionPrelude(now)) break;
                Info("reenter first mission ready id=" + _targetId);
                Pass("reenter.host-first", "id=" + _targetId);
                Val("reenter.firstId", _targetId);
                NextPhase(now);
                break;
            case 1:
                if (now - _phaseAt < 25f) break; // 给客机时间加载完第一个任务（客机首次加载约 5-10s）
                try { MM().LoadMainMenu(); Info("reenter host → LoadMainMenu"); }
                catch (Exception ex) { Info("reenter host LoadMainMenu error: " + ex.Message); }
                NextPhase(now);
                break;
            case 2:
                if (MissionPhase() == 0 || now - _phaseAt > 20f)
                {
                    Info("reenter host back at menu phase=" + MissionPhase());
                    NextPhase(now);
                }
                break;
            case 3:
                if (now - _phaseAt < 2f) break;
                // 玩家真实点法：回主菜单 2s 后开地图并很快点卡片 → 客机卡片还没绑定好（旧实现静默 no-op）
                _mapSettle = 0.75f;
                ResetMissionPrelude();
                NextPhase(now);
                break;
            case 4:
                if (!HostMissionPrelude(now)) break;
                Info("reenter second mission ready id=" + _targetId);
                Pass("reenter.host-second", "id=" + _targetId);
                Val("reenter.secondId", _targetId);
                NextPhase(now);
                break;
            case 5:
                if (now - _phaseAt >= 20f) Finish(); // 留时间给客机跟随（含保活重试）
                break;
        }
    }

    private static void TickReenterClient(float now)
    {
        switch (_phase)
        {
            case 0:
                if (!ClientWaitMission(now)) break;
                Val("reenter.firstId", CurrentMissionId());
                NextPhase(now);
                break;
            case 1:
                if (IsClientSession() && MissionPhase() != 2)
                {
                    Info($"reenter client left mission phase={MissionPhase()} (follows host LoadMainMenu)");
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f) { Fail("reenter.client-back-timeout", "phase=" + MissionPhase()); Finish(); }
                break;
            case 2:
                if (IsClientSession() && MissionPhase() == 2 && MissionSceneReady() && CurrentMissionId().Length > 0)
                {
                    Pass("reenter.synced", $"id={CurrentMissionId()} in {F(now - _phaseAt)}s");
                    Val("reenter.secondId", CurrentMissionId());
                    NextPhase(now);
                    break;
                }
                if (now - _phaseAt > 90f)
                {
                    Fail("reenter.sync-timeout", $"cur='{CurrentMissionId()}' phase={MissionPhase()}");
                    Finish();
                }
                break;
            case 3:
                if (now - _phaseAt >= 2f) Finish();
                break;
        }
    }
}
