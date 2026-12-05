using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class DispenserPowerTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("dispenser energy and charge slider preserve the native step at every supported size",
                P5DysonUiTests.WithReferences(AllSizes));
            run("dispenser setting transfers clamp absolute power to the destination only",
                P5DysonUiTests.WithReferences(AbsolutePower));
            run("dispenser window and inspector limits round trip through copied and blueprint power",
                P5DysonUiTests.WithReferences(CompatibleChargeLimits));
            run("dispenser creation updates the instance in the owning factory and leaves vanilla fields intact",
                P5DysonUiTests.WithReferences(Creation));
            run("dispenser hand, window, paste and build completion match their exact shipped IL sites",
                P5DysonUiTests.WithReferences(ExactIl));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AllSizes()
        {
            foreach (int halfSteps in SizeChoices.SupportedHalfSteps)
            {
                var planet = Rock(halfSteps * 100);
                Check(DispenserPowerPatches.Multiplier(planet) == halfSteps / 2d, "actual radius multiplier");
                Check(DispenserPowerPatches.Scale(27000000, planet) == 13500000 * halfSteps, "new capacity");
                Check(DispenserPowerPatches.Scale(30000, planet) == 15000 * halfSteps, "new default charge");
                long lower = DispenserPowerPatches.ClampChargePower(0, 30000, planet);
                long upper = DispenserPowerPatches.ClampChargePower(long.MaxValue, 30000, planet);
                long step = DispenserPowerPatches.SliderStep;
                Check(lower == 15000 && upper == 75000 * halfSteps, "native lower limit and scaled upper limit");
                Check(lower / step == 3 && upper / step == 15 * halfSteps &&
                    upper % step == 0 && DispenserPowerPatches.Scale(30000, planet) % step == 0,
                    "all nine settings use the original 5000 J/tick step");
                Check(DispenserPowerPatches.ScaleSliderMax(30f, planet) == 15f * halfSteps &&
                    DispenserPowerPatches.ScaleSliderMax(60f, planet) == 30f * halfSteps,
                    "slider max scales natively and composes with third-party charge scale multipliers");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AbsolutePower()
        {
            var large = Rock(1000);
            var native = Rock(200);
            var legacy = Rock(120);
            var giant = new PlanetData { radius = 400, scale = 1f, type = EPlanetType.Gas };
            Check(DispenserPowerPatches.ClampChargePower(750000, 30000, native) == 150000, "5× to 1× upper clamp");
            Check(DispenserPowerPatches.ClampChargePower(150000, 30000, large) == 150000 &&
                DispenserPowerPatches.ClampChargePower(30000, 30000, large) == 30000,
                "1× maximum and default preserve their absolute value on 5×");
            Check(DispenserPowerPatches.ClampChargePower(149999, 30000, large) == 149999,
                "legal absolute charge is not rescaled or rounded");
            Check(DispenserPowerPatches.ClampChargePower(-1, 30000, native) == 15000 &&
                DispenserPowerPatches.ClampChargePower(-1, 30000, large) == 15000, "negative input clamps to vanilla minimum");
            Check(DispenserPowerPatches.ClampChargePower(750000, 30000, legacy) == 150000 &&
                DispenserPowerPatches.ClampChargePower(0, 30000, legacy) == 15000 &&
                DispenserPowerPatches.Scale(27000000, legacy) == 27000000 &&
                DispenserPowerPatches.Scale(30000, legacy) == 30000,
                "legacy small moon clamps pasted charge to vanilla slider bounds without shrinking capacity or defaults");
            Check(DispenserPowerPatches.ClampChargePower(750000, 30000, giant) == 750000 &&
                DispenserPowerPatches.Scale(27000000, giant) == 27000000, "giant excluded by type before radius");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CompatibleChargeLimits()
        {
            const long stock = 30000;
            const long step = DispenserPowerPatches.SliderStep;
            Check(DispenserPowerPatches.ReadLogisticsChargeScale(null) == 1f &&
                DispenserPowerPatches.ReadLogisticsChargeScale(typeof(DispenserPowerTests).Assembly) == 1f,
                "standalone or unsupported upstream assembly keeps the stock multiplier");
            foreach (int radius in new[] { 120, 200, 1000 })
            foreach (float scale in new[] { 1f, 2f, 0.5f, 1.25f })
            {
                PlanetData planet = Rock(radius);
                // Upstream 1.1.0 multiplies only the local window's native maximum.
                float localNativeMax = (stock * 5 / step) * scale;
                float inspectorNativeMax = stock * 5 / step;
                float local = DispenserPowerPatches.ScaleSliderMax(localNativeMax, planet, 3f);
                float inspector = DispenserPowerPatches.ScaleSliderMax(inspectorNativeMax * scale, planet, 3f);
                long expected = (long)Math.Round(30d * Math.Max(1d, radius / 200d) * scale) * step;
                Check(local * step == expected && inspector == local, "both windows expose the same whole steps");
                Check(DispenserPowerPatches.ClampChargePower(expected, stock, planet, scale) == expected &&
                    DispenserPowerPatches.ClampChargePower(long.MaxValue, stock, planet, scale) == expected,
                    "setting copy and blueprint completion preserve the chosen absolute maximum");
                Check(DispenserPowerPatches.ClampChargePower(0, stock, planet, scale) == 15000,
                    "upstream maximum does not scale the minimum");
            }
            Check(DispenserPowerPatches.ClampChargePower(1500000, stock, Rock(120), 2f) == 300000 &&
                DispenserPowerPatches.ClampChargePower(300000, stock, Rock(1000), 2f) == 300000,
                "cross-planet transfers cap at the destination and preserve legal absolute power");
            Check(DispenserPowerPatches.ClampChargePower(long.MaxValue, stock, Rock(1000), float.MaxValue)
                    == (int.MaxValue / step) * step,
                "the largest transferable whole step fits the native int32 blueprint parameter");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Creation()
        {
            MethodInfo initialize = typeof(DispenserPowerPatches).GetMethod("Initialize",
                BindingFlags.NonPublic | BindingFlags.Static);
            var prefab = (PrefabDesc)RuntimeHelpers.GetUninitializedObject(typeof(PrefabDesc));
            prefab.dispenserMaxEnergyAcc = 27000000;
            prefab.workEnergyPerTick = 30000;
            prefab.dispenserMaxCourierCount = 10;
            foreach ((int radius, long capacity, long work) in new[]
            { (120, 27000000L, 30000L), (200, 27000000L, 30000L), (500, 67500000L, 75000L), (1000, 135000000L, 150000L) })
            {
                var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
                typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, Rock(radius));
                factory.powerSystem = (PowerSystem)RuntimeHelpers.GetUninitializedObject(typeof(PowerSystem));
                factory.powerSystem.consumerPool = new PowerConsumerComponent[3];
                factory.powerSystem.consumerPool[2] = new PowerConsumerComponent { id = 2, idleEnergyPerTick = 300, workEnergyPerTick = 30000 };
                var transport = (PlanetTransport)RuntimeHelpers.GetUninitializedObject(typeof(PlanetTransport));
                transport.factory = factory;
                var dispenser = new DispenserComponent();
                dispenser.Init(1, 7, 2, prefab);
                transport.dispenserPool = new[] { null, dispenser };
                initialize.Invoke(null, new object[] { transport, 1 });
                Check(dispenser.energyMax == capacity && dispenser.energyPerTick == work &&
                    factory.powerSystem.consumerPool[2].workEnergyPerTick == work, "native component defaults");
                Check(dispenser.energy == 0 && dispenser.playerMode == EPlayerDeliveryMode.Both &&
                    dispenser.storageMode == EStorageDeliveryMode.None && dispenser.workCourierDatas.Length == 10 &&
                    factory.powerSystem.consumerPool[2].idleEnergyPerTick == 300, "native energy, modes, couriers and self draw");
                Check(prefab.workEnergyPerTick == 30000 && prefab.dispenserMaxEnergyAcc == 27000000, "shared prefab is untouched");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactIl()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            Type patch = typeof(DispenserPowerPatches);
            var targets = new[]
            {
                (typeof(BuildTool_Addon), nameof(BuildTool_Addon.SetDefaultParams), new[] { typeof(int) }, "HandDefaults", "ScaleHandPower"),
                (typeof(BuildingParameters), nameof(BuildingParameters.PasteToFactoryObject), new[] { typeof(int), typeof(PlanetFactory) },
                    "PastePower", "ClampToTarget"),
                (typeof(BuildingParameters), nameof(BuildingParameters.ApplyPrebuildParametersToEntity),
                    new[] { typeof(int), typeof(int), typeof(int), typeof(int[]), typeof(string), typeof(PlanetFactory) },
                    "PrebuildPower", "ClampToTarget")
            };
            foreach (var (type, name, signature, transform, hook) in targets)
            {
                MethodInfo target = type.GetMethod(name, flags, null, signature, null);
                IList native = P5DysonUiTests.OriginalInstructions(target);
                FieldInfo operand = native[0].GetType().GetField("operand");
                var rewritten = ((IEnumerable)patch.GetMethod(transform, flags).Invoke(null, BindingFlags.DoNotWrapExceptions,
                    null, new object[] { native, target }, null)).Cast<object>();
                Check(rewritten.Count(i => operand.GetValue(i) is MethodInfo method && method.DeclaringType == patch &&
                    method.Name == hook) == 1, name + " inserts one dispenser power site");
            }

            foreach (Type window in new[] { typeof(UIDispenserWindow), typeof(UIControlPanelDispenserInspector) })
            {
                MethodInfo method = window.GetMethod("OnDispenserIdChange", flags, null, Type.EmptyTypes, null);
                Check(method != null, window.Name + ".OnDispenserIdChange exists");
                IList native = P5DysonUiTests.OriginalInstructions(method);
                FieldInfo operand = native[0].GetType().GetField("operand");
                Check(native.Cast<object>().Count(i => operand.GetValue(i) is MethodInfo called &&
                    called.Name == "set_maxValue") == 1, window.Name + " retains native set_maxValue for third-party transpilers");
            }
            Check(patch.GetMethod("BeginWindowSlider", flags) != null &&
                patch.GetMethod("BeginInspectorSlider", flags) != null &&
                patch.GetMethod("EndChargeSlider", flags) != null,
                "dispenser slider prefix and finalizer hooks exist");
            MethodInfo beginGuard = patch.GetMethod("BeginChargeSlider", flags);
            MethodInfo finishGuard = patch.GetMethod("FinishChargeSlider", flags);
            Type stateType = patch.GetNestedType("ChargeSliderState", flags);
            object[] guardArgs = { false, 0, null, null, null, null, null };
            beginGuard.Invoke(null, guardArgs);
            Check(stateType.GetField("Slider", flags).GetValue(guardArgs[6]) == null,
                "inactive dispenser slider guard leaves state empty");
            finishGuard.Invoke(null, new[] { Activator.CreateInstance(stateType), true });

            MethodInfo creation = typeof(PlanetTransport).GetMethod(nameof(PlanetTransport.NewDispenserComponent),
                new[] { typeof(int), typeof(int), typeof(PrefabDesc) });
            IList creationIl = P5DysonUiTests.OriginalInstructions(creation);
            FieldInfo createdOperand = creationIl[0].GetType().GetField("operand");
            Check(creationIl.Cast<object>().Count(i => createdOperand.GetValue(i) is MethodInfo method &&
                method.DeclaringType == typeof(DispenserComponent) && method.Name == nameof(DispenserComponent.Init)) == 1,
                "native pool creation initializes the dispenser exactly once before the postfix");
        }

        private static PlanetData Rock(int radius) => new PlanetData { radius = radius, scale = 1f, type = EPlanetType.Desert };

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
