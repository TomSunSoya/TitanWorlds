using System;
using static TitanWorlds.Migration.GalaxyDependencyIndex;

namespace TitanWorlds.Migration
{
    internal static class CombatReferences
    {
        // Only live slots count. An attack can reference the planet solely via
        // its caster, a shield, an old missile target or an in-flight payload.
        internal static void Collect(SpaceSector space, GalaxyDependencyIndex index)
        {
            void Block(int astro) => index.Mark(astro, Protection.Combat);
            Visit(space.spaceRuins, r => Block(r.astroId));
            Visit(space.combatSpaceSystem?.fleets, f => Block(f.target.astroId));
            SkillSystem skills = space.skillSystem;
            if (skills == null) return;
            Visit(skills.combatStats, s =>
            {
                Block(s.originAstroId); Block(s.astroId); Block(s.lastCaster.astroId);
            });
            void Shot(int astro, int field, SkillTarget caster, SkillTarget target)
            {
                Block(astro); Block(field); Block(caster.astroId); Block(target.astroId);
            }
            void Projectile(GeneralProjectile p) => Shot(p.astroId, p.atfAstroId, p.caster, p.target);
            void Laser(SpaceLaserOneShot p) => Shot(p.astroId, p.atfAstroId, p.caster, p.target);
            void Sweep(SpaceLaserSweep p) => Shot(p.astroId, p.atfAstroId, p.caster, default);
            void Missile(GeneralMissile p) => Shot(p.nearAstroId, p.lastTargetCurrentAstroId, p.caster, p.target);
            Visit(skills.generalProjectiles, Projectile);
            Visit(skills.spaceLaserOneShots, Laser);
            Visit(skills.spaceLaserSweeps, Sweep);
            Visit(skills.explosiveUnitBombs, p => Shot(p.nearPlanetAstroId, 0, p.caster, default));
            Visit(skills.emCapsuleBombs, p => Shot(p.nearPlanetAstroId, 0, p.caster, default));
            Visit(skills.liquidBombs, p => Shot(p.nearPlanetAstroId, 0, p.caster, default));
            Visit(skills.turretPlasmas, Projectile);
            Visit(skills.turretLocalPlasmas, Projectile);
            Visit(skills.turretMissiles, Missile);
            Visit(skills.dfsTowerPlasmas, Projectile);
            Visit(skills.dfsTowerLasers, Laser);
            Visit(skills.lancerSpacePlasma, Projectile);
            Visit(skills.lancerLaserOneShots, Laser);
            Visit(skills.lancerLaserSweeps, Sweep);
            Visit(skills.humpbackProjectiles, p => Shot(p.astroId, p.atfAstroId, p.caster, p.target));
            Visit(skills.warshipTypeFLasers, Laser);
            Visit(skills.warshipTypeFPlasmas, Projectile);
            Visit(skills.warshipTypeAPlasmas, Projectile);
            Visit(skills.mechaSpaceGaussProjectiles, Projectile);
            Visit(skills.mechaSpaceLaserOneShots, Laser);
            Visit(skills.mechaSpaceCannonades, p => Shot(p.astroId, 0, p.caster, default));
            Visit(skills.mechaPlasmas, Projectile);
            Visit(skills.mechaMissiles, Missile);
            Visit(skills.mechaShieldBursts, p => Shot(p.astroId, 0, p.caster, default));
        }

        private static void Visit<T>(DataPool<T> pool, Action<T> visit) where T : struct, IPoolElement
        {
            if (pool != null) Visit(pool.buffer, pool.cursor, visit);
        }

        private static void Visit<T>(DataPoolRenderer<T> pool, Action<T> visit) where T : struct, IPoolElement
        {
            if (pool != null) Visit(pool.buffer, pool.cursor, visit);
        }

        private static void Visit<T>(T[] buffer, int cursor, Action<T> visit) where T : struct, IPoolElement
        {
            CheckPool(buffer, cursor);
            for (int i = 1; i < cursor; i++)
            {
                T entry = buffer[i];
                if (entry.ID == 0) continue;
                Check(entry.ID == i);
                visit(entry);
            }
        }
    }
}
