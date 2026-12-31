using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace TitanWorlds.Bench
{
    // Private Player observer. The caller supplies a test fixture's synchronous
    // dispatch and calls Step from FixedUpdate, then Write outside the interval.
    internal sealed class AssaultObservation
    {
        private readonly long firstTick;
        private readonly Action dispatch;
        private readonly Sample[] rows;
        private int count;
        private Exception failure;

        private struct Sample
        {
            internal int Assaulting, Units, Beams, Entities, MechaHp, Damaged;
            internal long CurrentHp, MaximumHp;
        }

        internal AssaultObservation(long firstTick, int duration, Action dispatch)
        {
            if (firstTick <= 0 || duration <= 0) throw new ArgumentOutOfRangeException();
            this.firstTick = firstTick;
            this.dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
            rows = new Sample[duration];
        }

        internal bool Done => count == rows.Length || failure != null;

        internal void Step()
        {
            if (Done) return;
            try
            {
                long tick = GameMain.gameTick;
                long next = firstTick + count;
                if (tick < next) return;
                if (tick != next || !GameMain.isRunning || DSPGame.IsMenuDemo || GameMain.isLoading)
                    throw new InvalidOperationException($"Expected active tick {next}, observed {tick}.");
                if (count == 0) dispatch();

                var f = GameMain.localPlanet.factory;
                ref Sample row = ref rows[count];
                row.MechaHp = GameMain.mainPlayer.mecha.hp;
                row.Entities = f.entityCount;
                var bases = f.enemySystem.bases;
                for (int i = 1; i < bases.cursor; i++)
                {
                    var b = bases.buffer[i];
                    if (b != null && b.id == i) row.Assaulting += b.totalAssaultingUnitCount;
                }
                var units = f.enemySystem.units;
                for (int i = 1; i < units.cursor; i++)
                    if (units.buffer[i].id == i) row.Units++;
                var stats = f.skillSystem.combatStats;
                for (int i = 1; i < stats.cursor; i++)
                {
                    var s = stats.buffer[i];
                    if (s.id != i || s.astroId != f.planetId || s.hpMax <= 0) continue;
                    row.MaximumHp += s.hpMax;
                    row.CurrentHp += s.hp;
                    if (s.hp < s.hpMax) row.Damaged++;
                }
                var rays = f.skillSystem.raiderLasers;
                if (rays != null)
                    for (int i = 1; i < rays.cursor; i++)
                        if (rays.buffer[i].id == i) row.Beams++;
                count++;
            }
            catch (Exception e) { failure = e; }
        }

        internal void Write(string path)
        {
            if (failure != null) throw new InvalidOperationException("Invalid observation", failure);
            if (count != rows.Length) throw new InvalidOperationException("Incomplete battle window");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var output = new StreamWriter(file, new UTF8Encoding(false));
            output.WriteLine("tick\tassaulting\tunits\tbeams\tentities\tmechaHp\tdamaged\tcurrentHp\tmaximumHp");
            bool sawAttack = false, sawBeam = false, sawDamage = false;
            for (int i = 0; i < count; i++)
            {
                ref Sample v = ref rows[i];
                sawAttack |= v.Assaulting > 0;
                sawBeam |= v.Beams > 0;
                sawDamage |= v.Damaged > 0;
                output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}",
                    firstTick + i, v.Assaulting, v.Units, v.Beams, v.Entities, v.MechaHp,
                    v.Damaged, v.CurrentHp, v.MaximumHp));
            }
            if (!sawAttack || !sawBeam || !sawDamage)
                throw new InvalidOperationException("Attack, beam and damage are required");
        }
    }
}
