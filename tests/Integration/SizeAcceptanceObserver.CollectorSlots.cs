using System;
using System.Collections.Generic;

namespace TitanWorlds.Integration
{
    internal static class CollectorSlots
    {
        internal static IEnumerable<int> Read<T>(IReadOnlyList<T> pool, int cursor, Func<T, bool> isCollector)
            where T : class
        {
            if (pool == null) yield break;
            int limit = Math.Min(cursor, pool.Count);
            for (int slot = 0; slot < limit; slot++)
            {
                T preview = pool[slot];
                if (preview != null && isCollector(preview)) yield return slot;
            }
        }
    }
}
