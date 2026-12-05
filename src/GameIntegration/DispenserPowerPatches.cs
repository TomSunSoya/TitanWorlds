using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using TitanWorlds.Models;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    internal static class DispenserPowerPatches
    {
        internal const long SliderStep = 5000;
        private static readonly FieldInfo BranchLabels = PatchHelpers.DeclaredField(typeof(CodeInstruction), "labels");
        private static FieldInfo logisticsChargeScale;

        internal static int Install(Harmony harmony)
        {
            Type patch = typeof(DispenserPowerPatches);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetTransport), nameof(PlanetTransport.NewDispenserComponent),
                typeof(int), typeof(int), typeof(PrefabDesc)), postfix: PatchHelpers.Hook(patch, nameof(Initialize)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_Addon), nameof(BuildTool_Addon.SetDefaultParams), typeof(int)),
                transpiler: PatchHelpers.Hook(patch, nameof(HandDefaults)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIDispenserWindow), "OnDispenserIdChange", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(BeginWindowSlider)),
                finalizer: PatchHelpers.Hook(patch, nameof(EndChargeSlider)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIControlPanelDispenserInspector), "OnDispenserIdChange", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(BeginInspectorSlider)),
                finalizer: PatchHelpers.Hook(patch, nameof(EndChargeSlider)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildingParameters), nameof(BuildingParameters.PasteToFactoryObject),
                typeof(int), typeof(PlanetFactory)), transpiler: PatchHelpers.Hook(patch, nameof(PastePower)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildingParameters), nameof(BuildingParameters.ApplyPrebuildParametersToEntity),
                typeof(int), typeof(int), typeof(int), typeof(int[]), typeof(string), typeof(PlanetFactory)),
                transpiler: PatchHelpers.Hook(patch, nameof(PrebuildPower)));
            return 6;
        }

        private static bool UsesPlanetLimits(PlanetData planet) =>
            planet != null && planet.type != EPlanetType.Gas &&
            planet.realRadius >= SizeChoices.RockyBaselineRadius &&
            planet.realRadius <= SizeChoices.RockyBaselineRadius * SizeChoices.MaximumHalfSteps / 2;

        private static bool ClampsChargePower(PlanetData planet) =>
            planet != null && planet.type != EPlanetType.Gas &&
            planet.realRadius > 0f &&
            planet.realRadius <= SizeChoices.RockyBaselineRadius * SizeChoices.MaximumHalfSteps / 2;

        internal static double Multiplier(PlanetData planet) =>
            UsesPlanetLimits(planet) ? (double)planet.realRadius / SizeChoices.RockyBaselineRadius : 1d;

        internal static long Scale(long stock, PlanetData planet)
        {
            double multiplier = Multiplier(planet);
            return multiplier == 1d ? stock : (long)Math.Round(stock * multiplier, MidpointRounding.AwayFromZero);
        }

        // LogisticsBotsTweaks 1.1.0 binds the config in Awake. Its slider IL reads this
        // static field thereafter, so editing the cfg without restarting must not change our bound.
        private static float ActiveLogisticsChargeScale() =>
            Chainloader.PluginInfos.TryGetValue("starfi5h.plugin.LogisticsBotsTweaks", out var plugin) && plugin.Instance != null
                ? ReadLogisticsChargeScale(plugin.Instance.GetType().Assembly) : 1f;

        internal static float ReadLogisticsChargeScale(Assembly assembly)
        {
            if (assembly == null) return 1f;
            FieldInfo field = logisticsChargeScale;
            if (field?.DeclaringType.Assembly != assembly)
            {
                field = assembly.GetType("LogisticsBotsTweaks.Patch_Distributor")?
                    .GetField("maxChargePowerScale", BindingFlags.Static | BindingFlags.Public);
                logisticsChargeScale = field;
            }
            return field?.FieldType == typeof(float) ? (float)field.GetValue(null) : 1f;
        }

        internal static long ClampChargePower(long absolute, long stock, PlanetData planet, float logisticsScale = 1f)
        {
            if (!ClampsChargePower(planet)) return absolute;
            long minimumSteps = stock / 2 / SliderStep;
            float nativeMax = stock * 5 / SliderStep;
            long maximum = (long)ScaleSliderMax(nativeMax * logisticsScale, planet, minimumSteps) * SliderStep;
            return Math.Max(minimumSteps * SliderStep, Math.Min(absolute, maximum));
        }

        private static void Initialize(PlanetTransport __instance, int __result)
        {
            PlanetFactory factory = __instance.factory;
            PlanetData planet = factory.planet;
            if (Multiplier(planet) == 1d) return;

            DispenserComponent dispenser = __instance.dispenserPool[__result];
            ref PowerConsumerComponent consumer = ref factory.powerSystem.consumerPool[dispenser.pcId];
            dispenser.energyMax = Scale(dispenser.energyMax, planet);
            dispenser.energyPerTick = Scale(dispenser.energyPerTick, planet);
            consumer.workEnergyPerTick = Scale(consumer.workEnergyPerTick, planet);
        }

        private static long ScaleHandPower(long stock, BuildTool_Addon tool) => Scale(stock, tool.factory.planet);

        private static IEnumerable<CodeInstruction> HandDefaults(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo workPower = PatchHelpers.DeclaredField(typeof(PrefabDesc), nameof(PrefabDesc.workEnergyPerTick));
            int site = UniqueIndex(code, i => i.LoadsField(workPower), __originalMethod);
            if (site + 2 >= code.Count || code[site + 1].opcode != OpCodes.Conv_I4 ||
                code[site + 2].opcode != OpCodes.Stelem_I4)
                throw Missing(__originalMethod);
            code.InsertRange(site + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(ScaleHandPower)) });
            return code;
        }

        internal struct ChargeSliderState
        {
            internal Slider Slider;
            internal Slider.SliderEvent Listeners;
            internal PlanetData Planet;
            internal long Charge;
            internal float AdditionalChargeScale;
        }

        internal static float ScaleSliderMax(float currentMax, PlanetData planet, float minimum = 0f)
        {
            // Native slider values are whole 5000 J/tick steps. Copied settings and blueprints store int32 J/tick.
            double steps = Math.Round(currentMax * Multiplier(planet), MidpointRounding.ToEven);
            if (double.IsNaN(steps)) return minimum;
            return (float)Math.Max(minimum, Math.Min(int.MaxValue / SliderStep, steps));
        }

        private static void BeginWindowSlider(UIDispenserWindow __instance, out ChargeSliderState __state) =>
            BeginChargeSlider(__instance.active, __instance.dispenserId, __instance.factory,
                __instance.transport, __instance.factory?.powerSystem, __instance.maxChargePowerSlider, out __state);

        private static void BeginInspectorSlider(UIControlPanelDispenserInspector __instance, out ChargeSliderState __state)
        {
            BeginChargeSlider(__instance.active, __instance.dispenserId, __instance.factory,
                __instance.transport, __instance.powerSystem ?? __instance.factory?.powerSystem,
                __instance.maxChargePowerSlider, out __state);
            // The upstream transpiler applies only to UIDispenserWindow. Its native result
            // already includes the multiplier there, while the control panel still has stock bounds.
            if (__state.Slider != null) __state.AdditionalChargeScale = ActiveLogisticsChargeScale();
        }

        internal static void BeginChargeSlider(bool active, int dispenserId, PlanetFactory factory,
            PlanetTransport transport, PowerSystem powerSystem, Slider slider, out ChargeSliderState state)
        {
            state = default;
            if (!active || dispenserId == 0 || factory == null || transport?.dispenserPool == null ||
                slider == null || (uint)dispenserId >= (uint)transport.dispenserPool.Length) return;
            DispenserComponent dispenser = transport.dispenserPool[dispenserId];
            if (dispenser == null || dispenser.id != dispenserId) return;
            if (factory.entityPool == null || (uint)dispenser.entityId >= (uint)factory.entityPool.Length) return;
            if (LDB.items?.Select(factory.entityPool[dispenser.entityId].protoId) == null) return;
            if (powerSystem?.consumerPool == null ||
                (uint)dispenser.pcId >= (uint)powerSystem.consumerPool.Length) return;

            // Detach listeners while the native update applies unscaled bounds so
            // switching from a large planet never clamps and overwrites saved power.
            state = new ChargeSliderState
            {
                Slider = slider,
                Listeners = slider.onValueChanged,
                Planet = factory.planet,
                Charge = powerSystem.consumerPool[dispenser.pcId].workEnergyPerTick,
                AdditionalChargeScale = 1f
            };
            slider.onValueChanged = new Slider.SliderEvent();
        }

        private static Exception EndChargeSlider(ChargeSliderState __state, Exception __exception)
        {
            FinishChargeSlider(__state, __exception == null);
            return __exception;
        }

        internal static void FinishChargeSlider(ChargeSliderState state, bool succeeded)
        {
            if (state.Slider == null) return;
            try
            {
                if (succeeded)
                {
                    float scaledMax = ScaleSliderMax(state.Slider.maxValue * state.AdditionalChargeScale,
                        state.Planet, state.Slider.minValue);
                    if (state.Slider.maxValue != scaledMax) state.Slider.maxValue = scaledMax;
                    state.Slider.SetValueWithoutNotify(state.Charge / SliderStep);
                }
            }
            finally
            {
                state.Slider.onValueChanged = state.Listeners;
            }
        }

        private static IEnumerable<CodeInstruction> PastePower(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod) => ClampPowerStore(instructions, __originalMethod, OpCodes.Ldarg_2, OpCodes.Ldarg_1);

        private static IEnumerable<CodeInstruction> PrebuildPower(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod) => ClampPowerStore(instructions, __originalMethod, OpCodes.Ldarg_S, OpCodes.Ldarg_0);

        private static IEnumerable<CodeInstruction> ClampPowerStore(IEnumerable<CodeInstruction> instructions,
            MethodBase original, OpCode factoryLoad, OpCode entityLoad)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo consumerId = PatchHelpers.DeclaredField(typeof(DispenserComponent), nameof(DispenserComponent.pcId));
            FieldInfo work = PatchHelpers.DeclaredField(typeof(PowerConsumerComponent), nameof(PowerConsumerComponent.workEnergyPerTick));
            int site = UniqueIndex(code, i => i.LoadsField(consumerId), original);
            int store = site + (original.IsStatic ? 6 : 7);
            if (store >= code.Count || code[site + 1].opcode != OpCodes.Ldelema ||
                !Equals(code[site + 1].operand, typeof(PowerConsumerComponent)) ||
                code[store - 3].opcode != OpCodes.Ldc_I4_2 || code[store - 2].opcode != OpCodes.Ldelem_I4 ||
                code[store - 1].opcode != OpCodes.Conv_I8 || !code[store].StoresField(work) || HasEntry(code[store]))
                throw Missing(original);

            code.InsertRange(store, new[]
            {
                original.IsStatic ? new CodeInstruction(factoryLoad, (byte)5) : new CodeInstruction(factoryLoad),
                new CodeInstruction(entityLoad),
                Call(nameof(ClampToTarget))
            });
            return code;
        }

        private static long ClampToTarget(long absolute, PlanetFactory factory, int entityId)
        {
            PlanetData planet = factory.planet;
            if (!ClampsChargePower(planet)) return absolute;

            PrefabDesc prefab = LDB.items.Select(factory.entityPool[entityId].protoId)?.prefabDesc;
            return prefab == null ? absolute : ClampChargePower(absolute, prefab.workEnergyPerTick, planet,
                ActiveLogisticsChargeScale());
        }

        private static CodeInstruction Call(string helper) => new CodeInstruction(OpCodes.Call,
            PatchHelpers.DeclaredMethod(typeof(DispenserPowerPatches), helper));

        private static bool HasEntry(CodeInstruction instruction) =>
            ((IList)BranchLabels.GetValue(instruction)).Count != 0 || instruction.blocks.Count != 0;

        private static int UniqueIndex(List<CodeInstruction> code, Predicate<CodeInstruction> predicate, MethodBase original)
        {
            int site = code.FindIndex(predicate);
            if (site < 0 || code.FindIndex(site + 1, predicate) >= 0)
                throw Missing(original);
            return site;
        }

        private static InvalidOperationException Missing(MethodBase original) =>
            new InvalidOperationException("Missing unique dispenser power site in " + original.DeclaringType.Name + "." + original.Name);
    }
}
