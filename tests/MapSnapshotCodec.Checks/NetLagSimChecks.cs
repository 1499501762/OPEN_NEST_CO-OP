using OpenNestCoop.Net;

internal static class NetLagSimChecks
{
    internal static int Run()
    {
        int passed = 0;
        void Check(bool ok) { if (!ok) throw new Exception("NetLagSim check failed"); passed++; }

        UnityEngine.Time.realtimeSinceStartup = 0f;
        UnityEngine.Random.NextInt = 0;

        // Unconfigured: everything passes through and nothing is queued.
        NetLagSim.Reset();
        Check(NetLagSim.AllowSend(99999, false));
        Check(!NetLagSim.Enqueue(1, new byte[] { 1 }));
        int delivered = 0;
        NetLagSim.Flush((_, _) => delivered++);
        Check(delivered == 0);

        // Packet cap applies to unreliable only; reliable uses the 1MB Steam limit.
        NetLagSim.Configure(0, 0, 0, 1200, 0);
        Check(!NetLagSim.Enabled);
        Check(NetLagSim.AllowSend(1200, false));
        Check(!NetLagSim.AllowSend(1201, false));
        Check(NetLagSim.AllowSend(1201, true));
        Check(!NetLagSim.AllowSend(1048577, true));

        // Unreliable loss simulation.
        NetLagSim.Configure(0, 0, 0, 0, 50);
        UnityEngine.Random.NextInt = 49;
        Check(!NetLagSim.AllowSend(100, false));
        UnityEngine.Random.NextInt = 50;
        Check(NetLagSim.AllowSend(100, false));
        UnityEngine.Random.NextInt = 0;
        Check(NetLagSim.AllowSend(100, true));

        // Bandwidth token bucket depletes and refills with elapsed time.
        UnityEngine.Time.realtimeSinceStartup = 0f;
        NetLagSim.Configure(0, 0, 1, 0, 0);
        Check(NetLagSim.AllowSend(1024, true));
        Check(!NetLagSim.AllowSend(1, true));
        UnityEngine.Time.realtimeSinceStartup = 0.5f;
        Check(NetLagSim.AllowSend(512, true));
        Check(!NetLagSim.AllowSend(1, true));

        // Latency queue: packets deliver only after the configured delay.
        UnityEngine.Time.realtimeSinceStartup = 0f;
        NetLagSim.Configure(100, 0, 0, 0, 0);
        Check(NetLagSim.Enabled);
        var received = new List<ulong>();
        Check(NetLagSim.Enqueue(7, new byte[] { 1 }));
        NetLagSim.Flush((from, _) => received.Add(from));
        Check(received.Count == 0);
        UnityEngine.Time.realtimeSinceStartup = 0.09f;
        NetLagSim.Flush((from, _) => received.Add(from));
        Check(received.Count == 0);
        UnityEngine.Time.realtimeSinceStartup = 0.1f;
        NetLagSim.Flush((from, _) => received.Add(from));
        Check(received.Count == 1 && received[0] == 7);

        // Jitter adds the configured random delay on top of base lag (stub returns midpoint 25ms).
        UnityEngine.Time.realtimeSinceStartup = 0f;
        NetLagSim.Configure(0, 50, 0, 0, 0);
        Check(NetLagSim.Enqueue(9, new byte[] { 2 }));
        UnityEngine.Time.realtimeSinceStartup = 0.02f;
        NetLagSim.Flush((_, _) => delivered++);
        Check(delivered == 0);
        UnityEngine.Time.realtimeSinceStartup = 0.03f;
        NetLagSim.Flush((_, _) => delivered++);
        Check(delivered == 1);

        // Reset drops queued packets but keeps the configuration.
        UnityEngine.Time.realtimeSinceStartup = 0f;
        NetLagSim.Configure(100, 0, 0, 0, 0);
        Check(NetLagSim.Enqueue(3, new byte[] { 3 }));
        NetLagSim.Reset();
        UnityEngine.Time.realtimeSinceStartup = 1f;
        int afterReset = 0;
        NetLagSim.Flush((_, _) => afterReset++);
        Check(afterReset == 0);

        return passed;
    }
}
