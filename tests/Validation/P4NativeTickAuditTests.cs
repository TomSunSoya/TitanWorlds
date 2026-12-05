using System;

namespace TitanWorlds.ValidationTests
{
    internal static class P4NativeTickAuditTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("p4 full tick audit accepts original sequential clock and player/factory work", AcceptsContinuousTicks);
            run("p4 full tick audit rejects skipped clock and missing or duplicate native work", RejectsIncompleteSimulation);
        }

        static void AcceptsContinuousTicks()
        {
            var audit = new P4NativeTickAudit(100);
            Check(!audit.Observe(100, 0, 0));
            for (long i = 1; i <= 1000; i++) Check(audit.Observe(100 + i, i, i));
            Check(audit.NativeTicks == 1000 && !audit.Observe(1100, 1000, 1000));
        }

        static void RejectsIncompleteSimulation()
        {
            Reject(102, 1, 1);
            Reject(99, 1, 1);
            Reject(101, 0, 1);
            Reject(101, 1, 0);
            Reject(101, 2, 1);
            Reject(100, 1, 0);
        }

        static void Reject(long tick, long player, long factory)
        {
            try { new P4NativeTickAudit(100).Observe(tick, player, factory); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Incomplete continuous simulation was accepted.");
        }

        static void Check(bool value)
        {
            if (!value) throw new InvalidOperationException("Continuous native tick audit failed.");
        }
    }
}
