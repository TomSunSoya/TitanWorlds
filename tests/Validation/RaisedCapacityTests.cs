using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    /// <summary>Worlds past the game's 80 systems pass every place that checks the system count once the capacity is raised.</summary>
    internal static class RaisedCapacityTests
    {
        private const int Systems = 100;

        public static void Register(Action<string, Action> run)
        {
            run("generation freezes the star capacity before it reads a descriptor", FreezeBeforeDescriptor);
            run("a galactic census of 100 systems validates and round-trips at a raised capacity",
                P5DysonUiTests.WithReferences(CensusRoundTrip));
            run("a virtual anchor of 100 systems validates and round-trips at a raised capacity", AnchorRoundTrip);
            run("a world of 100 or 300 systems is refused with one clear message when loaded at the game's capacity",
                P5DysonUiTests.WithReferences(RefusedAtDefault));
            run("a new game of 100 systems resolves its descriptor at a raised capacity", P5DysonUiTests.WithReferences(Descriptor));
            run("a vanilla-equivalent start keeps the game's 80 systems at a raised capacity", VanillaStartCap);
            run("the setup panel offers a vanilla-equivalent start 20..80 and clamps a draft that leaves expansion", VanillaStartUi);
            run("a vanilla descriptor of up to 255 systems still loads and resolves as vanilla", VanillaDescriptors);
        }

        private static void FreezeBeforeDescriptor()
        {
            byte[] il = typeof(CreateGalaxyPatch).GetMethod("Prefix").GetMethodBody().GetILAsByteArray();
            int Call(MethodInfo method)
            {
                byte[] call = new byte[] { 0x28 }.Concat(BitConverter.GetBytes(method.MetadataToken)).ToArray();
                for (int i = 0; i + call.Length <= il.Length; i++)
                    if (il.Skip(i).Take(call.Length).SequenceEqual(call)) return i;
                return -1;
            }
            const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
            int freeze = Call(typeof(TitanWorldsPlugin).GetMethod("FreezeStarCapacity", any));
            int resolve = Call(typeof(P2Runtime).GetMethod("ResolveDescriptor", any));
            Check(freeze >= 0 && resolve > freeze, "the prefix freezes the capacity before it resolves the descriptor");
            StarCapacityTests.With(1024, () =>
            {
                TitanWorldsPlugin.FreezeStarCapacity();
                bool refused = false;
                try { StarCapacity.Raise("test.late", 2048); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused, "a raise after the freeze throws");
            });
        }

        private static void CensusRoundTrip() => StarCapacityTests.With(2048, () =>
        {
            var (galaxy, world) = GalacticCentralContractTests.Generate(12345678, Systems, 3);
            try
            {
                Check(world.Galactic.Systems.Length == Systems, "the census covers every system");
                P2Contract parsed = P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(world));
                parsed.ValidateStructure();
                Check(parsed.Galactic.ToJson().ToJson() == world.Galactic.ToJson().ToJson(), "the census round-trips");
            }
            finally { CentralMultiStarRuntime.Unregister(galaxy); }
        });

        private static void AnchorRoundTrip() => StarCapacityTests.With(2048, () =>
        {
            VirtualAnchorContract contract = VirtualAnchorContract.Create(AnchorSnapshot(), new string('a', 64), "0.10.35.29151");
            string json = contract.ToJson().ToJson();
            Check(VirtualAnchorContract.FromJson(JsonValue.Parse(json)).ToJson().ToJson() == json, "the anchor round-trips");
        });

        private static void Descriptor() => StarCapacityTests.With(2048, () =>
        {
            FrozenNewGameSettings frozen = Settings().Freeze();
            var native = new GameDesc { galaxySeed = 1, starCount = Systems, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
            bool resolved = false;
            GalaxySetupHooks.GeneratePreview(native, frozen, null, null, working =>
            {
                P2Runtime.ResolveDescriptor(working, GenerationContext.Current);
                resolved = working.galaxyAlgo == P2Contract.CustomGalaxyAlgorithm;
                var selection = GalaxySetupHooks.PanelPreviewFor(working, GenerationContext.Current);
                selection.Preview = new GalaxySnapshot();
                return new GalaxyData { stars = Array.Empty<StarData>() };
            });
            Check(resolved, "the descriptor of 100 systems resolves");
        });

        private static NewGameSettings Plain(GenerationMode mode, int systems, bool expanded = false) =>
            new NewGameSettings { Mode = mode, Expanded = expanded, StarCount = systems };

        private static void VanillaStartCap() => StarCapacityTests.With(2048, () =>
        {
            foreach (GenerationMode mode in new[] { GenerationMode.Simple, GenerationMode.Expert })
            {
                Plain(mode, 80).Freeze();
                foreach (int systems in new[] { 81, 150, 255, 256 })
                    Check(ReasonOf(() => Plain(mode, systems).Freeze()) != null, mode + " vanilla start of " + systems + " is refused");
                Check(!Plain(mode, 80).Freeze().ExpandsWorld, mode + " vanilla start does not expand");
            }
            Plain(GenerationMode.Simple, 150, expanded: true).Freeze();
            var anchor = Plain(GenerationMode.Simple, 100);
            anchor.VirtualAnchor = true;
            Check(anchor.Freeze().VirtualAnchor && !anchor.Freeze().ExpandsWorld, "a virtual anchor of 100 passes and does not expand");
            Check(Settings().Freeze().ExpandsWorld, "Master expands");
        });

        private static void VanillaStartUi() => StarCapacityTests.With(2048, () =>
        {
            Check(Plain(GenerationMode.Simple, 64).StarLimit == 80 && Plain(GenerationMode.Expert, 64).StarLimit == 80, "vanilla limit");
            Check(Plain(GenerationMode.Simple, 64, expanded: true).StarLimit == NewGameSettings.MaxStarCount, "expanded limit");
            Check(Settings().StarLimit == NewGameSettings.MaxStarCount, "Master limit");
            var anchor = Plain(GenerationMode.Simple, 64);
            anchor.VirtualAnchor = true;
            Check(anchor.StarLimit == NewGameSettings.MaxStarCount, "anchor limit");
            Check(NewGameSettings.MaxStarCount == 999, "raised maximum");
            var draft = Plain(GenerationMode.Simple, 150, expanded: true);
            var text = new Dictionary<GalaxySetupPanel.Number, string> { [GalaxySetupPanel.Number.Stars] = "150" };
            var errors = new Dictionary<GalaxySetupPanel.Number, string> { [GalaxySetupPanel.Number.Stars] = "range" };
            Check(!GalaxySetupPanel.ClampStars(draft, text, errors) && draft.StarCount == 150, "expanded keeps 150");
            GenerationPresets.Apply(draft, GenerationPreset.Vanilla);
            Check(GalaxySetupPanel.ClampStars(draft, text, errors) && draft.StarCount == 80 && text.Count == 0 && errors.Count == 0,
                "switching to vanilla clamps to 80 and drops the typed text");
            draft.Mode = GenerationMode.Master;
            draft.StarCount = 150;
            Check(!GalaxySetupPanel.ClampStars(draft, text, errors), "Master keeps 150");
        });

        private static void VanillaDescriptors()
        {
            Check(StarCapacity.MaxStars == 255, "default capacity");
            foreach (int systems in new[] { 20, 64, 80, 150, 255 })
            {
                var desc = new GameDesc { galaxySeed = 1, starCount = systems, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
                int algo = desc.galaxyAlgo;
                P2Runtime.ResolveDescriptor(desc, GenerationContext.NewGame);
                Check(desc.galaxyAlgo == algo && !P2Contract.DescriptorIsCustom(desc), systems + " resolves as vanilla");
                Check(!(ReasonOf(() => InputValidation.Validate(Input(systems))) ?? "").Contains("star"), systems + " passes the star check");
            }
            Refused(() => InputValidation.Validate(Input(256)), "256 systems", 256);
        }

        private static string Refusal(int systems) => "This world has " + systems + " systems, but Titan Worlds allows 80 when the star capacity " +
            "is 255. It was made with a raised star capacity: load it with the mod that raised it.";

        private static void RefusedAtDefault()
        {
            JsonValue censusDoc = null, anchorDoc = null;
            GameDesc native = new GameDesc { galaxySeed = 1, starCount = Systems, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
            FrozenNewGameSettings frozen = null;
            P2Contract world = null;
            StarCapacityTests.With(2048, () =>
            {
                var (galaxy, made) = GalacticCentralContractTests.Generate(12345678, Systems, 3);
                CentralMultiStarRuntime.Unregister(galaxy);
                world = made;
                censusDoc = P2ContractJson.FromRoundTrip(made);
                anchorDoc = VirtualAnchorContract.Create(AnchorSnapshot(), new string('a', 64), "0.10.35.29151").ToJson();
                frozen = Settings().Freeze();
            });
            Refused(() => P2ContractJson.FromJson(censusDoc), "census");
            Refused(() => world.ValidateStructure(), "contract");
            Refused(() => VirtualAnchorContract.FromJson(anchorDoc), "virtual anchor");
            Refused(() => GalaxySetupHooks.GeneratePreview(native, frozen, null, null, working =>
            {
                P2Runtime.ResolveDescriptor(working, GenerationContext.Current);
                return new GalaxyData { stars = Array.Empty<StarData>() };
            }), "descriptor");
            // Past 255 the input check refuses first: same message, and nothing more is refused.
            Refused(() => InputValidation.Validate(Input(300)), "input of 300 systems", 300);
            Check(ReasonOf(() => InputValidation.Validate(Input(1000))) == "star count is outside the vanilla astro-id capacity.",
                "past 999 the input check keeps its own refusal");
            Check(NewGameSettings.TooManySystemsReason(80) == null && NewGameSettings.TooManySystemsReason(1000) == null &&
                NewGameSettings.TooManySystemsReason(19) == null, "a count within the cap or outside 20..999 keeps its own refusal");
            StarCapacityTests.With(2048, () => Check(NewGameSettings.TooManySystemsReason(100) == null, "within the raised cap"));
        }

        private static GenerationInput Input(int systems) => new GenerationInput
        {
            AlgorithmVersion = GalaxyValidator.MinimumAlgorithmVersion, Seed = 1, RequestedStarCount = systems, ResourceMultiplier = 1
        };

        private static void Refused(Action action, string what, int systems = Systems)
        {
            string reason = ReasonOf(action) ?? throw new InvalidOperationException(what + " was not refused");
            Check(reason == Refusal(systems), what + " reads: " + reason);
        }

        private static string ReasonOf(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e) { return e.Reason; }
            return null;
        }

        private static NewGameSettings Settings()
        {
            var draft = NewGameSettings.CreateNewGeneration();
            draft.Expanded = true;
            draft.Mode = GenerationMode.Master;
            draft.Seed = 24681357;
            draft.StarCount = Systems;
            draft.Master = MasterDesign.CreateGalacticTemplate(1);
            return draft;
        }

        private static GalaxySnapshot AnchorSnapshot()
        {
            GalaxySnapshot snapshot = P5CoreTests.Snapshot();
            snapshot.Input.RequestedStarCount = snapshot.StarCount = Systems;
            snapshot.Stars = Enumerable.Range(0, Systems).Select(i => new StarSnapshot
            {
                Id = i + 1, Index = i, Seed = 42 + i, PlanetCount = 1,
                Planets = new[] { new PlanetSnapshot { Id = (i + 1) * 100 + 1, HostStarId = i + 1, Index = 0,
                    Theme = 1, Radius = 200, Scale = 1, RealRadius = 200, Luminosity = 1.25 } }
            }).ToArray();
            return snapshot;
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
