using System;

namespace OpenNestCoop.GameSync;

// Mission wire tags: @m: exact native graph MissionID, @c: custom mission, @n: legacy scene name.
internal static class MissionIdentity
{
    internal static bool IsMissionTag(string tag)
        => tag != null && tag.StartsWith("@m:", StringComparison.Ordinal);

    internal static string ForMission(string missionId) => "@m:" + missionId;

    internal static string Unwrap(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return tag;
        if (tag.StartsWith("@c:", StringComparison.Ordinal)
            || tag.StartsWith("@n:", StringComparison.Ordinal)
            || IsMissionTag(tag))
            return tag.Substring(3);
        return tag;
    }

    // @m: must match the exact native MissionID; legacy tags still accept scene name or MissionID.
    internal static bool MatchesScene(string tag, string currentSceneName, string currentMissionId)
    {
        string raw = Unwrap(tag);
        return IsMissionTag(tag)
            ? currentMissionId == raw
            : currentSceneName == raw || currentMissionId == raw;
    }
}
