using System;
using System.Reflection;
using TitanWorlds.Api;

namespace TitanWorlds.ValidationTests
{
    internal static class StarCapacityTests
    {
        private const string Guid = "test.capacity";

        public static void Register(Action<string, Action> run)
        {
            run("star capacity starts at the game's 255 with nobody having raised it", Defaults);
            run("star capacity refuses a missing GUID and values outside 255..2048", Bounds);
            run("star capacity only goes up, and the first raiser stays named for a lower value", OnlyUp);
            run("star capacity cannot change once a galaxy was generated or loaded", Frozen);
        }

        /// <summary>Runs with this capacity and puts the static state back; a test-only stand-in for a mod's Raise.</summary>
        internal static void With(int maxStars, Action action) => Isolated(() => Set(maxStars, "test", false), action);

        private static void Defaults() => Isolated(null, () =>
        {
            Check(StarCapacity.MaxStars == 255 && StarCapacity.RaisedBy == null, "default capacity");
            Check(StarCapacity.Default == 255 && StarCapacity.Ceiling == 2048, "documented bounds");
        });

        private static void Bounds() => Isolated(null, () =>
        {
            Throws<ArgumentException>(() => StarCapacity.Raise(null, 300), "no GUID");
            Throws<ArgumentException>(() => StarCapacity.Raise(" ", 300), "blank GUID");
            Throws<ArgumentOutOfRangeException>(() => StarCapacity.Raise(Guid, 254), "below the game's limit");
            Throws<ArgumentOutOfRangeException>(() => StarCapacity.Raise(Guid, 2049), "above the ceiling");
            Check(StarCapacity.MaxStars == 255 && StarCapacity.RaisedBy == null, "refused values change nothing");
            StarCapacity.Raise(Guid, 2048);
            Check(StarCapacity.MaxStars == 2048 && StarCapacity.RaisedBy == Guid, "the ceiling itself is allowed");
        });

        private static void OnlyUp() => Isolated(null, () =>
        {
            StarCapacity.Raise("test.none", 255);
            Check(StarCapacity.RaisedBy == null, "255 raises nothing");
            StarCapacity.Raise("test.first", 1024);
            StarCapacity.Raise("test.second", 512);
            Check(StarCapacity.MaxStars == 1024 && StarCapacity.RaisedBy == "test.first", "a lower value changes nothing");
            StarCapacity.Raise("test.third", 2048);
            Check(StarCapacity.MaxStars == 2048 && StarCapacity.RaisedBy == "test.third", "a higher value wins");
        });

        private static void Frozen() => Isolated(null, () =>
        {
            StarCapacity.Raise(Guid, 1024);
            typeof(StarCapacity).GetMethod("Freeze", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            Throws<InvalidOperationException>(() => StarCapacity.Raise("test.late", 2048), "a higher value after Freeze");
            Throws<InvalidOperationException>(() => StarCapacity.Raise("test.late", 512), "a lower value after Freeze");
            Check(StarCapacity.MaxStars == 1024 && StarCapacity.RaisedBy == Guid, "Freeze keeps the value");
        });

        private static void Isolated(Action setup, Action action)
        {
            int max = StarCapacity.MaxStars;
            string by = StarCapacity.RaisedBy;
            bool frozen = IsFrozen();
            Set(StarCapacity.Default, null, false);
            try
            {
                setup?.Invoke();
                action();
            }
            finally { Set(max, by, frozen); }
        }

        private static void Set(int maxStars, string raisedBy, bool frozen)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            typeof(StarCapacity).GetProperty("MaxStars").GetSetMethod(true).Invoke(null, new object[] { maxStars });
            typeof(StarCapacity).GetProperty("RaisedBy").GetSetMethod(true).Invoke(null, new object[] { raisedBy });
            typeof(StarCapacity).GetField("_frozen", flags).SetValue(null, frozen);
        }

        private static bool IsFrozen() =>
            (bool)typeof(StarCapacity).GetField("_frozen", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        private static void Throws<T>(Action action, string what) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("expected " + typeof(T).Name + " for " + what);
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
