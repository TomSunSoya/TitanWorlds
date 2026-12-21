using System;

namespace TitanWorlds.Api
{
    /// <summary>One wide host's suns: stars FirstSunStarId .. FirstSunStarId + SunCount - 1, in member order.</summary>
    public readonly struct SunSpan : IEquatable<SunSpan>
    {
        public SunSpan(int hostStarId, int firstSunStarId, int sunCount)
        {
            HostStarId = hostStarId;
            FirstSunStarId = firstSunStarId;
            SunCount = sunCount;
        }

        public int HostStarId { get; }
        public int FirstSunStarId { get; }
        public int SunCount { get; }

        public bool Equals(SunSpan other) =>
            HostStarId == other.HostStarId && FirstSunStarId == other.FirstSunStarId && SunCount == other.SunCount;

        public override bool Equals(object obj) => obj is SunSpan other && Equals(other);

        public override int GetHashCode() => (HostStarId * 397 ^ FirstSunStarId) * 397 ^ SunCount;
    }
}
