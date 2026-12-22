using System;

namespace TitanWorlds.Api
{
    /// <summary>
    /// The most stars a galaxy may hold, appended suns included. The game's own tables hold 255; a mod that enlarges them
    /// raises this in Awake, before the first generation or load.
    /// </summary>
    public static class StarCapacity
    {
        /// <summary>The game's own limit: its pose buffers end at astro id 25599.</summary>
        public const int Default = 255;

        /// <summary>Past star 2048 (astro id 204899) the game no longer treats an astro as part of the galaxy.</summary>
        public const int Ceiling = 2048;

        private static bool _frozen;

        public static int MaxStars { get; private set; } = Default;

        /// <summary>The GUID of the plugin that raised MaxStars, or null.</summary>
        public static string RaisedBy { get; private set; }

        /// <summary>Raises MaxStars to maxStars (Default .. Ceiling); a value at or below the current one changes nothing.</summary>
        public static void Raise(string guid, int maxStars)
        {
            if (string.IsNullOrWhiteSpace(guid)) throw new ArgumentException("Raising the star capacity needs the plugin GUID.", nameof(guid));
            if (maxStars < Default || maxStars > Ceiling)
                throw new ArgumentOutOfRangeException(nameof(maxStars), $"The star capacity must be between {Default} and {Ceiling}.");
            if (_frozen) throw new InvalidOperationException("The star capacity is fixed once a galaxy was generated or loaded.");
            if (maxStars <= MaxStars) return;
            MaxStars = maxStars;
            RaisedBy = guid;
        }

        /// <summary>Fixes MaxStars; called at the first generation or load.</summary>
        internal static void Freeze() => _frozen = true;
    }
}
