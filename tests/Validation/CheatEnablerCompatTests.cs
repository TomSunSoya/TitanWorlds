using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CheatEnablerCompatTests
    {
        private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static MethodInfo FixtureMethod(string name) => typeof(CheatEnablerCompatTests).GetMethod(name, AllDeclared);

#if !RELEASE_COMPAT_HOST
        internal static void Register(Action<string, Action> run)
        {
            RegisterCases((name, check) => run(name, P5DysonUiTests.WithReferences(check)));
            CompatInstructionStream.RegisterReleaseCheck(run);
        }
#endif

        internal static void RegisterCases(Action<string, Action> run)
        {
            run("ejector CIL structure composes with EjectAnyway in both orders",
                EjectorPriorityAndBothOrders);
            run("build condition CIL structure composes with CheatEnabler in both orders",
                BuildToolCheckConditionsBothOrders);
            run("reform and starmap CIL structures compose in both orders",
                ReformStarmapAndUxAssistBothOrders);
        }

        // These signature-matched stand-ins are only used while inspecting CIL.
        private static void AddDysonSail(ref EjectorComponent ejector, DysonSwarm swarm,
            VectorLF3 position, VectorLF3 end, int[] consumption) => throw new NotSupportedException();
        private static bool AnyNodeForAbsorb(int starIndex) => throw new NotSupportedException();
        private static bool CheckForMiner(BuildTool tool) => throw new NotSupportedException();
        private static bool ShowStarName(StarData star) => throw new NotSupportedException();
        private static bool HideStarName() => throw new NotSupportedException();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EjectorPriorityAndBothOrders()
        {
            MethodInfo install = typeof(EjectorObstructionPatch).GetMethod("Install", AllDeclared);
            IList installCode = CompatInstructionStream.Read(install);
            int setPriority = -1;
            for (int i = 1; i < installCode.Count; i++)
            {
                if (Op(installCode[i]) == OpCodes.Stfld &&
                    Operand(installCode[i]) is FieldInfo field &&
                    field.Name == "priority" &&
                    field.DeclaringType?.Name == "HarmonyMethod")
                {
                    setPriority = i;
                    break;
                }
            }
            Check(setPriority > 0 && Op(installCode[setPriority - 1]) == OpCodes.Ldc_I4 &&
                Equals(Operand(installCode[setPriority - 1]), 500),
                "EjectorObstructionPatch must install with Priority.HigherThanNormal (500)");

            MethodInfo target = typeof(EjectorComponent).GetMethod(nameof(EjectorComponent.InternalUpdate), AllDeclared);
            MethodInfo rewrite = typeof(EjectorObstructionPatch).GetMethod("Rewrite", AllDeclared);

            // Order A1: TitanWorlds -> EjectAnyway -> SkipBullet -> OverclockEjector
            IList a1 = RunRewrite(rewrite, CompatInstructionStream.Read(target), target, expectedBlocked: 2);
            ApplyCheatEnablerEjectAnyway(a1);
            ApplyCheatEnablerSkipBullet(a1);
            ApplyCheatEnablerOverclockEjector(a1);
            Check(CountCalls(a1, typeof(EjectorObstructionPatch), nameof(EjectorObstructionPatch.IsBlocked)) == 1,
                "Order A1 preserves needFindNextOrbit obstruction check after EjectAnyway strips firing check");
            Check(a1.Cast<object>().Count(c => Op(c) == OpCodes.Call && Operand(c) is MethodInfo m && m.Name == nameof(AddDysonSail)) == 1,
                "Order A1 applies SkipBullet cleanly");

            // Order A2: TitanWorlds -> UXAssist.StopEjectOnNodeComplete -> EjectAnyway
            IList a2 = RunRewrite(rewrite, CompatInstructionStream.Read(target), target, expectedBlocked: 2);
            ApplyUxAssistStopEjectOnNodeComplete(a2);
            ApplyCheatEnablerEjectAnyway(a2);
            Check(CountCalls(a2, typeof(EjectorObstructionPatch), nameof(EjectorObstructionPatch.IsBlocked)) == 1,
                "Order A2 preserves needFindNextOrbit check with StopEjectOnNodeComplete before EjectAnyway");

            // Order A3: TitanWorlds -> EjectAnyway -> UXAssist.StopEjectOnNodeComplete
            IList a3 = RunRewrite(rewrite, CompatInstructionStream.Read(target), target, expectedBlocked: 2);
            ApplyCheatEnablerEjectAnyway(a3);
            ApplyUxAssistStopEjectOnNodeComplete(a3);
            Check(CountCalls(a3, typeof(EjectorObstructionPatch), nameof(EjectorObstructionPatch.IsBlocked)) == 1,
                "Order A3 preserves needFindNextOrbit check with StopEjectOnNodeComplete after EjectAnyway");

            // Order B1: EjectAnyway + SkipBullet + OverclockEjector -> TitanWorlds
            IList b1 = CompatInstructionStream.Read(target);
            ApplyCheatEnablerEjectAnyway(b1);
            ApplyCheatEnablerSkipBullet(b1);
            ApplyCheatEnablerOverclockEjector(b1);
            b1 = RunRewrite(rewrite, b1, target, expectedBlocked: 1);

            // Order B2: EjectAnyway -> StopEjectOnNodeComplete -> TitanWorlds
            IList b2 = CompatInstructionStream.Read(target);
            ApplyCheatEnablerEjectAnyway(b2);
            ApplyUxAssistStopEjectOnNodeComplete(b2);
            RunRewrite(rewrite, b2, target, expectedBlocked: 1);

            // Order B3: StopEjectOnNodeComplete -> EjectAnyway -> TitanWorlds
            IList b3 = CompatInstructionStream.Read(target);
            ApplyUxAssistStopEjectOnNodeComplete(b3);
            ApplyCheatEnablerEjectAnyway(b3);
            RunRewrite(rewrite, b3, target, expectedBlocked: 1);

            // Fail-closed counterexample 1: unexpected 120d constant inside firing loop.
            IList badDouble = CompatInstructionStream.Read(target);
            int last120 = FindLastIndex(badDouble, c => Op(c) == OpCodes.Ldc_R8 && Operand(c) is double d && d == 120d);
            Check(last120 >= 0, "expected second 120d in native InternalUpdate");
            SetInstruction(badDouble[last120], OpCodes.Ldc_R8, 121d);
            ExpectThrow<InvalidOperationException>(() => RunTranspiler(rewrite, badDouble, target),
                "unexpected 120d constant mutation must fail closed");

            // Fail-closed counterexample 2: half-corrupted firing loop (end without start).
            IList halfLoop = CompatInstructionStream.Read(target);
            FieldInfo planet = typeof(EjectorComponent).GetField(nameof(EjectorComponent.planetId));
            int fireLoopStart = -1;
            for (int i = 0; i + 3 < halfLoop.Count; i++)
            {
                if (LoadsLocal(halfLoop[i], 4) && Op(halfLoop[i + 1]) == OpCodes.Ldc_I4_1 &&
                    Op(halfLoop[i + 2]) == OpCodes.Add && StoresLocal(halfLoop[i + 3], 29))
                {
                    fireLoopStart = i;
                    break;
                }
            }
            Check(fireLoopStart >= 0, "expected firing loop header in native InternalUpdate");
            for (int k = 0; k < 4; k++) halfLoop.RemoveAt(fireLoopStart);
            ExpectThrow<InvalidOperationException>(() => RunTranspiler(rewrite, halfLoop, target),
                "partially missing firing loop must fail closed");

            // Fail-closed counterexample 3: firing loop removed while leaving unrelated instructions after stloc flag3.
            IList leftoverTail = CompatInstructionStream.Read(target);
            int fireEnd = -1;
            for (int i = fireLoopStart; i + 5 < leftoverTail.Count; i++)
            {
                if (LoadsLocal(leftoverTail[i], 29) && Op(leftoverTail[i + 1]) == OpCodes.Ldarg_0 &&
                    Equals(Operand(leftoverTail[i + 2]), planet) && Op(leftoverTail[i + 3]) == OpCodes.Ldc_I4_2 &&
                    Op(leftoverTail[i + 4]) == OpCodes.Add &&
                    (Op(leftoverTail[i + 5]) == OpCodes.Ble || Op(leftoverTail[i + 5]) == OpCodes.Ble_S))
                {
                    fireEnd = i + 6;
                    break;
                }
            }
            Check(fireEnd > fireLoopStart, "expected firing loop footer");
            RemoveRange(leftoverTail, fireLoopStart, fireEnd - fireLoopStart);
            ExpectThrow<InvalidOperationException>(() => RunTranspiler(rewrite, leftoverTail, target),
                "non-EjectAnyway partial removal leaving gate instructions before autoOrbit must fail closed");

            // Fail-closed counterexample 4: EjectAnyway plus stray 120d later in method.
            IList strayDouble = CompatInstructionStream.Read(target);
            ApplyCheatEnablerEjectAnyway(strayDouble);
            strayDouble.Insert(strayDouble.Count - 2, MakeInstruction(strayDouble, OpCodes.Ldc_R8, 120d));
            strayDouble.Insert(strayDouble.Count - 2, MakeInstruction(strayDouble, OpCodes.Pop, null));
            ExpectThrow<InvalidOperationException>(() => RunTranspiler(rewrite, strayDouble, target),
                "stray 120d after autoEnd must fail closed");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BuildToolCheckConditionsBothOrders()
        {
            // 1. BuildTool_Path.CheckBuildConditions: CheatEnabler NoConditionBuild (Priority.First) vs TW AlignPlacement.
            MethodInfo pathMethod = typeof(BuildTool_Path).GetMethod(nameof(BuildTool_Path.CheckBuildConditions), AllDeclared);
            MethodInfo alignPlacement = typeof(BuildSurfacePlane).GetMethod("AlignPlacement", AllDeclared);

            IList pCeFirst = CompatInstructionStream.Read(pathMethod);
            ApplyNoConditionBuildPath(pCeFirst);
            pCeFirst = RunTranspiler(alignPlacement, pCeFirst, pathMethod);
            Check(CountCalls(pCeFirst, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 7,
                "Path CE->TW keeps all 7 LayerOrigin sites");

            IList pTwFirst = RunTranspiler(alignPlacement, CompatInstructionStream.Read(pathMethod), pathMethod);
            ApplyNoConditionBuildPath(pTwFirst);
            Check(CountCalls(pTwFirst, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 7,
                "Path TW->CE composes cleanly");

            // 2. BuildTool_Click.CheckBuildConditions: RemovePowerSpaceLimit + WaterPumperPatch + NoConditionBuild vs 3 TW transpilers.
            MethodInfo clickMethod = typeof(BuildTool_Click).GetMethod(nameof(BuildTool_Click.CheckBuildConditions), AllDeclared);
            MethodInfo collectorHook = typeof(CollectorLatitudePatches).GetMethod("UseAnyLatitude", AllDeclared);
            MethodInfo minerClick = typeof(ScaledMinerRangePatches).GetMethod("AdaptClick", AllDeclared);

            IList cTwFirst = CompatInstructionStream.Read(clickMethod);
            cTwFirst = RunTranspiler(collectorHook, cTwFirst, clickMethod);
            cTwFirst = RunTranspiler(minerClick, cTwFirst, clickMethod);
            cTwFirst = RunTranspiler(alignPlacement, cTwFirst, clickMethod);
            ApplyRemovePowerSpaceLimit(cTwFirst);
            ApplyWaterPumper(cTwFirst);
            ApplyNoConditionBuildClick(cTwFirst);
            VerifyClickHooks(cTwFirst, "Click TW->CE");

            IList cCeFirst = CompatInstructionStream.Read(clickMethod);
            ApplyRemovePowerSpaceLimit(cCeFirst);
            ApplyWaterPumper(cCeFirst);
            cCeFirst = RunTranspiler(collectorHook, cCeFirst, clickMethod);
            cCeFirst = RunTranspiler(minerClick, cCeFirst, clickMethod);
            cCeFirst = RunTranspiler(alignPlacement, cCeFirst, clickMethod);
            ApplyNoConditionBuildClick(cCeFirst);
            VerifyClickHooks(cCeFirst, "Click CE->TW (Normal before Last)");

            IList cPrefixToo = CompatInstructionStream.Read(clickMethod);
            ApplyRemovePowerSpaceLimit(cPrefixToo);
            ApplyWaterPumper(cPrefixToo);
            ApplyNoConditionBuildClick(cPrefixToo);
            cPrefixToo = RunTranspiler(collectorHook, cPrefixToo, clickMethod);
            cPrefixToo = RunTranspiler(minerClick, cPrefixToo, clickMethod);
            cPrefixToo = RunTranspiler(alignPlacement, cPrefixToo, clickMethod);
            VerifyClickHooks(cPrefixToo, "Click CE->TW even if Priority.Last already prepended");

            // 3. BuildTool_BlueprintPaste.CheckBuildConditions: RemovePowerSpaceLimit + WaterPumperPatch + NoConditionBuild vs all 8 TW transpilers.
            MethodInfo pasteMethod = typeof(BuildTool_BlueprintPaste).GetMethod(nameof(BuildTool_BlueprintPaste.CheckBuildConditions), AllDeclared);
            var pasteTw = new MethodInfo[]
            {
                collectorHook,
                typeof(ScaledMinerRangePatches).GetMethod("AdaptBlueprint", AllDeclared),
                typeof(FoundationSurfacePatches).GetMethod("BlueprintStackHeight", AllDeclared),
                alignPlacement,
                typeof(BuildSurfaceAttachmentPatches).GetMethod("AlignInserterBurialLimit", AllDeclared),
                typeof(ScaledBlueprintBeltPatches).GetMethod("UseBaseGridDistance", AllDeclared),
                typeof(ScaledInserterClearancePatches).GetMethod("NormalizeMinimumClearance", AllDeclared),
                typeof(ScaledSpraycoaterPatches).GetMethod("UseOwningShape", AllDeclared)
            };

            IList bpTwFirst = CompatInstructionStream.Read(pasteMethod);
            foreach (MethodInfo t in pasteTw) bpTwFirst = RunTranspiler(t, bpTwFirst, pasteMethod);
            ApplyRemovePowerSpaceLimit(bpTwFirst);
            ApplyWaterPumper(bpTwFirst);
            ApplyNoConditionBuildClick(bpTwFirst);
            VerifyBlueprintPasteHooks(bpTwFirst, "BlueprintPaste TW->CE");

            IList bpCeFirst = CompatInstructionStream.Read(pasteMethod);
            ApplyRemovePowerSpaceLimit(bpCeFirst);
            ApplyWaterPumper(bpCeFirst);
            foreach (MethodInfo t in pasteTw) bpCeFirst = RunTranspiler(t, bpCeFirst, pasteMethod);
            ApplyNoConditionBuildClick(bpCeFirst);
            VerifyBlueprintPasteHooks(bpCeFirst, "BlueprintPaste CE->TW (Normal before Last)");

            // 4. BuildTool_Addon & BuildTool_Inserter: Verify TW installs at default priority (strictly before CheatEnabler Priority.Last).
            VerifyDefaultPriorityHookMethod(typeof(BuildSurfaceAttachmentPatches), "Install", expectedPrioritySets: 0);
            VerifyDefaultPriorityHookMethod(typeof(ScaledSpraycoaterPatches), "Install", expectedPrioritySets: 1, allowAfterMethodName: "AfterFactoryImport");
            VerifyDefaultPriorityHookMethod(typeof(ScaledInserterClearancePatches), "Install", expectedPrioritySets: 0);

            MethodInfo addonMethod = typeof(BuildTool_Addon).GetMethod(nameof(BuildTool_Addon.CheckBuildConditions), AllDeclared);
            IList addon = CompatInstructionStream.Read(addonMethod);
            addon = RunTranspiler(typeof(BuildSurfaceAttachmentPatches).GetMethod("AlignAttachmentLimits", AllDeclared), addon, addonMethod);
            addon = RunTranspiler(typeof(ScaledSpraycoaterPatches).GetMethod("UseOwningShape", AllDeclared), addon, addonMethod);
            Check(CountCalls(addon, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 3 &&
                CountCalls(addon, typeof(ScaledSpraycoaterPatches), "BuildShape") == 1,
                "Addon TW transpilers run cleanly before NoConditionBuild Priority.Last");

            MethodInfo inserterMethod = typeof(BuildTool_Inserter).GetMethod(nameof(BuildTool_Inserter.CheckBuildConditions), AllDeclared);
            IList inserter = CompatInstructionStream.Read(inserterMethod);
            inserter = RunTranspiler(typeof(BuildSurfaceAttachmentPatches).GetMethod("AlignInserterBurialLimit", AllDeclared), inserter, inserterMethod);
            inserter = RunTranspiler(typeof(ScaledInserterClearancePatches).GetMethod("NormalizeMinimumClearance", AllDeclared), inserter, inserterMethod);
            Check(CountCalls(inserter, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 1 &&
                CountCalls(inserter, typeof(ScaledInserterClearancePatches), "WorldClearanceSquared") == 1,
                "Inserter TW transpilers run cleanly before NoConditionBuild Priority.Last");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReformStarmapAndUxAssistBothOrders()
        {
            // 1. BuildTool_BlueprintPaste.DetermineReforms: CheatEnabler TerraformAnyway vs TW UseRawHeightUnits.
            MethodInfo reformMethod = typeof(BuildTool_BlueprintPaste).GetMethod("DetermineReforms", AllDeclared);
            MethodInfo useRaw = typeof(FoundationSurfacePatches).GetMethod("UseRawHeightUnits", AllDeclared);
            FieldInfo rawRadius = typeof(PlanetData).GetField(nameof(PlanetData.radius));

            IList rTwFirst = RunTranspiler(useRaw, CompatInstructionStream.Read(reformMethod), reformMethod);
            ApplyTerraformAnywayDetermineReforms(rTwFirst);
            Check(rTwFirst.Cast<object>().Any(c => Op(c) == OpCodes.Ldfld && Equals(Operand(c), rawRadius)),
                "DetermineReforms TW->CE keeps PlanetData.radius");

            IList rCeFirst = CompatInstructionStream.Read(reformMethod);
            ApplyTerraformAnywayDetermineReforms(rCeFirst);
            rCeFirst = RunTranspiler(useRaw, rCeFirst, reformMethod);
            Check(rCeFirst.Cast<object>().Any(c => Op(c) == OpCodes.Ldfld && Equals(Operand(c), rawRadius)),
                "DetermineReforms CE->TW keeps PlanetData.radius");

            // 2. UIStarmap.UpdateCursorView & SandboxRightClickFastTravelLogic: InstantTeleport vs AnchorCursorLabels.
            MethodInfo anchorLabels = typeof(VirtualAnchorPresentation).GetMethod("AnchorCursorLabels", AllDeclared);
            foreach (var spec in new[]
            {
                (Method: typeof(UIStarmap).GetMethod("UpdateCursorView", AllDeclared), Names: 3, Types: 1),
                (Method: typeof(UIStarmap).GetMethod("SandboxRightClickFastTravelLogic", AllDeclared), Names: 1, Types: 0)
            })
            {
                IList sTwFirst = RunTranspiler(anchorLabels, CompatInstructionStream.Read(spec.Method), spec.Method);
                ApplyInstantTeleport(sTwFirst);
                VerifyStarmapCursor(sTwFirst, spec.Names, spec.Types, spec.Method.Name + " TW->CE");

                IList sCeFirst = CompatInstructionStream.Read(spec.Method);
                ApplyInstantTeleport(sCeFirst);
                sCeFirst = RunTranspiler(anchorLabels, sCeFirst, spec.Method);
                VerifyStarmapCursor(sCeFirst, spec.Names, spec.Types, spec.Method.Name + " CE->TW");
            }

            // 3. UIStarmapStar._OnLateUpdate: always-on UXAssist star-name patch vs CentralStarmapMembers.MapLabelOcclusion.
            MethodInfo starUpdate = typeof(UIStarmapStar).GetMethod("_OnLateUpdate", AllDeclared);
            MethodInfo mapOcclusion = typeof(CentralStarmapMembers).GetMethod("MapLabelOcclusion", AllDeclared);

            IList uTwFirst = RunTranspiler(mapOcclusion, CompatInstructionStream.Read(starUpdate), starUpdate);
            ApplyUxAssistStarName(uTwFirst);
            Check(CountCalls(uTwFirst, typeof(CentralStarmapMembers), "MapHit") == 1 &&
                HasStarNamePatch(uTwFirst),
                "UIStarmapStar._OnLateUpdate TW->UXAssist composes cleanly");

            IList uUxFirst = CompatInstructionStream.Read(starUpdate);
            ApplyUxAssistStarName(uUxFirst);
            uUxFirst = RunTranspiler(mapOcclusion, uUxFirst, starUpdate);
            Check(CountCalls(uUxFirst, typeof(CentralStarmapMembers), "MapHit") == 1 &&
                HasStarNamePatch(uUxFirst),
                "UIStarmapStar._OnLateUpdate UXAssist->TW composes cleanly");
        }

        private static bool HasStarNamePatch(IList code) =>
            CountCalls(code, typeof(CheatEnablerCompatTests), nameof(ShowStarName)) == 1 &&
            CountCalls(code, typeof(CheatEnablerCompatTests), nameof(HideStarName)) == 1 ||
            code.Cast<object>().Any(c => Operand(c) is FieldInfo field &&
                field.Name == "ShowAllStarsNameStatus" && field.DeclaringType?.Assembly.GetName().Name == "UXAssist");

        private static IList RunRewrite(MethodInfo rewrite, IList input, MethodBase target, int expectedBlocked)
        {
            IList result = RunTranspiler(rewrite, input, target);
            int actual = CountCalls(result, typeof(EjectorObstructionPatch), nameof(EjectorObstructionPatch.IsBlocked));
            Check(actual == expectedBlocked, "expected " + expectedBlocked + " IsBlocked calls, found " + actual);
            return result;
        }

        private static void VerifyClickHooks(IList code, string label)
        {
            Check(CountCalls(code, typeof(CollectorLatitudePatches), nameof(CollectorLatitudePatches.CollectorAxisOffset)) == 1, label + ": collector hook");
            Check(CountCalls(code, typeof(ScaledMinerRangePatches), "QueryCandidateVeins") == 2, label + ": miner query");
            Check(CountCalls(code, typeof(ScaledMinerRangePatches), "PlacementRange") == 2, label + ": miner range");
            Check(CountCalls(code, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 4, label + ": build plane");
            Check(code.Cast<object>().Count(c => Op(c) == OpCodes.Ldc_R4 && Equals(Operand(c), 110.25f)) == 0, label + ": 110.25f removed");
            Check(code.Cast<object>().Count(c => Op(c) == OpCodes.Ldc_R4 && Equals(Operand(c), 144f)) == 0, label + ": 144f removed");
            Check(code.Cast<object>().Count(c => LoadsInt(c, (int)EBuildCondition.NeedWater)) == 1, label + ": only initial NeedWater remains");
        }

        private static void VerifyBlueprintPasteHooks(IList code, string label)
        {
            Check(CountCalls(code, typeof(CollectorLatitudePatches), nameof(CollectorLatitudePatches.CollectorAxisOffset)) == 1, label + ": collector hook");
            Check(CountCalls(code, typeof(ScaledMinerRangePatches), "QueryCandidateVeins") == 2, label + ": miner query");
            Check(CountCalls(code, typeof(ScaledMinerRangePatches), "BlueprintDelta") == 2, label + ": miner delta");
            Check(CountCalls(code, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.Radius)) == 1, label + ": stack height");
            Check(CountCalls(code, typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin)) == 7, label + ": 6 plane + 1 inserter burial");
            Check(CountCalls(code, typeof(ScaledBlueprintBeltPatches), "LinkDistanceSquared") == 1, label + ": belt distance");
            Check(CountCalls(code, typeof(ScaledInserterClearancePatches), "WorldClearanceSquared") == 1, label + ": inserter clearance");
            Check(CountCalls(code, typeof(ScaledSpraycoaterPatches), "BuildShape") == 1, label + ": spraycoater shape");
            Check(code.Cast<object>().Count(c => Op(c) == OpCodes.Ldc_R4 && Equals(Operand(c), 110.25f)) == 0, label + ": 110.25f removed");
            Check(code.Cast<object>().Count(c => Op(c) == OpCodes.Ldc_R4 && Equals(Operand(c), 144f)) == 0, label + ": 144f removed");
            Check(code.Cast<object>().Count(c => LoadsInt(c, (int)EBuildCondition.NeedWater)) == 1, label + ": only initial NeedWater remains");
        }

        private static void VerifyDefaultPriorityHookMethod(Type type, string installMethod, int expectedPrioritySets,
            string allowAfterMethodName = null)
        {
            MethodInfo method = type.GetMethod(installMethod, AllDeclared);
            IList code = CompatInstructionStream.Read(method);
            int markerIndex = allowAfterMethodName == null
                ? code.Count
                : FindForward(code, 0, (c, _) => Operand(c) is string s && s == allowAfterMethodName);
            Check(allowAfterMethodName == null || markerIndex >= 0, type.Name + " missing " + allowAfterMethodName);
            int seen = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (Op(code[i]) != OpCodes.Stfld || !(Operand(code[i]) is FieldInfo field) || field.Name != "priority") continue;
                seen++;
                Check(i > markerIndex, type.Name + " must not set custom priority on CheckBuildConditions transpilers");
            }
            Check(seen == expectedPrioritySets, type.Name + " unexpected priority assignment count: " + seen);
        }

        private static void VerifyStarmapCursor(IList code, int expectedNames, int expectedTypes, string label)
        {
            Check(CountCalls(code, typeof(VirtualAnchorPresentation), "DisplayStarName") == expectedNames, label + ": displayName");
            Check(CountCalls(code, typeof(VirtualAnchorPresentation), "DisplayStarType") == expectedTypes, label + ": typeString");
            MethodInfo sandbox = typeof(GameMain).GetProperty(nameof(GameMain.sandboxToolsEnabled))?.GetGetMethod(true);
            Check(!code.Cast<object>().Any(c => Equals(Operand(c), sandbox)), label + ": sandboxToolsEnabled replaced");
        }

        // Structural fixtures for the overlapping CIL. Optional release-DLL runs call the vendor transpilers directly.

        private static void ApplyCheatEnablerEjectAnyway(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.DysonSpherePatch+EjectAnywayPatch",
                "EjectorComponent_InternalUpdate_Transpiler")) return;
            int angle = FindLastIndex(code, c => Op(c) == OpCodes.Ldc_R8 && Operand(c) is double d && Math.Abs(d - 0.08715574) < 1e-8);
            Check(angle >= 3, "EjectAnyway missing 0.08715574 anchor");
            int start = angle - 3;

            FieldInfo bulletCount = typeof(EjectorComponent).GetField(nameof(EjectorComponent.bulletCount));
            int bullet = FindForward(code, angle, (c, idx) =>
                idx + 1 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), bulletCount));
            Check(bullet >= start, "EjectAnyway missing bulletCount anchor");
            RemoveRange(code, start, bullet - start);

            int flagStore = FindForward(code, start, (c, _) => StoresLocal(c));
            Check(flagStore >= start, "EjectAnyway missing flag3 stloc");
            int start2 = flagStore + 1;

            FieldInfo autoOrbit = typeof(EjectorComponent).GetField(nameof(EjectorComponent.autoOrbit));
            int end2 = FindForward(code, start2, (c, idx) =>
                idx + 1 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), autoOrbit));
            Check(end2 >= start2, "EjectAnyway missing autoOrbit anchor");
            RemoveRange(code, start2, end2 - start2);
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyCheatEnablerSkipBullet(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.DysonSpherePatch+SkipBulletPatch",
                "EjectorComponent_InternalUpdate_Transpiler")) return;
            int ten = FindForward(code, 0, (c, _) => Op(c) == OpCodes.Ldc_R4 && Operand(c) is float f && f == 10f);
            Check(ten >= 0, "SkipBullet missing 10f anchor");
            int start = ten + 2;
            FieldInfo direction = typeof(EjectorComponent).GetField(nameof(EjectorComponent.direction));
            int dir = FindForward(code, start, (c, idx) =>
                idx + 1 < code.Count && Op(c) == OpCodes.Ldc_I4_M1 && Equals(Operand(code[idx + 1]), direction));
            Check(dir > start, "SkipBullet missing direction=-1 anchor");
            int end = dir + 2;
            RemoveRange(code, start, end - start);
            InsertRange(code, start, new[]
            {
                MakeInstruction(code, OpCodes.Ldarg_0, null),
                MakeInstruction(code, OpCodes.Ldarg_3, null),
                MakeInstruction(code, OpCodes.Ldloc_S, (byte)9),
                MakeInstruction(code, OpCodes.Ldloc_S, (byte)11),
                MakeInstruction(code, OpCodes.Ldarg_S, (byte)6),
                MakeInstruction(code, OpCodes.Call, FixtureMethod(nameof(AddDysonSail)))
            });
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyCheatEnablerOverclockEjector(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.DysonSpherePatch+OverclockEjector",
                "EjectComponent_InternalUpdate_Transpiler")) return;
            int first = FindForward(code, 0, (c, _) => Op(c) == OpCodes.Stloc_1);
            Check(first >= 0, "OverclockEjector missing first stloc.1");
            InsertRange(code, first, new[]
            {
                MakeInstruction(code, OpCodes.Ldc_I4_S, (sbyte)10),
                MakeInstruction(code, OpCodes.Mul, null)
            });
            int after = first + 3;
            int second = FindForward(code, after, (c, _) => Op(c) == OpCodes.Stloc_1);
            Check(second >= after, "OverclockEjector missing second stloc.1");
            RemoveRange(code, after, second + 1 - after);
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyUxAssistStopEjectOnNodeComplete(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "UXAssist.Patches.DysonSpherePatch+StopEjectOnNodeComplete",
                "EjectorComponent_InternalUpdate_Transpiler")) return;
            FieldInfo runtimeOrbitId = typeof(EjectorComponent).GetField(nameof(EjectorComponent.runtimeOrbitId));
            int check = FindForward(code, 0, (c, idx) =>
                idx + 2 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), runtimeOrbitId) &&
                Op(code[idx + 2]) == OpCodes.Brtrue);
            Check(check >= 0, "StopEjectOnNodeComplete missing runtimeOrbitId brtrue");
            InsertRange(code, check + 2, new[]
            {
                MakeInstruction(code, OpCodes.Ldc_I4_0, null),
                MakeInstruction(code, OpCodes.Cgt, null),
                MakeInstruction(code, OpCodes.Ldarg_3, null),
                MakeInstruction(code, OpCodes.Ldfld, typeof(DysonSwarm).GetField(nameof(DysonSwarm.starData))),
                MakeInstruction(code, OpCodes.Ldfld, typeof(StarData).GetField(nameof(StarData.index))),
                MakeInstruction(code, OpCodes.Call, FixtureMethod(nameof(AnyNodeForAbsorb))),
                MakeInstruction(code, OpCodes.And, null)
            });

            FieldInfo autoOrbit = typeof(EjectorComponent).GetField(nameof(EjectorComponent.autoOrbit));
            int pos = check + 9;
            int autoCheck = FindForward(code, pos, (c, idx) =>
                idx + 2 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), autoOrbit) &&
                Branches(code[idx + 2]));
            Check(autoCheck >= pos, "StopEjectOnNodeComplete missing autoOrbit branch");
            object jmpTarget = Operand(code[autoCheck + 2]);
            object entry = MakeInstruction(code, OpCodes.Ldarg_0, null);
            CompatInstructionStream.MoveLabels(code[autoCheck], entry);
            InsertRange(code, autoCheck, new[]
            {
                entry,
                MakeInstruction(code, OpCodes.Ldfld, runtimeOrbitId),
                MakeInstruction(code, OpCodes.Brtrue, jmpTarget)
            });
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyNoConditionBuildPath(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.Factory.NoConditionBuild",
                "BuildTool_Path_CheckBuildConditions_Transpiler")) return;
            MethodInfo previews = typeof(BuildTool).GetProperty(nameof(BuildTool.buildPreviews)).GetGetMethod(true);
            MethodInfo count = typeof(List<BuildPreview>).GetProperty(nameof(List<BuildPreview>.Count)).GetGetMethod(true);
            FieldInfo confirm = typeof(BuildTool_Path).GetField(nameof(BuildTool_Path.waitForConfirm));

            Label countEntry = CompatInstructionStream.Generator(code).DefineLabel();
            Label confirmEntry = CompatInstructionStream.Generator(code).DefineLabel();
            code.Insert(0, MakeInstruction(code, OpCodes.Br, countEntry));
            int header = FindForward(code, 1, (c, idx) =>
                idx + 3 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), previews) &&
                Equals(Operand(code[idx + 2]), count) && StoresLocal(code[idx + 3]));
            Check(header > 0, "NoConditionBuild Path missing buildPreviews.Count");
            CompatInstructionStream.Labels(code[header]).Add(countEntry);
            code.Insert(header + 4, MakeInstruction(code, OpCodes.Br, confirmEntry));

            int wait = FindForward(code, header + 5, (c, idx) =>
                idx + 4 < code.Count && LoadsLocal(c) && Branches(code[idx + 1]) &&
                Op(code[idx + 2]) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 3]), confirm) && Branches(code[idx + 4]));
            Check(wait > header, "NoConditionBuild Path missing waitForConfirm check");
            object setFlag = MakeInstruction(code, OpCodes.Ldc_I4_1, null);
            CompatInstructionStream.Labels(setFlag).Add(confirmEntry);
            OpCode load = Op(code[wait]);
            OpCode store = load == OpCodes.Ldloc_0 ? OpCodes.Stloc_0 : load == OpCodes.Ldloc_1 ? OpCodes.Stloc_1 :
                load == OpCodes.Ldloc_2 ? OpCodes.Stloc_2 : load == OpCodes.Ldloc_3 ? OpCodes.Stloc_3 :
                load == OpCodes.Ldloc_S ? OpCodes.Stloc_S : OpCodes.Stloc;
            InsertRange(code, wait, new[] { setFlag, MakeInstruction(code, store, Operand(code[wait])) });
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyNoConditionBuildClick(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.Factory.NoConditionBuild",
                "BuildTool_Click_CheckBuildConditions_Transpiler")) return;
            Label original = CompatInstructionStream.Generator(code).DefineLabel();
            CompatInstructionStream.Labels(code[0]).Add(original);
            InsertRange(code, 0, new[]
            {
                MakeInstruction(code, OpCodes.Ldarg_0, null),
                MakeInstruction(code, OpCodes.Call, FixtureMethod(nameof(CheckForMiner))),
                MakeInstruction(code, OpCodes.Brfalse_S, original),
                MakeInstruction(code, OpCodes.Ldc_I4_1, null),
                MakeInstruction(code, OpCodes.Ret, null)
            });
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyRemovePowerSpaceLimit(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.Factory.RemovePowerSpaceLimit",
                "BuildTool_CheckBuildConditions_Transpiler")) return;
            for (int i = 0; i < code.Count; i++)
            {
                if (Op(code[i]) == OpCodes.Ldc_R4 && Operand(code[i]) is float f && (f == 110.25f || f == 144f))
                    SetInstruction(code[i], OpCodes.Ldc_R4, 1f);
            }
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyWaterPumper(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.PlanetPatch+WaterPumperPatch",
                "BuildTool_CheckBuildConditions_Transpiler")) return;
            int needWater = (int)EBuildCondition.NeedWater;
            int first = FindForward(code, 0, (c, _) => LoadsInt(c, needWater));
            Check(first >= 0, "WaterPumper missing first NeedWater");
            int matches = 0;
            for (int i = first + 1; i < code.Count; i++)
            {
                if (!LoadsInt(code[i], needWater)) continue;
                SetInstruction(code[i], OpCodes.Ldc_I4_S, (sbyte)0);
                matches++;
            }
            Check(matches >= 1, "WaterPumper missing subsequent NeedWater checks");
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyTerraformAnywayDetermineReforms(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.PlanetPatch+TerraformAnyway",
                "BuildTool_BlueprintPaste_DetermineReforms_Patch")) return;
            MethodInfo player = typeof(BuildTool).GetProperty(nameof(BuildTool.player)).GetGetMethod(true);
            MethodInfo sandCount = typeof(Player).GetProperty(nameof(Player.sandCount)).GetGetMethod(true);
            int sand = FindForward(code, 0, (c, idx) =>
                idx + 3 < code.Count && Op(c) == OpCodes.Ldarg_0 && Equals(Operand(code[idx + 1]), player) &&
                Equals(Operand(code[idx + 2]), sandCount) && StoresLocal(code[idx + 3]));
            Check(sand >= 0, "TerraformAnyway DetermineReforms missing sandCount");
            int bge = FindForward(code, sand + 4, (c, idx) =>
                idx + 3 < code.Count && LoadsLocal(c) && LoadsLocal(code[idx + 1]) &&
                Op(code[idx + 2]) == OpCodes.Conv_I8 &&
                (Op(code[idx + 3]) == OpCodes.Bge || Op(code[idx + 3]) == OpCodes.Bge_S));
            Check(bge > sand, "TerraformAnyway DetermineReforms missing sand comparison");
            CompatInstructionStream.MoveLabels(code[bge], code[bge + 3]);
            RemoveRange(code, bge, 3);
            SetInstruction(code[bge], OpCodes.Br, Operand(code[bge]));
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyInstantTeleport(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "CheatEnabler.Patches.PlayerPatch+InstantTeleport",
                "UIGlobemap__OnUpdate_Transpiler")) return;
            MethodInfo sandbox = typeof(GameMain).GetProperty(nameof(GameMain.sandboxToolsEnabled)).GetGetMethod(true);
            int replaced = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!Equals(Operand(code[i]), sandbox)) continue;
                SetInstruction(code[i], OpCodes.Ldc_I4_1, null);
                replaced++;
            }
            Check(replaced >= 1, "InstantTeleport missing sandboxToolsEnabled");
            CompatInstructionStream.VerifyTargets(code);
        }

        private static void ApplyUxAssistStarName(IList code)
        {
            if (CompatInstructionStream.ApplyExternal(code, "UXAssist.Patches.PlayerPatch",
                "UIStarmapStar__OnLateUpdate_Transpiler")) return;
            FieldInfo projected = typeof(UIStarmapStar).GetField(nameof(UIStarmapStar.projectedCoord));
            int coord = FindForward(code, 0, (c, idx) =>
                idx + 1 < code.Count && Equals(Operand(c), projected) && Op(code[idx + 1]) == OpCodes.Ldarg_0);
            Check(coord >= 0, "UXAssist StarName missing projectedCoord");
            int branch = FindForward(code, coord + 2, (c, idx) =>
                idx + 2 < code.Count && StoresLocal(c) && LoadsLocal(code[idx + 1]) && Branches(code[idx + 2]));
            Check(branch > coord, "UXAssist StarName missing visibility branch");
            object original = code[branch + 3];
            object jump = Operand(code[branch + 2]);
            Label resume = CompatInstructionStream.Generator(code).DefineLabel();
            object entry = MakeInstruction(code, OpCodes.Ldarg_0, null);
            CompatInstructionStream.MoveLabels(original, entry);
            CompatInstructionStream.Labels(original).Add(resume);
            InsertRange(code, branch + 3, new[]
            {
                entry,
                MakeInstruction(code, OpCodes.Ldfld, typeof(UIStarmapStar).GetField(nameof(UIStarmapStar.star))),
                MakeInstruction(code, OpCodes.Call, FixtureMethod(nameof(ShowStarName))),
                MakeInstruction(code, OpCodes.Brtrue, jump),
                MakeInstruction(code, OpCodes.Call, FixtureMethod(nameof(HideStarName))),
                MakeInstruction(code, OpCodes.Brfalse, resume),
                MakeInstruction(code, OpCodes.Ldc_I4_0, null),
                MakeInstruction(code, OpCodes.Stloc_1, null),
                MakeInstruction(code, OpCodes.Br, jump)
            });
            CompatInstructionStream.VerifyTargets(code);
        }

        // ---- Reflection helpers matching P5DysonUiTests ----

        private static IList RunTranspiler(MethodInfo transpiler, IList code, MethodBase target)
        {
            ParameterInfo[] parameters = transpiler.GetParameters();
            object[] args = parameters.Length == 1
                ? new object[] { code }
                : new object[] { code, target };
            try
            {
                var enumerable = (IEnumerable)transpiler.Invoke(null, args);
                Type elemType = code[0].GetType();
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elemType));
                foreach (object item in enumerable) list.Add(item);
                CompatInstructionStream.Track(code, list);
                CompatInstructionStream.VerifyTargets(list);
                return list;
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                throw error.InnerException;
            }
        }

        private static int CountCalls(IList code, Type owner, string name) =>
            code.Cast<object>().Count(c =>
                (Op(c) == OpCodes.Call || Op(c) == OpCodes.Callvirt) &&
                Operand(c) is MethodInfo method &&
                method.DeclaringType == owner &&
                method.Name == name);

        private static int FindForward(IList code, int start, Func<object, int, bool> match)
        {
            for (int i = start; i < code.Count; i++)
                if (match(code[i], i)) return i;
            return -1;
        }

        private static int FindLastIndex(IList code, Func<object, bool> match)
        {
            for (int i = code.Count - 1; i >= 0; i--)
                if (match(code[i])) return i;
            return -1;
        }

        private static void RemoveRange(IList code, int index, int count)
        {
            for (int k = 0; k < count; k++) code.RemoveAt(index);
        }

        private static void InsertRange(IList code, int index, object[] items)
        {
            for (int k = 0; k < items.Length; k++) code.Insert(index + k, items[k]);
        }

        private static object MakeInstruction(IList templateList, OpCode opcode, object operand) =>
            Activator.CreateInstance(templateList[0].GetType(), new[] { (object)opcode, operand });

        private static OpCode Op(object instruction) =>
            (OpCode)instruction.GetType().GetField("opcode").GetValue(instruction);

        private static object Operand(object instruction) =>
            instruction.GetType().GetField("operand").GetValue(instruction);

        private static void SetInstruction(object instruction, OpCode opcode, object operand)
        {
            instruction.GetType().GetField("opcode").SetValue(instruction, opcode);
            instruction.GetType().GetField("operand").SetValue(instruction, operand);
        }

        private static bool LoadsInt(object c, int value)
        {
            OpCode op = Op(c);
            object operand = Operand(c);
            return (op == OpCodes.Ldc_I4 && operand is int i && i == value) ||
                (op == OpCodes.Ldc_I4_S && operand is sbyte s && s == value);
        }

        private static bool LoadsLocal(object c)
        {
            OpCode op = Op(c);
            return op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 ||
                op == OpCodes.Ldloc_3 || op == OpCodes.Ldloc_S || op == OpCodes.Ldloc;
        }

        private static bool LoadsLocal(object c, int slot)
        {
            if (!LoadsLocal(c)) return false;
            OpCode op = Op(c);
            if (op == OpCodes.Ldloc_0) return slot == 0;
            if (op == OpCodes.Ldloc_1) return slot == 1;
            if (op == OpCodes.Ldloc_2) return slot == 2;
            if (op == OpCodes.Ldloc_3) return slot == 3;
            return LocalOperand(c) == slot;
        }

        private static bool StoresLocal(object c)
        {
            OpCode op = Op(c);
            return op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 ||
                op == OpCodes.Stloc_3 || op == OpCodes.Stloc_S || op == OpCodes.Stloc;
        }

        private static bool StoresLocal(object c, int slot)
        {
            if (!StoresLocal(c)) return false;
            OpCode op = Op(c);
            if (op == OpCodes.Stloc_0) return slot == 0;
            if (op == OpCodes.Stloc_1) return slot == 1;
            if (op == OpCodes.Stloc_2) return slot == 2;
            if (op == OpCodes.Stloc_3) return slot == 3;
            return LocalOperand(c) == slot;
        }

        private static int LocalOperand(object c)
        {
            object operand = Operand(c);
            if (operand is byte b) return b;
            if (operand is sbyte sb) return sb;
            if (operand is ushort u) return u;
            if (operand is short s) return s;
            if (operand is int i) return i;
            if (operand is LocalVariableInfo v) return v.LocalIndex;
            return -1;
        }

        private static bool Branches(object c)
        {
            OpCode op = Op(c);
            return op.FlowControl == FlowControl.Branch || op.FlowControl == FlowControl.Cond_Branch;
        }

        private static void ExpectThrow<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException(message);
        }

        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
