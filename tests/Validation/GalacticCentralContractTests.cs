using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class GalacticCentralContractTests
    {
        private const int WitnessSeed = 12345678;

        internal static void Register(Action<string, Action> run)
        {
            run("galactic native host generation matches independently sampled 20/64/80 rosters",
                P5DysonUiTests.WithReferences(NativeRosterMatrix));
            run("galactic count cap and per-host ownership survive reverse preparation and separate galaxies",
                P5DysonUiTests.WithReferences(OrderAndOwnership));
            run("galactic v6 pair regenerates every group and exact member poses at the saved tick",
                P5DysonUiTests.WithReferences(PairedRoundTrip));
            run("galactic v6 rejects missing, swapped, duplicated and mismatched census or pair fields",
                P5DysonUiTests.WithReferences(RejectCorruption));
            run("galactic v7 user configuration and legacy v6 birth-only design preserve different semantics",
                P5DysonUiTests.WithReferences(ProfileVersions));
            run("galactic native primary type, mass, light and resource opportunity survive grouped generation",
                P5DysonUiTests.WithReferences(PrimaryFieldsAndRareMembers));
            run("galactic system contract clone deep-copies Edit and nested mutable arrays",
                P5DysonUiTests.WithReferences(CloneIsolatesEditAndArrays));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CloneIsolatesEditAndArrays()
        {
            // 1. Null Edit clone stays null and matches exact digest.
            var plain = Generate(WitnessSeed, 20, 3);
            try
            {
                GalacticSystemContract origNull = plain.World.Galactic.Systems[1];
                Check(origNull.Edit == null, "expected unedited system row");
                GalacticSystemContract copyNull = origNull.Clone();
                Check(copyNull.Edit == null && origNull.SameExact(copyNull) && origNull.HasSameDraw(copyNull),
                    "null Edit clone mismatch");
            }
            finally { CentralMultiStarRuntime.Unregister(plain.Galaxy); }

            // 2. Non-null Edit clone isolates HostEdit, Members[], Rolls[], StellarSeed, and DeepClone().
            var edited = Generate(WitnessSeed, 20, 3);
            try
            {
                var edit = new HostEdit
                {
                    HostId = 2,
                    NativeSeed = edited.Galaxy.stars[1].seed,
                    Members = new[] { StarChoice.Auto, StarChoice.M, StarChoice.K },
                    Rolls = new[] { 0, 2, 5 }
                };
                edited.World.Edits = new GalaxyEdits(WitnessSeed, 20);
                edited.World.Edits.Hosts.Add(2, edit);
                var sampled = GalacticSystemContract.Sample(edited.Galaxy.stars[1], edited.World, count: 3);
                string beforeJson = sampled.ToJson().ToJson();
                int beforeSeed1 = sampled.StellarSeed(1);
                int beforeSeed2 = sampled.StellarSeed(2);

                GalacticSystemContract clone = sampled.Clone();
                Check(clone.Edit != null && !ReferenceEquals(clone.Edit, sampled.Edit), "Edit reference must not be shared");
                Check(!ReferenceEquals(clone.Edit.Members, sampled.Edit.Members), "Edit.Members array must not be shared");
                Check(!ReferenceEquals(clone.Edit.Rolls, sampled.Edit.Rolls), "Edit.Rolls array must not be shared");
                Check(clone.ToJson().ToJson() == beforeJson &&
                    clone.StellarSeed(1) == beforeSeed1 && clone.StellarSeed(2) == beforeSeed2,
                    "Clone digest or StellarSeed changed before mutation");

                // Mutate clone -> original untouched.
                clone.Edit.Members[1] = StarChoice.O;
                clone.Edit.Rolls[1] = 99;
                clone.Edit.Rolls[2] = 77;
                Check(sampled.Edit.Members[1] == StarChoice.M && sampled.Edit.Rolls[1] == 2 &&
                    sampled.Edit.Rolls[2] == 5 && sampled.StellarSeed(1) == beforeSeed1 &&
                    sampled.StellarSeed(2) == beforeSeed2 && sampled.ToJson().ToJson() == beforeJson,
                    "mutating clone corrupted original GalacticSystemContract.Edit");

                // Mutate original -> second clone untouched.
                GalacticSystemContract clone2 = sampled.Clone();
                sampled.Edit.Members[2] = StarChoice.WhiteDwarf;
                sampled.Edit.Rolls[2] = 123;
                Check(clone2.Edit.Members[2] == StarChoice.K && clone2.Edit.Rolls[2] == 5 &&
                    clone2.StellarSeed(2) == beforeSeed2 && clone2.ToJson().ToJson() == beforeJson,
                    "mutating original corrupted cloned GalacticSystemContract.Edit");

                // Restore and verify top-level P2Contract.DeepClone() also isolates Edit.
                sampled.Edit.Members[2] = StarChoice.K;
                sampled.Edit.Rolls[2] = 5;
                edited.World.Galactic.Systems[1] = sampled;
                P2Contract worldCopy = edited.World.DeepClone();
                worldCopy.Galactic.Systems[1].Edit.Members[1] = StarChoice.BlueGiant;
                worldCopy.Galactic.Systems[1].Edit.Rolls[1] = 55;
                Check(edited.World.Galactic.Systems[1].Edit.Members[1] == StarChoice.M &&
                    edited.World.Galactic.Systems[1].Edit.Rolls[1] == 2 &&
                    edited.World.Galactic.Systems[1].StellarSeed(1) == beforeSeed1,
                    "P2Contract.DeepClone leaked mutable Edit state");
            }
            finally { CentralMultiStarRuntime.Unregister(edited.Galaxy); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeRosterMatrix()
        {
            foreach (var (count, single, binary, triple) in new[] { (20, 8, 7, 5), (64, 30, 22, 12), (80, 39, 26, 15) })
            {
                var fixture = Generate(WitnessSeed, count, 3);
                int[] counts = new[] { single, binary, triple, 0 };
                Check(Enumerable.Range(1, 4).All(n =>
                    fixture.World.Galactic.Systems.Count(row => row.Count == n) == counts[n - 1]), "native witness multiplicity");
                Check(fixture.World.Galactic.Systems.Length == count && fixture.World.Galactic.Systems[0].Count == 3,
                    "native host count and birth hierarchy");
                Console.WriteLine($"TW_GALACTIC_ROSTER seed={WitnessSeed} systems={count} cap=3 counts={single}/{binary}/{triple}/0 " +
                    string.Join(" ", fixture.World.Galactic.Systems.Select(Describe)));
                CentralMultiStarRuntime.Unregister(fixture.Galaxy);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OrderAndOwnership()
        {
            for (int cap = 1; cap <= 4; cap++)
            {
                var forward = Generate(WitnessSeed, 20, cap);
                var reverse = Generate(WitnessSeed, 20, cap, reverse: true);
                Check(forward.World.InputFingerprint == reverse.World.InputFingerprint, "host order cannot change a draw or its derived system");
                foreach (GalacticSystemContract row in forward.World.Galactic.Systems)
                {
                    StarData host = forward.Galaxy.stars[row.HostId - 1];
                    Check(row.Count <= cap && (!row.IsBirth || row.Count == cap), "draw cap");
                    Check(CentralMultiStarRuntime.TryGet(host, out CentralMultiStarSystem registered) == (row.Count > 1),
                        "exact host owns its group");
                    if (registered == null) continue;
                    Check(ReferenceEquals(registered.Contract, row.Central) &&
                        !ReferenceEquals(registered.Contract, reverse.World.Galactic.ForHost(row.HostId).Central),
                        "same ID belongs to its own galaxy");
                    Check(!CentralMultiStarRuntime.TryGet(new StarData { galaxy = forward.Galaxy, id = row.HostId }, out _),
                        "detached record cannot claim a group");
                    Check(registered.VisualMembers.All(member => member.galaxy == null),
                        "companions never enter the native host array");
                }
                CentralMultiStarRuntime.Unregister(forward.Galaxy);
                Check(!CentralMultiStarRuntime.Enumerate(forward.Galaxy).Any() &&
                    CentralMultiStarRuntime.MatchesContract(reverse.Galaxy, reverse.World),
                    "cleanup removes only one galaxy");
                CentralMultiStarRuntime.Unregister(reverse.Galaxy);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PairedRoundTrip()
        {
            var created = Generate(WitnessSeed, 20, 3);
            string path = Path.Combine(Path.GetTempPath(), "titanworlds-galactic-" + Guid.NewGuid().ToString("N") + ".dsv");
            try
            {
                File.WriteAllText(path, "synthetic main-save bytes");
                string hash = SaveMetadataStore.HashFile(path);
                SaveMetadataStore.WriteAtomic(SaveMetadataStore.SidecarPath(path),
                    SaveMetadataStore.Serialize(created.World, hash, new FileInfo(path).Length, "offline"));
                var parsed = SaveMetadataStore.Load(path, hash);
                Check(parsed.Contract != null && parsed.Error == null, "v6 sidecar round-trip " + parsed.Error);
                var restored = Generate(WitnessSeed, 20, 3, restored: parsed.Contract);
                Check(P2ContractJson.FromRoundTrip(parsed.Contract).Get("schemaVersion").AsInt() == 6 &&
                    P2ContractJson.ComputeContractSha256(parsed.Contract) == created.World.ContractSha256, "canonical v6 contract");
                for (int i = 0; i < 20; i++)
                {
                    GalacticSystemContract original = created.World.Galactic.Systems[i];
                    GalacticSystemContract loaded = restored.World.Galactic.Systems[i];
                    Check(original.HasSameDraw(loaded), "restored draw");
                    if (original.Central == null) continue;
                    Check(CentralMultiStarRuntime.TryGet(restored.Galaxy, i + 1, out var runtime) &&
                        ReferenceEquals(runtime.Contract, loaded.Central), "runtime uses frozen contract after comparison");
                    for (int k = 0; k < original.Count; k++)
                        Check((original.Central.PositionsAt(360123)[k] - loaded.Central.PositionsAt(360123)[k]).Length == 0,
                            "exact position at the same save tick");
                }
                Check(SaveMetadataStore.Load(path, new string('0', 64)).Contract == null, "wrong paired main save");
                CentralMultiStarRuntime.Unregister(restored.Galaxy);
            }
            finally
            {
                File.Delete(SaveMetadataStore.SidecarPath(path));
                File.Delete(path);
                CentralMultiStarRuntime.Unregister(created.Galaxy);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RejectCorruption()
        {
            var fixture = Generate(WitnessSeed, 20, 3);
            try
            {
                JsonValue doc = P2ContractJson.FromRoundTrip(fixture.World);
                doc.Get("galactic").Get("systems").Items.RemoveAt(1);
                Reject(() => P2ContractJson.FromJson(doc), "omitted host");
                JsonValue other = P2ContractJson.FromRoundTrip(fixture.World);
                var rows = other.Get("galactic").Get("systems").Items;
                rows[1] = rows[0];
                Reject(() => P2ContractJson.FromJson(other), "duplicated host");
                JsonValue swapped = P2ContractJson.FromRoundTrip(fixture.World);
                var order = swapped.Get("galactic").Get("systems").Items;
                (order[1], order[2]) = (order[2], order[1]);
                Reject(() => P2ContractJson.FromJson(swapped), "host substitution/reordering");
                string canonical = P2ContractJson.ToCanonicalJson(fixture.World);
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(canonical.Replace(GalacticMultiplicity.Version, "unknown"))),
                    "unknown draw rules");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(canonical.Replace("\"initialCount\":3", "\"initialCount\":4"))),
                    "altered count");
            }
            finally { CentralMultiStarRuntime.Unregister(fixture.Galaxy); }
        }

        private static void ProfileVersions()
        {
            var settings = NewGameSettings.CreateNewGeneration(astrophysicalRules: null);
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateCentralTemplate(3);
            string old = UserProfileJson.Serialize(settings);
            Check(JsonValue.Parse(old).Get("schemaVersion").AsInt() == 6 &&
                !UserProfileJson.Parse(old).Master.UsesGalaxyMultiplicity, "old central profile is birth-only");
            foreach (int cap in new[] { 1, 3, 4 })
            {
                settings.Master = MasterDesign.CreateGalacticTemplate(cap);
                if (cap > 1) settings.Master.Stars[1].StellarType = MasterStellarType.BlackHole;
                if (cap > 1) settings.Master.Stars[1].Spectrum = MasterSpectrum.Vanilla;
                string json = UserProfileJson.Serialize(settings);
                var restored = UserProfileJson.Parse(json);
                Check(JsonValue.Parse(json).Get("schemaVersion").AsInt() == 7 && restored.Master.UsesGalaxyMultiplicity &&
                    restored.Master.AutoFitCentralOrbits == (cap > 1) && restored.Master.Stars.Length == cap &&
                    UserProfileJson.Serialize(restored) == json, "v7 explicit options and canonical fields");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void LegacyCenterPair(string path)
        {
            string hash = SaveMetadataStore.HashFile(path);
            const string archivedBinary = "2232b9fe69dfdb88dad9e1763554b2a9cdd4920a94270c695563c6dff9c344bc";
            const string archivedMetadata = "2b88652c3e08de5f95265503a7b3f68b3221359cad74a623affe81d363037b06";
            string sidecar = SaveMetadataStore.SidecarPath(path);
            Check(hash == archivedBinary && SaveMetadataStore.HashFile(sidecar) == archivedMetadata,
                "expected documented 0.7.1 non-sandbox binary fixture and its exact sidecar");
            // Unity Mono and .NET 10 render some round-trip decimal tokens differently.
            // Pin the archived file bytes here, then exercise the production v5 reader
            // and exact stellar regeneration on .NET without re-hashing Mono's decimals.
            JsonValue envelope = JsonValue.Parse(File.ReadAllText(sidecar));
            P2Contract world = P2ContractJson.FromJson(envelope.Get("contract"));
            Check(envelope.Get("mainSaveSha256").AsString() == hash && world.Central != null &&
                world.Galactic == null && !world.Input.IsSandboxMode, "archived v5 schema and mode");
            var desc = new GameDesc
            {
                galaxySeed = world.Input.Seed, starCount = world.Input.RequestedStarCount,
                starNameLCID = world.Input.StarNameLcid, isPeaceMode = true
            };
            GalaxyData galaxy = NativeHosts(desc);
            try
            {
                foreach (StarData host in galaxy.stars)
                {
                    CentralMultiStarSystem group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world, restoring: true);
                    CentralMultiStarRuntime.Finish(galaxy, group, world.Stars[host.index], world, restoring: true);
                    Check((group != null) == (host.id == 1), "archived outside host stays single");
                }
                Check(CentralMultiStarRuntime.MatchesContract(galaxy, world) &&
                    Math.Abs(world.Central.DysonLumino - 1.771) < 1e-6, "archived binary golden energy and registration");
            }
            finally { CentralMultiStarRuntime.Unregister(galaxy); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PrimaryFieldsAndRareMembers()
        {
            foreach (var (seed, id, type) in new[]
            {
                (1, 5, EStarType.GiantStar), (1, 13, EStarType.GiantStar), (1, 18, EStarType.WhiteDwarf),
                (2, 19, EStarType.NeutronStar), (4, 20, EStarType.BlackHole)
            })
            {
                var fixture = Generate(seed, 20, 4);
                StarData host = fixture.Galaxy.stars[id - 1];
                GalacticSystemContract row = fixture.World.Galactic.ForHost(id);
                Check(row.Central != null && row.PrimaryType == type && host.type == type &&
                    row.PrimaryMass == host.mass && row.Central.Members[0].Luminosity == host.luminosity &&
                    row.Central.Members[0].ResourceCoef == host.resourceCoef, "native grouped primary " + id);
                CentralMultiStarRuntime.Unregister(fixture.Galaxy);
            }
            foreach (var (seed, id, member, type) in new[]
            {
                (6, 17, 2, EStarType.WhiteDwarf), (27, 2, 1, EStarType.MainSeqStar), (35, 16, 1, EStarType.GiantStar),
                (102, 3, 1, EStarType.NeutronStar), (128, 15, 1, EStarType.BlackHole)
            })
            {
                var fixture = Generate(seed, 20, 4);
                CentralStarMember star = fixture.World.Galactic.ForHost(id).Central.Members[member];
                Check(star.Type == type && (seed != 27 || star.Spectr == ESpectrType.O) &&
                    (type != EStarType.BlackHole || (star.Temperature == 0 && star.DiskRadius > 0)),
                    "native grouped companion " + seed);
                CentralMultiStarRuntime.Unregister(fixture.Galaxy);
            }
        }

        // Runs the exact managed stellar factories and the production registry/contract.
        // Planet values use the production layout and orbit solver with explicit fixture
        // themes/radii, because this suite has no Unity resource loader.
        internal static (GalaxyData Galaxy, P2Contract World) Generate(int seed, int count, int cap,
            bool reverse = false, P2Contract restored = null, NewGameSettings settings = null, GalaxyEdits edits = null)
        {
            var desc = new GameDesc { galaxySeed = seed, starCount = count, isPeaceMode = true, starNameLCID = 2052 };
            GalaxyData galaxy = NativeHosts(desc);
            bool restoring = restored != null;
            P2Contract world = restored ?? P2Runtime.PrepareNewSurfaceContract(
                settings?.Layout ?? P2Profile.CreateNewGeneration(), settings?.Master ?? MasterDesign.CreateGalacticTemplate(cap));
            if (!restoring)
            {
                if (edits != null) world.AttachEdits(edits);
                world.Input = new GenerationInput
                {
                    AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm, Seed = seed, RequestedStarCount = count,
                    ResourceMultiplier = 1, IsPeaceMode = true, CreationVersion = "0.10.35.29151"
                };
                world.EffectiveThemeIds = new[] { 1, 2 };
                world.Stars = new StarContract[galaxy.starCount];
                world.BirthStarId = 1;
            }
            try
            {
                for (int k = 0; k < galaxy.starCount; k++)
                {
                    int i = reverse ? galaxy.starCount - k - 1 : k;
                    StarData host = galaxy.stars[i];
                    CentralMultiStarSystem group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world, restoring);
                    if (!restoring) world.Stars[i] = edits == null ? SettlePlanetFixture(world.LayoutFor(i), host, group?.Contract) :
                        SettlePlanetFixture(world.LayoutFor(i), host, group?.Contract, ContractFactory.CreateForWorld(world, i, host.seed),
                            world.UsesDesignerDysonLimitsFor(host.id));
                    CentralMultiStarRuntime.Finish(galaxy, group, world.Stars[i], world, restoring);
                }
                if (!restoring) world.BirthPlanetId = ContractFactory.BirthPlanetId(world.Stars[0]);
                world.ValidateStructure();
                CentralMultiStarRuntime.ValidateGalaxy(galaxy, world);
                if (!restoring)
                {
                    world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                    world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                }
                return (galaxy, world);
            }
            catch
            {
                CentralMultiStarRuntime.Unregister(galaxy);
                throw;
            }
        }

        internal static StarContract SettlePlanetFixture(P2Profile layout, StarData host, CentralMultiStarContract group,
            StarContract planned = null, bool designerDyson = false)
        {
            StarContract star = planned ?? ContractFactory.CreateStar(host.index, host.seed, layout);
            var inputs = new SizeOrbitBody[star.Bodies.Length];
            foreach (BodyContract body in star.Bodies)
            {
                if (body.Gas) ContractFactory.ResolveSize(body, layout, PlanetSizeCategory.GasGiant);
                body.ThemeId = body.Gas ? 2 : 1;
                float initial = body.IsMoon ? body.OrbitIndex * 0.10f : StarGen.orbitRadius[body.OrbitIndex] * host.orbitScaler;
                inputs[body.Index] = new SizeOrbitBody(host.id * 100 + body.Index + 1, body.IsMoon ? body.ParentIndex : -1,
                    body.ActualRadius, initial);
            }
            double boundary = group != null ? group.PlanetaryBoundaryAu * SizeOrbitPlanner.UnitsPerAu :
                designerDyson ? CentralDysonIntegration.SinglePlanetBoundary(host) : host.physicsRadius;
            float[] resolved = SizeOrbitPlanner.Settle(host.id, boundary, inputs, restore: false);
            foreach (BodyContract body in star.Bodies)
            {
                body.OrbitRadiusAu = resolved[body.Index];
                body.OrbitalPeriodSeconds = Math.Sqrt(39.47841760435743 * Math.Pow(body.OrbitRadiusAu, 3) /
                    (body.IsMoon ? 1.08308421068537e-08 : MasterDesign.DspGravityConstant * (group?.TotalMass ?? host.mass)));
            }
            return star;
        }

        internal static GalaxyData NativeHosts(GameDesc desc)
        {
            var random = new DotNet35Random(desc.galaxySeed);
            const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
            int count = (int)typeof(UniverseGen).GetMethod("GenerateTempPoses", privateStatic).Invoke(null,
                new object[] { random.Next(), desc.starCount, 4, 2.0, 2.3, 3.5, 0.18 });
            var positions = (List<VectorLF3>)typeof(UniverseGen).GetField("tmp_poses", privateStatic).GetValue(null);
            var galaxy = new GalaxyData { seed = desc.galaxySeed, starCount = count, stars = new StarData[count] };
            int blackHole = count - Mathf.CeilToInt(count * 0.01f + (float)random.NextDouble() * 0.3f);
            int neutron = blackHole - Mathf.CeilToInt(count * 0.01f + (float)random.NextDouble() * 0.3f);
            int dwarf = neutron - Mathf.CeilToInt(count * 0.016f + (float)random.NextDouble() * 0.4f);
            int giantStride = (dwarf - 1) / Mathf.CeilToInt(count * 0.013f + (float)random.NextDouble() * 1.4f);
            for (int i = 0; i < count; i++)
            {
                int seed = random.Next();
                EStarType type = i >= blackHole ? EStarType.BlackHole : i >= neutron ? EStarType.NeutronStar :
                    i >= dwarf ? EStarType.WhiteDwarf : i % giantStride == giantStride / 2 ? EStarType.GiantStar : EStarType.MainSeqStar;
                ESpectrType spectrum = i == 3 ? ESpectrType.M : i == dwarf - 1 ? ESpectrType.O : ESpectrType.X;
                galaxy.stars[i] = i == 0 ? StarGen.CreateBirthStar(galaxy, desc, seed) :
                    StarGen.CreateStar(galaxy, positions[i], desc, i + 1, seed, type, spectrum);
            }
            return galaxy;
        }

        private static string Describe(GalacticSystemContract row) => row.HostId + ":" +
            (row.Central == null ? $"{row.PrimaryType}/{row.PrimarySpectrum}" :
                string.Join("+", row.Central.Members.Select(member => $"{member.Type}/{member.Spectr}")));

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (TitanWorldsGenerationException) { return; }
            catch (FormatException) { return; }
            throw new InvalidOperationException("expected rejection for " + reason);
        }

        private static void Check(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }
    }
}
