using System;
using System.Collections.Generic;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.Migration
{
    // A one-shot generation scope. Never publish the temporary galaxy as a live
    // world, include it in a lobby, or apply a user's current new-game settings.
    internal sealed class MigrationGeneration
    {
        internal const string Context = "TitanWorldsUpgradePreview";
        [ThreadStatic] private static MigrationGeneration running;
        private GameDesc descriptor;
        private P2Contract target;
        private HashSet<int> redraw;
        private bool claimed, complete;

        internal static bool Redraw(P2Contract world, int id) =>
            running != null && ReferenceEquals(running.target, world) && running.redraw.Contains(id);

        internal static P2Contract Claim(GameDesc descriptor)
        {
            var frame = running;
            MigrationPlan.Require(frame != null && !frame.claimed && ReferenceEquals(frame.descriptor, descriptor),
                "This generation did not originate from the active upgrade.");
            frame.claimed = true;
            return frame.target;
        }

        internal static void Finish(P2Contract world)
        {
            MigrationPlan.Require(running != null && running.claimed && ReferenceEquals(running.target, world),
                "Lost the upgrade generation context.");
            running.complete = true;
        }

        internal static GameDesc Copy(GameDesc source)
        {
            var copy = new GameDesc();
            source.CopyTo(copy);
            copy.galaxySeed = source.galaxySeed;
            return copy;
        }

        internal static GalaxyData Generate(GameDesc desc, P2Contract target, IEnumerable<int> changed)
        {
            MigrationPlan.Require(running == null && GenerationContext.Current == GenerationContext.Vanilla,
                "Another generation is running.");
            var frame = new MigrationGeneration
            {
                target = target, descriptor = Copy(desc), redraw = new HashSet<int>(changed)
            };
            int token = GenerationContext.Push(Context, frame.descriptor);
            running = frame;
            try
            {
                GalaxyData galaxy = UniverseGen.CreateGalaxy(frame.descriptor);
                if (!frame.complete)
                {
                    galaxy?.Free();
                    throw new InvalidOperationException("The expected game hooks are unavailable.");
                }
                NativeTerrainNoisePatches.RegisterExpandedGalaxy(galaxy);
                return galaxy;
            }
            finally
            {
                running = null;
                GenerationContext.Pop(token);
            }
        }

        internal static GalaxyData BuildAndReplay(GameDesc desc, MigrationPlan plan, out P2Contract result)
        {
            P2Contract target = plan.Prepare();
            // Fixed layouts replay frozen stars, themes, orbits and surfaces.
            GalaxyData first = Generate(desc, target, target.UsesNaturalLayout ? plan.Changes.Keys : Array.Empty<int>());
            try
            {
                plan.Verify(target);
                target.InputFingerprint = P2ContractJson.ComputeInputFingerprint(target);
                target.ContractSha256 = P2ContractJson.ComputeNewWorldHash(target);
                result = MigrationPlan.Clone(target);
                P2ContractJson.ComputeStoredDigests(result, out string input, out string hash);
                MigrationPlan.Require(target.InputFingerprint == input && target.ContractSha256 == hash,
                    "The serialized upgrade cannot be replayed exactly.");
            }
            finally { first.Free(); }
            // Scans always use the same restoration path as a subsequent real load.
            GalaxyData replay = Generate(desc, result, Array.Empty<int>());
            try
            {
                plan.Verify(result);
                return replay;
            }
            catch { replay.Free(); throw; }
        }
    }
}
