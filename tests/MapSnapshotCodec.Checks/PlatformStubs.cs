namespace OpenNestCore.Logging
{
    internal static class CoopLog
    {
        internal static void Debug(string key, Func<string> message, float intervalSec = 0f) { }
        internal static void Info(string key, Func<string> message, float intervalSec = 0f) { }
        internal static void Warn(string key, Func<string> message, float intervalSec = 0f) { }
        internal static void Error(string key, Func<string> message, float intervalSec = 0f) { }
    }
}

// Deterministic stand-ins for the only Unity calls made by NetLagSim.
namespace UnityEngine
{
    internal static class Time
    {
        internal static float realtimeSinceStartup;
    }

    internal static class Random
    {
        internal static int NextInt;
        internal static int Range(int min, int max) => Math.Clamp(NextInt, min, max - 1);
        internal static float Range(float min, float max) => min + (max - min) * 0.5f;
    }
}
