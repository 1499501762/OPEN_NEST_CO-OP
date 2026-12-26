using System;
using HarmonyLib;
using LiteNetLib.Utils;
using OpenNestCoop.Core;
using OpenNestCoop.Net;

namespace OpenNestCoop.GameSync;

// One atomic host snapshot replaces three independent timer value bindings.
public sealed class CounterBatteryClockSync : ISyncedModule
{
    private struct ClockState { internal float Total, Remaining; internal bool Running, Expired, Stopped; }
    private const string Channel = "counterbattery.clock";
    public int MsgType => CoopRuntime.Net?.ChannelType(Channel) ?? 0;
    public NetModulePriority NetPriority => NetModulePriority.Critical;
    public CounterBatteryClockSync() { CoopRuntime.LogSource?.LogInfo("[CounterBatteryClockSync] registered: host-only clock"); }
    private static bool _patched;
    private static bool _applying;
    private float _timer;
    private ClockState _pending;
    private bool _hasPending;
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register() => CoopSyncRegistry.PendingRegister(false, () => new CounterBatteryClockSync(), Channel);

    private static bool AllowLocalTimer()
    {
        var net = CoopRuntime.Net;
        return _applying || net == null || net.IsHost || net.State != SessionState.Joined;
    }

    private static void EnsurePatches()
    {
        if (_patched) return;
        var harmony = new HarmonyLib.Harmony("opennest.counterbattery.hostclock");
        var prefix = new HarmonyMethod(typeof(CounterBatteryClockSync), nameof(AllowLocalTimer));
        var target = typeof(CounterBatteryTimer);
        // 12/7 interop added instigator overloads (Init/StartTimer/UnpauseTimer/PauseTimer/AddTime);
        // patch every overload so AccessTools.Method never hits AmbiguousMatchException.
        var declared = target.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
        int patched = 0;
        foreach (var name in new[] { "Update", "Init", "StartTimer", "UnpauseTimer", "PauseTimer", "AddTime", "SetTime", "PermanentlyStop" })
        {
            int count = 0;
            foreach (var method in declared)
            {
                if (method.Name != name) continue;
                harmony.Patch(method, prefix: prefix);
                count++;
            }
            if (count == 0) throw new MissingMethodException(target.Name, name);
            patched += count;
        }
        _patched = true;
        CoopRuntime.LogSource?.LogInfo($"[CounterBatteryClockSync] native timer guards installed ({patched} methods)");
    }

    public void Tick(float dt)
    {
        var net = CoopRuntime.Net;
        if (net == null || (net.State != SessionState.Hosting && net.State != SessionState.Joined)) return;
        EnsurePatches();
        if (!net.IsHost) { ApplyPending(); return; }
        _timer += dt;
        if (_timer < 0.5f || MsgType == 0) return;
        _timer = 0f;
        var clock = CounterBatteryTimer.Instance;
        if (clock == null) return;
        if (!TryCapture(clock, out var state)) return;
        var writer = NetProtocol.Begin((MsgType)MsgType);
        writer.Put(state.Total); writer.Put(state.Remaining);
        writer.Put(state.Running); writer.Put(state.Expired); writer.Put(state.Stopped);
        var packet = NetProtocol.Snapshot(writer);
        foreach (var player in net.Roster)
            if (!player.IsLocal) net.Transport.Send(player.SteamId, packet, true);
    }

    private static bool TryCapture(CounterBatteryTimer clock, out ClockState state)
    {
        var save = clock.CaptureMissionState();
        if (save == null) { state = default; return false; }
        state = new ClockState {
            Total = save.TotalDurationSeconds, Remaining = save.RemainingSeconds,
            Running = save.Running, Expired = save.Expired, Stopped = save.PermanentlyStopped
        };
        return true;
    }

    public void OnPacket(ulong from, byte[] data)
    {
        var net = CoopRuntime.Net;
        if (net == null || net.IsHost || from != net.HostSteamId) return;
        try
        {
            var reader = new NetDataReader(data); reader.SkipBytes(NetProtocol.TypeLen);
            float total = reader.GetFloat(), remaining = reader.GetFloat();
            if (!float.IsFinite(total) || !float.IsFinite(remaining) || total < 0f || remaining < 0f) return;
            _pending = new ClockState {
                Total = total, Remaining = remaining,
                Running = reader.GetBool(), Expired = reader.GetBool(), Stopped = reader.GetBool()
            };
            _hasPending = true;
            ApplyPending();
        }
        catch (Exception ex) { CoopRuntime.LogSource?.LogWarning($"[CounterBatteryClockSync] receive: {ex.Message}"); }
    }

    private void ApplyPending()
    {
        if (!_hasPending || CounterBatteryTimer.Instance == null) return;
        var clock = CounterBatteryTimer.Instance;
        var state = _pending;
        _applying = true;
        try
        {
            clock.RestoreMissionState(new CounterBatterySaveData {
                Exists = true, TotalDurationSeconds = state.Total, RemainingSeconds = state.Remaining,
                Running = state.Running, Expired = state.Expired, PermanentlyStopped = state.Stopped
            });
            clock.onTimerTick?.Invoke(state.Remaining);
            _hasPending = false;
        }
        finally { _applying = false; }
    }
    public void OnSessionStarted() { Reset(); EnsurePatches(); }
    public void OnSessionEnded() { Reset(); }
    public void Reset() { _timer = 0f; _pending = default; _hasPending = false; _applying = false; }
}
