using System;
using System.Linq;
using TitanWorlds.Integration;

namespace TitanWorlds.ValidationTests
{
    internal static class SizeCollectorObserverTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("blueprint collector scan observes all active slots past non-collector entries", MultipleCollectorSlots);
            run("blueprint collector scan accepts empty and shortened native pools", PartialPools);
        }

        private static void MultipleCollectorSlots()
        {
            Slot[] pool = { new Slot(2103, 7), null, new Slot(2105, 4), new Slot(2105, -1), new Slot(2105, 8), new Slot(2105, 5) };
            Assert(CollectorSlots.Read(pool, 5, IsCollector).SequenceEqual(new[] { 2, 4 }));
        }

        private static void PartialPools()
        {
            Slot[] pool = { null, new Slot(2105, 4) };
            Assert(!CollectorSlots.Read<Slot>(null, 5, IsCollector).Any());
            Assert(!CollectorSlots.Read(pool, 0, IsCollector).Any());
            Assert(CollectorSlots.Read(pool, 7, IsCollector).SequenceEqual(new[] { 1 }));
        }

        private static bool IsCollector(Slot value) => value.Item == 2105 && value.NativeModelId > 0;

        private static void Assert(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Observed preview slots differ from the occupied collector slots in the validated prefix.");
        }

        private sealed class Slot
        {
            internal Slot(int item, int model) { Item = item; NativeModelId = model; }
            internal int Item { get; }
            internal int NativeModelId { get; }
        }
    }
}
