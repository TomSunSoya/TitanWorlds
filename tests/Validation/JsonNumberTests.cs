using System;
using System.Globalization;
using TitanWorlds.Diagnostics;

namespace TitanWorlds.ValidationTests
{
    internal static class JsonNumberTests
    {
        // Seen in the game: Mono's "R" wrote this double as 966.80427764625, which parses to the next lower double.
        private static readonly double MonoMiss = BitConverter.Int64BitsToDouble(0x408E366F291E5C62);

        public static void Register(Action<string, Action> run)
        {
            run("json numbers fall back to G17 where R does not round-trip", FallBack);
            run("json numbers keep R where it round-trips", KeepR);
        }

        private static void FallBack()
        {
            string text = JsonValue.FormatDouble(MonoMiss, _ => "966.80427764625");
            Check(text == "966.80427764625006", "G17 text, got " + text);
            Check(Bits(double.Parse(text, CultureInfo.InvariantCulture)) == Bits(MonoMiss), "G17 parses back to the same bits");
        }

        private static void KeepR()
        {
            foreach (double value in new[] { 0.1, 1.0 / 3, 966.80427764625, -2.5e-300, 123456.789, MonoMiss, -0.0 })
            {
                string r = value.ToString("R", CultureInfo.InvariantCulture);
                Check(JsonValue.FormatDouble(value) == r, "R text kept for " + r);
            }
            Check(JsonValue.Number(0.1).ToJson() == "0.1", "the writer keeps 0.1");
        }

        private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
