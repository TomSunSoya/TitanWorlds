using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal sealed class LancerFacilityIndex
    {
        // Both the 50-unit attack and the 150-unit approach use the same fixed world-space cells.
        private const int CellSize = 64;
        private readonly Dictionary<(int X, int Y, int Z), List<int>> cells = new Dictionary<(int, int, int), List<int>>();
        private readonly Dictionary<int, (int X, int Y, int Z)> locations = new Dictionary<int, (int, int, int)>();
        private readonly List<int> nearby = new List<int>();
        private EntityData[] indexedPool;
        private int indexedEnd;

        private static int Cell(double coordinate) => (int)Math.Floor(coordinate / CellSize);

        internal int Select(EntityData[] pool, int cursor, Vector3 center, float range, bool requireWeaponTarget, ref int seed)
        {
            if (pool == null) return 0;
            lock (cells)
            {
                int end = Math.Max(1, Math.Min(cursor, pool.Length));
                if (indexedPool != pool || end < indexedEnd)
                {
                    cells.Clear();
                    locations.Clear();
                    indexedPool = pool;
                    indexedEnd = 1;
                }
                for (int id = indexedEnd; id < end; id++)
                    if (pool[id].id == id) Place(id, pool[id].pos);
                indexedEnd = end;

                nearby.Clear();
                // Float subtraction in the native distance check can round a just-outside coordinate
                // onto the boundary. Include its cell, then use the exact game predicate below.
                double boxRadius = range * 1.000001d;
                int minX = Cell(center.x - boxRadius), maxX = Cell(center.x + boxRadius);
                int minY = Cell(center.y - boxRadius), maxY = Cell(center.y + boxRadius);
                int minZ = Cell(center.z - boxRadius), maxZ = Cell(center.z + boxRadius);
                float rangeSquared = range * range;
                for (int x = minX; x <= maxX; x++)
                for (int y = minY; y <= maxY; y++)
                for (int z = minZ; z <= maxZ; z++)
                {
                    if (!cells.TryGetValue((x, y, z), out var ids)) continue;
                    foreach (int id in ids)
                    {
                        ref EntityData entity = ref pool[id];
                        if (entity.id == id && (!requireWeaponTarget || entity.protoId > 2024) &&
                            (entity.pos - center).sqrMagnitude <= rangeSquared) nearby.Add(id);
                    }
                }

                // Keep the exact ascending-slot reservoir and hive RNG sequence used by the original full scan.
                if (nearby.Count == 0) return 0;
                nearby.Sort();
                int selected = nearby[0];
                for (int i = 1; i < nearby.Count; i++)
                    if (RandomTable.Integer(ref seed, i + 1) == 0) selected = nearby[i];
                return selected;
            }
        }

        internal void Refresh(EntityData[] pool, int id)
        {
            lock (cells)
            {
                // New tail slots and replacement arrays are picked up by the next query.
                if (pool != indexedPool || id <= 0 || id >= indexedEnd) return;
                if (pool[id].id == id) Place(id, pool[id].pos);
                else if (locations.TryGetValue(id, out var old)) Remove(id, old);
            }
        }

        private void Place(int id, Vector3 position)
        {
            var cell = (Cell(position.x), Cell(position.y), Cell(position.z));
            if (locations.TryGetValue(id, out var old))
            {
                if (old == cell) return;
                Remove(id, old);
            }
            if (!cells.TryGetValue(cell, out var ids)) cells.Add(cell, ids = new List<int>());
            ids.Add(id);
            locations.Add(id, cell);
        }

        private void Remove(int id, (int, int, int) cell)
        {
            var ids = cells[cell];
            ids.Remove(id);
            if (ids.Count == 0) cells.Remove(cell);
            locations.Remove(id);
        }
    }
}
