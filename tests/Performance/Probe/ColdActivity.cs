using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TitanWorlds.Performance
{
    internal sealed partial class PerformanceProbePlugin
    {
        private string readyActivity, firstActivity;
        private long laterRegisterTick = -1;
        private int laterPlanet, laterItem, laterProduct, laterConsumption;

        // Only used in the separately bound cold observer. A level register
        // from the save tick is not a prediction of the next native event.
        // Preserve every machine's cycle, bonus cycle and active bit so a
        // zero-register frame can be independently checked without guessing.
        private string WriteActivity(string fileName, List<CheckpointPlanetRow> rows)
        {
            if (!BitConverter.IsLittleEndian) throw new NotSupportedException("Expected little-endian host");
            string path = Path.Combine(runDir, fileName);
            var block = new int[7 * 4096];
            var bytes = new byte[sizeof(int) * block.Length];
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int n = 0;
                void Flush()
                {
                    Buffer.BlockCopy(block, 0, bytes, 0, n * sizeof(int));
                    output.Write(bytes, 0, n * sizeof(int));
                    n = 0;
                }
                foreach (var row in rows.OrderBy(r => r.PlanetId))
                {
                    var system = GameMain.galaxy.PlanetById(row.PlanetId).factory.factorySystem;
                    int observed = 0;
                    for (int i = 1; i < system.assemblerCursor; i++)
                    {
                        ref AssemblerComponent a = ref system.assemblerPool[i];
                        if (a.id != i) continue;
                        block[n++] = row.PlanetId;
                        block[n++] = i;
                        block[n++] = a.entityId;
                        block[n++] = a.recipeId;
                        block[n++] = a.cycleCount;
                        block[n++] = a.extraCycleCount;
                        block[n++] = a.replicating ? 1 : 0;
                        observed++;
                        if (n == block.Length) Flush();
                    }
                    if (observed != row.Assemblers) throw new InvalidDataException("Cold activity coverage");
                }
                if (n > 0) Flush();
            }
            return HashFile(path);
        }

        private static readonly int[] ProductionItems = { 1001, 1002, 1101, 1104, 1201, 1301 };

        private void ObserveLaterRegisters(long tick)
        {
            if (laterRegisterTick >= 0 || tick <= coldNativeFirstFrameTick || tick > coldNativeFirstFrameTick + 300) return;
            foreach (var row in ColdNativeFirstFrameRows)
            {
                PlanetFactory factory = GameMain.galaxy.PlanetById(row.PlanetId).factory;
                var stat = GameMain.data.statistics.production.factoryStatPool[factory.index];
                if (stat?.productRegister == null || stat.consumeRegister == null) continue;
                foreach (int id in ProductionItems)
                {
                    if (id >= stat.productRegister.Length || id >= stat.consumeRegister.Length) continue;
                    int output = stat.productRegister[id], input = stat.consumeRegister[id];
                    if (output <= 0 && input <= 0) continue;
                    laterRegisterTick = tick;
                    laterPlanet = row.PlanetId;
                    laterItem = id;
                    laterProduct = output;
                    laterConsumption = input;
                    return;
                }
            }
        }
    }
}
