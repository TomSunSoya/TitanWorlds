using System;

namespace TitanWorlds.ValidationTests
{
    internal static class P4PairingTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("P4 saved-clock pairing rejects absent and wrong ticks", ClockNegatives);
            run("P4 absolute pose pairing detects a common group translation", CommonTranslationNegative);
        }

        private static void ClockNegatives()
        {
            P4PairingAssertions.RequireTick(9181, 9181, 0);
            Throws(() => P4PairingAssertions.RequireTick(0, 9181, 0));
            Throws(() => P4PairingAssertions.RequireTick(9181, 9182, 0));
            Throws(() => P4PairingAssertions.RequireTick(9181, 9184, 2));
        }

        private static void CommonTranslationNegative()
        {
            double[,] expected = { { 100000, 5000, -100000 }, { -100000, -5000, 100000 } };
            for (int i = 0; i < 2; i++)
            {
                P4PairingAssertions.RequirePosition(expected[i, 0], expected[i, 1], expected[i, 2],
                    expected[i, 0], expected[i, 1], expected[i, 2], 5);
                int member = i;
                Throws(() => P4PairingAssertions.RequirePosition(expected[member, 0], expected[member, 1], expected[member, 2],
                    expected[member, 0] + 1000, expected[member, 1] + 1000, expected[member, 2] + 1000, 5));
            }
        }

        private static void Throws(Action test)
        {
            try { test(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("The deliberately wrong clock or common translation passed pairing validation.");
        }
    }
}
