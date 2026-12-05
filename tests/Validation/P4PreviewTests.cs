using System;
using TitanWorlds.Generation;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.ValidationTests
{
    internal static class P4PreviewTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("p4 mode switching preserves independent host drafts", ModeSwitch);
            run("p4 multistar preview obeys runtime eligibility and rejects expired results", PreviewOnly);
            run("p4 single-host start shares the preview freeze and host contract", FrozenStart);
            run("p4 large-coordinate conversion preserves sub-meter accuracy", LargeCoordinateConversion);
        }

        private static void ModeSwitch()
        {
            var draft = MakeDraft(4);
            draft.Master.Stars[1].Spectrum = MasterSpectrum.M;
            draft.Master.Orbits[1].InclinationDegrees = 30;
            draft.Layout.TerrestrialRadius = 260;
            var copy = draft.Clone();
            copy.Master.Stars[1].Layout.TerrestrialRadius = 320;
            copy.Master.Orbits[1].InclinationDegrees = 45;
            draft.Mode = GenerationMode.Simple;
            Check(draft.Freeze().CopyMaster() == null && draft.Freeze().CopyLayout().TerrestrialRadius == 260);
            draft.Mode = GenerationMode.Expert;
            Check(draft.Freeze().CopyMaster() == null && !draft.Freeze().RequiresMovingStars && !draft.Expanded);
            draft.Mode = GenerationMode.Master;
            MasterDesign restored = draft.Freeze().CopyMaster();
            Check(restored.Stars[1].Spectrum == MasterSpectrum.M && restored.Stars[1].Layout.TerrestrialRadius == 200 &&
                restored.Orbits[1].InclinationDegrees == 30);
        }

        private static void PreviewOnly()
        {
            var queue = new PreviewRequests();
            var draft = MakeDraft(1);
            queue.Schedule(draft, 0);
            Check(queue.TryTake(1, out PreviewRequest old));
            draft.Master = MasterDesign.CreateTemplate(4);
            queue.Schedule(draft, 1);
            Check(!queue.Complete(old, MakePreview(old.Settings.CopyMaster())));
            Check(queue.TryTake(2, out PreviewRequest current));
            MasterDesign generated = current.Settings.CopyMaster();
            GalaxyPreview preview = MakePreview(generated,
                MasterRuntimePolicy.StartBlockReason(true, experimentEnabled: false, peace: true));
            generated.Orbits[0].SeparationAu = 30;
            Check(preview.CopyMaster().Orbits[0].SeparationAu == 24);
            Check(queue.Complete(current, preview) && queue.Status == PreviewStatus.Succeeded &&
                queue.Result.CopyMaster().Stars.Length == 4 && !queue.TryGetStart(out _));
            queue.Schedule(draft, 2);
            Check(queue.TryTake(3, out current));
            Check(queue.Complete(current, MakePreview(current.Settings.CopyMaster(),
                MasterRuntimePolicy.StartBlockReason(true, experimentEnabled: true, peace: true))));
            Check(queue.TryGetStart(out FrozenNewGameSettings enabled) && ReferenceEquals(enabled, current.Settings));
            queue.Cancel();
            Check(!queue.Complete(current, preview) && !queue.TryGetStart(out _) && queue.Result == null);
            draft.Master.Orbits[0].PeriodSeconds = 0;
            queue.Schedule(draft, 2);
            Check(queue.Status == PreviewStatus.Failed && !queue.TryGetStart(out _));
        }

        private static void FrozenStart()
        {
            var queue = new PreviewRequests();
            var draft = MakeDraft(1);
            draft.Master.Stars[0].Layout.TerrestrialRadius = 320;
            draft.Master.Stars[0].Layout.BodiesPerSystem = 12;
            queue.Schedule(draft, 0);
            Check(queue.TryTake(1, out PreviewRequest request));
            MasterDesign preview = request.Settings.CopyMaster();
            draft.Seed = 99;
            draft.Master.Stars[0].Layout.BodiesPerSystem = 14;
            Check(queue.Complete(request, MakePreview(preview)));
            Check(queue.TryGetStart(out FrozenNewGameSettings start) && ReferenceEquals(start, request.Settings));
            Check(start.Seed == 24681357);
            var contract = new P2Contract { Profile = start.CopyLayout(), Master = start.CopyMaster() };
            StarContract birth = ContractFactory.CreateStar(0, 15, contract.LayoutFor(0));
            StarContract outside = ContractFactory.CreateStar(1, 55, contract.LayoutFor(1));
            Check(birth.Bodies.Length == 12 && outside.Bodies.Length == 14);
            Check(ContractFactory.BirthPlanetId(birth) == 102);
            Check(Array.Exists(birth.Bodies, body => !body.IsMoon && !body.Gas && body.Radius == 320));
            Check(Array.Exists(outside.Bodies, body => !body.IsMoon && !body.Gas && body.Radius == 200));
        }

        private static NewGameSettings MakeDraft(int members) => new NewGameSettings
        {
            Mode = GenerationMode.Master, Seed = 24681357, StarCount = 20,
            Master = MasterDesign.CreateTemplate(members)
        };

        private static void LargeCoordinateConversion()
        {
            var origin = new MasterVector(120000000d, -50000000d, 10000000d);
            var relative = new MasterVector(0.0125d, -0.00125d, 3.5d);
            MasterVector absolute = relative.FromAuRelativeTo(origin);
            Check(absolute.X == 120000500d && absolute.Y == -50000050d && absolute.Z == 10140000d);

            var fractional = new MasterVector(24.123456789d, -8.123456789d, 0.000000001d);
            MasterVector recovered = fractional.FromAuRelativeTo(origin).ToAuRelativeTo(origin);
            Check((recovered - fractional).Length < 1e-11);
        }

        private static GalaxyPreview MakePreview(MasterDesign master, string startBlockReason = null) =>
            GalaxyPreview.FromSnapshot(new GalaxySnapshot
            {
                StarCount = master.Stars.Length, Master = master, MasterStartBlockReason = startBlockReason,
                Stars = Array.ConvertAll(master.Stars, host => new StarSnapshot
                {
                    Id = host.Id, Planets = new[] { new PlanetSnapshot { Id = host.Id * 100 + 1, HostStarId = host.Id } }
                })
            });

        private static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Master preview invariant failed.");
        }
    }
}
