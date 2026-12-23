// Test harness only. Never copy to a player's profile or the mod package.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static class NullAudio
{
    public static IEnumerable<string> TargetDLLs => new[] { "Assembly-CSharp.dll" };

    public static void Patch(AssemblyDefinition assembly)
    {
        var dir = Environment.GetEnvironmentVariable("TW_GUARDED_RUN");
        var root = Environment.GetEnvironmentVariable("TW_DEEP_ROOT");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(dir) ||
            !Path.GetFullPath(dir).StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\29659\\",
                StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(dir, "probe-config.ini"))) return;
        var game = assembly.MainModule;
        if (game.Mvid != new Guid("a3d02def-bb21-4a0a-8d49-f164919b9105")) return;
        var method = game.GetType("PlanetAudio").Methods.Single(m =>
            m.FullName == "System.Void PlanetAudio::SetEntityAudioRuntimeParams(UnityEngine.AudioSource,AudioData,System.Single,System.Single,AnimData[])");
        if (!method.HasThis || method.Body.Instructions.Count != 1509)
            throw new InvalidDataException("Unexpected audio method");
        // Keep the entire update, including the native near-audio simulation.
        // FMOD may return no source on an endpoint-free machine. Do not pass
        // that null through to a native property setter or suppress exceptions.
        var il = method.Body.GetILProcessor();
        var original = method.Body.Instructions[0];
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(original, il.Create(OpCodes.Brtrue, original));
        il.InsertBefore(original, il.Create(OpCodes.Ret));
        File.WriteAllText(Path.Combine(dir, "audio-fixture.txt"), game.Mvid + " null-source-only");
    }
}
