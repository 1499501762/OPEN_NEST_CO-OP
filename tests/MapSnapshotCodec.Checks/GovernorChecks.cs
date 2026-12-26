using System.Reflection;
using OpenNestCoop.Net;

internal static class GovernorChecks
{
    private static NetworkGovernor NewGovernor() => (NetworkGovernor)typeof(NetworkGovernor)
        .GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null)
        .Invoke(null);

    internal static int Run()
    {
        int passed = 0;
        void Check(bool ok) { if (!ok) throw new Exception("Governor check failed"); passed++; }
        void Ticks(NetworkGovernor g, int n) { for (int i = 0; i < n; i++) g.Tick(1f); }

        var g = NewGovernor();
        Check(g.Tier == NetQualityTier.High && !g.IsManual);
        Check(g.MaxBatchItems == 256 && g.MaxPacketBytes == 1000 && g.UnreliableMaxBytes == 1100 && g.AllowUnreliable);
        Check(g.ModuleFreq(NetModulePriority.Critical) == 1f && g.ModuleFreq(NetModulePriority.Bulk) == 1f);

        // 50% ping loss over the 24s window is a hard signal -> one tier down.
        g = NewGovernor();
        for (int w = 0; w < 24; w++)
        {
            for (int p = 0; p < 8; p++) g.RecordPingSent();
            for (int p = 0; p < 4; p++) g.RecordPongRecv();
            g.Tick(1f);
        }
        Check(Math.Abs(g.CurrentLossRate - 0.5f) < 1e-6f);
        Check(g.Tier == NetQualityTier.Normal);

        // Fewer than 4 ping samples in the window: loss dimension is ignored (-1).
        g = NewGovernor();
        for (int w = 0; w < 24; w++)
        {
            if (w == 0) for (int p = 0; p < 3; p++) g.RecordPingSent();
            g.Tick(1f);
        }
        Check(g.CurrentLossRate < 0f && g.Tier == NetQualityTier.High);

        // Healthy loss rate never degrades the tier.
        g = NewGovernor();
        for (int w = 0; w < 24; w++)
        {
            for (int p = 0; p < 8; p++) g.RecordPingSent();
            for (int p = 0; p < 8; p++) g.RecordPongRecv();
            g.Tick(1f);
        }
        Check(g.CurrentLossRate == 0f && g.Tier == NetQualityTier.High);

        // Drop is a hard signal; cooldown blocks repeated downgrades; cooldown expiry allows the next.
        g = NewGovernor();
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Low);

        // Idle recovery: after cooldown, healthy windows upgrade back up.
        g = NewGovernor();
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);
        Ticks(g, 3);
        Check(g.Tier == NetQualityTier.High);

        // Manual tier lock is not overridden by congestion; SetTier(null) restores auto.
        g = NewGovernor();
        g.SetTier(NetQualityTier.Low);
        Check(g.IsManual && g.Tier == NetQualityTier.Low && g.MaxBatchItems == 128);
        for (int i = 0; i < 10; i++) { g.RecordDrop(); g.RecordSent(200_000); g.Tick(1f); }
        Check(g.Tier == NetQualityTier.Low);
        g.SetTier(null);
        Check(!g.IsManual && g.Tier == NetQualityTier.Low);
        g.RecordDrop(); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Critical);

        // RTT is judged relative to its EMA baseline: stable high RTT does not degrade,
        // and an RTT spike alone is a single dimension (not congestion).
        g = NewGovernor();
        g.RecordRtt(250); g.Tick(1f);
        g.RecordRtt(250); g.Tick(1f);
        Check(g.Tier == NetQualityTier.High);
        g.RecordRtt(600); g.Tick(1f);
        Check(g.Tier == NetQualityTier.High);
        // RTT spike + queue stress -> two dimensions -> degrade.
        g.RecordRtt(600); g.RecordQueue(g.MaxBatchItems); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);

        // Queue alone is one dimension; queue + flow is congestion; burst flow alone downgrades.
        g = NewGovernor();
        g.RecordQueue(g.MaxBatchItems); g.Tick(1f);
        Check(g.Tier == NetQualityTier.High);
        g.RecordQueue(g.MaxBatchItems); g.RecordSent(41_000); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);
        g = NewGovernor();
        g.RecordSent(81_000); g.Tick(1f);
        Check(g.Tier == NetQualityTier.Normal);

        // RTT max sample within a window, then reset.
        g = NewGovernor();
        g.RecordRtt(50); g.RecordRtt(120); g.RecordRtt(10);
        Check(g.CurrentRttMs == 120);
        g.Tick(1f);
        Check(g.CurrentRttMs == 0f);

        // Per-MsgType byte attribution sorts descending and resets each 1s window.
        g = NewGovernor();
        g.RecordTypeBytes(1, 100); g.RecordTypeBytes(2, 300); g.RecordTypeBytes(2, 50);
        var top = g.GetTypeBytesTop(1);
        Check(top.Count == 1 && top[0].Type == 2 && top[0].Bytes == 350);
        g.Tick(1f);
        Check(g.GetTypeBytesTop(5).Count == 0);

        return passed;
    }
}
