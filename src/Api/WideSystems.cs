using System;
using TitanWorlds.Models;
#if !TW_PORTABLE
using BepInEx;
using BepInEx.Bootstrap;
using TitanWorlds.GameIntegration;
#endif

namespace TitanWorlds.Api
{
    /// <summary>
    /// Wide multi-star systems: every sun of a central system keeps a room clear for its own sphere and hives.
    /// This file holds the rule's numbers; generation and the sun provider both read them from here.
    /// </summary>
    public static class WideSystems
    {
        public const double GapAu = 0.5;
        internal const double RoomPerOrbitScalerAu = 2.5;
        internal const double MaxRoomAu = 6;

        internal const string NeedsProviderForNewGame =
            "Wide multi-star systems need a mod that provides the suns. Turn the option off or install that mod.";

        private static SunProviderId _provider;

        public static bool HasSunProvider => _provider != null;

        internal static string SunProvider => _provider?.Guid;

        /// <summary>The registered provider's identity; null until registered.</summary>
        internal static SunProviderId Provider => _provider;

        /// <summary>Room of a sun with this native orbit scaler: min(2.5 * orbitScaler, 6) AU.</summary>
        internal static double RoomAu(double orbitScaler) => Math.Min(RoomPerOrbitScalerAu * orbitScaler, MaxRoomAu);

        internal static double HiveScale(double orbitScaler)
        {
            double full = RoomPerOrbitScalerAu * orbitScaler;
            return full > 0 ? RoomAu(orbitScaler) / full : 1;
        }

        /// <summary>First planet's inner edge: the system's reach plus the gap.</summary>
        internal static double PlanetStartAu(double reachAu) => reachAu + GapAu;

        /// <summary>Why a new wide design cannot start, or null.</summary>
        internal static string NewGameBlockReason(bool wideDesign) => wideDesign && !HasSunProvider ? NeedsProviderForNewGame : null;

        /// <summary>Why a wide design cannot start or load with the registered provider, or null.</summary>
        internal static string StartBlockReason(bool wideDesign, string savedProvider)
        {
            if (!wideDesign) return null;
            if (string.IsNullOrEmpty(savedProvider)) return NewGameBlockReason(true);
            if (_provider?.Guid == savedProvider) return null;
            return _provider == null
                ? "This save has wide multi-star systems and needs the sun provider " + savedProvider + ". Install it to continue."
                : "This save has wide multi-star systems made with the sun provider " + savedProvider +
                    ", not " + _provider.Guid + ".";
        }

#if !TW_PORTABLE
        private static ISunProvider _instance;

        internal static ISunProvider Instance => _instance;

        /// <summary>Registers the one sun provider; call in Awake. Raise revision when a saved span would mean other stars.</summary>
        public static void RegisterSunProvider(string guid, int revision, ISunProvider provider)
        {
            if (string.IsNullOrWhiteSpace(guid)) throw new ArgumentException("A sun provider needs its plugin GUID.", nameof(guid));
            if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision), "The revision must be at least 1.");
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            if (_provider != null) throw new InvalidOperationException("The sun provider " + _provider.Guid + " is already registered.");
            PluginInfo info = FindPlugin(guid);
            _provider = new SunProviderId
            {
                Guid = guid,
                Name = info?.Metadata.Name ?? guid,
                Version = info?.Metadata.Version.ToString() ?? "",
                Revision = revision
            };
            _instance = provider;
        }

        private static PluginInfo FindPlugin(string guid)
        {
            try { return Chainloader.PluginInfos.TryGetValue(guid, out PluginInfo info) ? info : null; }
            catch (TypeInitializationException) { return null; } // the validation tests run without a chainloader
        }

        /// <summary>True when this host's system (StarData.id of the host) was generated wide.</summary>
        public static bool IsWide(GalaxyData galaxy, int hostStarId) =>
            CentralMultiStarRuntime.TryGet(galaxy, hostStarId, out CentralMultiStarSystem system) && system.Contract.IsWide;

        /// <summary>Room of a sun in AU: min(2.5 * orbitScaler, 6).</summary>
        public static double RoomAu(StarData sun) => RoomAu((double)sun.orbitScaler);

        /// <summary>Room divided by 2.5 * orbitScaler: 1 unless the 6 AU cap applies.</summary>
        public static double HiveScale(StarData sun) => HiveScale((double)sun.orbitScaler);
#endif
    }
}
