using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using TitanWorlds.Compatibility;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class FactoryUploads
    {
        // Compare the actual payload. Slot recycling, UI and other plugins may
        // change a value without changing the cursor or advancing the simulation.
        internal sealed class Mirror
        {
            private byte[] last;
            private int validBytes = -1;
            internal ComputeBuffer Buffer;

            // Mono's managed byte comparison is costly on a 25 MiB map.
            // Compare every byte, including changes made outside Add/Remove.
            private static bool native = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

            [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int memcmp(IntPtr left, IntPtr right, UIntPtr bytes);

            internal bool Matches(MiniBlock[] pool, int count)
            {
                var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<MiniBlock>(pool, 0, count));
                if (bytes.Length != validBytes) return false;
                if (native)
                {
                    var a = default(GCHandle);
                    var b = default(GCHandle);
                    try
                    {
                        a = GCHandle.Alloc(pool, GCHandleType.Pinned);
                        b = GCHandle.Alloc(last, GCHandleType.Pinned);
                        return memcmp(a.AddrOfPinnedObject(), b.AddrOfPinnedObject(), (UIntPtr)bytes.Length) == 0;
                    }
                    catch (DllNotFoundException) { native = false; }
                    catch (EntryPointNotFoundException) { native = false; }
                    finally
                    {
                        if (a.IsAllocated) a.Free();
                        if (b.IsAllocated) b.Free();
                    }
                }
                return bytes.SequenceEqual(last.AsSpan(0, validBytes));
            }

            internal void Invalidate() => validBytes = -1;

            internal void Remember(MiniBlock[] pool, int count)
            {
                var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<MiniBlock>(pool, 0, count));
                // Building one more entity changes cursor, not pool capacity.
                if (last == null || last.Length < bytes.Length)
                    last = new byte[MemoryMarshal.AsBytes(new ReadOnlySpan<MiniBlock>(pool)).Length];
                bytes.CopyTo(last);
                validBytes = bytes.Length;
            }
        }

        // A remote factory retains its cleared block container. The display
        // model, unlike the GPU buffer, goes away when leaving the planet.
        private static readonly ConditionalWeakTable<FactoryModel, Mirror> Mirrors =
            new ConditionalWeakTable<FactoryModel, Mirror>();

        internal static void InstallMinimapUpload(Harmony harmony, RewriteAudit audit)
        {
            PatchHelpers.Transpiler(harmony, typeof(MiniBlockContainer), "Draw", typeof(FactoryUploads), nameof(Map));
        }

        private static IEnumerable<CodeInstruction> Map(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var upload = PatchHelpers.DeclaredMethod(typeof(ComputeBuffer), "SetData",
                typeof(Array), typeof(int), typeof(int), typeof(int));
            int i = code.FindIndex(c => c.Calls(upload));
            int calls = code.Count(c => c.Calls(upload));
            bool shape = i >= 8 && calls == 1 &&
                code[i - 5].LoadsField(AccessTools.Field(typeof(MiniBlockContainer), "blockPool")) &&
                code[i - 4].opcode == OpCodes.Ldc_I4_0 && code[i - 3].opcode == OpCodes.Ldc_I4_0 &&
                code[i - 1].LoadsField(AccessTools.Field(typeof(MiniBlockContainer), "cursor"));
            if (!shape)
                throw new InvalidOperationException("Unexpected MiniBlockContainer.Draw SetData shape (calls=" +
                    calls + ", index=" + i + ").");
            code[i].opcode = OpCodes.Call;
            code[i].operand = PatchHelpers.DeclaredMethod(typeof(FactoryUploads), nameof(UploadMap));
            RewriteAudit.Match(1);
            RewriteAudit.Rewrite(1);
            return code;
        }

        private static void UploadMap(ComputeBuffer buffer, MiniBlock[] pool, int start, int offset, int count)
        {
            var p = GameMain.localPlanet;
            var model = p?.factoryModel;
            var blocks = p?.factory?.blockContainer;
            if (model != null && count >= 8192 && start == 0 && offset == 0 &&
                p.factoryLoaded && GameMain.isRunning && !GameMain.isLoading &&
                WorldFeatureState.IsActive(FeatureId.MinimapUpload, p) &&
                blocks != null && blocks.blockPool == pool && blocks.computeBuffer == buffer)
                Upload(Mirrors.GetOrCreateValue(model), buffer, pool, count);
            else
            {
                if (model != null) Mirrors.Remove(model);
                buffer.SetData(pool, start, offset, count);
            }
        }

        private static void Upload(Mirror mirror, ComputeBuffer buffer, MiniBlock[] pool, int count)
        {
            if (ReferenceEquals(mirror.Buffer, buffer) && mirror.Matches(pool, count))
            {
                WorldFeatureState.MarkTriggered(FeatureId.MinimapUpload, "unchanged minimap payload reused previous GPU upload");
                return;
            }
            mirror.Invalidate();
            buffer.SetData(pool, 0, 0, count);
            mirror.Buffer = buffer;
            mirror.Remember(pool, count);
        }
    }
}
