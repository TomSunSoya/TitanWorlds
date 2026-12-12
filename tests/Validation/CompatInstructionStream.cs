using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace TitanWorlds.ValidationTests
{
    internal static partial class CompatInstructionStream
    {
        private static readonly ConditionalWeakTable<IList, ILGenerator> Generators = new ConditionalWeakTable<IList, ILGenerator>();

        internal static ILGenerator Generator(IList code) =>
            Generators.TryGetValue(code, out var generator) ? generator : throw new InvalidOperationException("Untracked CIL stream.");

        internal static void Track(IList before, IList after) => Generators.Add(after, Generator(before));

        internal static IList Labels(object instruction) =>
            (IList)instruction.GetType().GetField("labels").GetValue(instruction);

        internal static void MoveLabels(object source, object destination)
        {
            IList from = Labels(source);
            foreach (object label in from) Labels(destination).Add(label);
            from.Clear();
        }

#if !RELEASE_COMPAT_HOST
        internal static IList Read(MethodBase method, Action<int, object> atOffset = null)
        {
            // The project reader decodes numeric branch offsets. Give the fixtures real
            // Label objects and attach them to their original instructions before edits.
            IList code = P5DysonUiTests.OriginalInstructions(method);
            var generator = new DynamicMethod("CompatibilityLabels", typeof(void), Type.EmptyTypes).GetILGenerator();
            Generators.Add(code, generator);
            var offsets = new Dictionary<int, object>();
            int offset = 0;
            foreach (object instruction in code)
            {
                offsets.Add(offset, instruction);
                atOffset?.Invoke(offset, instruction);
                OpCode op = Opcode(instruction);
                offset += op.Size + OperandSize(op.OperandType, Operand(instruction));
            }
            if (offset != method.GetMethodBody().GetILAsByteArray().Length)
                throw new InvalidProgramException("Decoded CIL length differs from " + method);

            var labels = new Dictionary<int, Label>();
            Label At(int target)
            {
                if (!offsets.TryGetValue(target, out var instruction))
                    throw new InvalidProgramException("Branch does not land on an instruction: " + method + " IL_" + target.ToString("X4"));
                if (!labels.TryGetValue(target, out var label))
                {
                    labels.Add(target, label = generator.DefineLabel());
                    Labels(instruction).Add(label);
                }
                return label;
            }
            foreach (object instruction in code)
            {
                var field = instruction.GetType().GetField("operand");
                switch (Opcode(instruction).OperandType)
                {
                    case OperandType.InlineBrTarget:
                    case OperandType.ShortInlineBrTarget:
                        field.SetValue(instruction, At((int)field.GetValue(instruction)));
                        break;
                    case OperandType.InlineSwitch:
                        field.SetValue(instruction, ((int[])field.GetValue(instruction)).Select(At).ToArray());
                        break;
                }
            }
            VerifyTargets(code);
            return code;
        }

        private static int OperandSize(OperandType kind, object operand)
        {
            switch (kind)
            {
                case OperandType.InlineNone: return 0;
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                case OperandType.ShortInlineBrTarget: return 1;
                case OperandType.InlineVar: return 2;
                case OperandType.InlineI8:
                case OperandType.InlineR: return 8;
                case OperandType.InlineSwitch: return 4 + 4 * ((int[])operand).Length;
                default: return 4;
            }
        }
#endif

        private static OpCode Opcode(object instruction) => (OpCode)instruction.GetType().GetField("opcode").GetValue(instruction);
        private static object Operand(object instruction) => instruction.GetType().GetField("operand").GetValue(instruction);

        internal static void VerifyTargets(IList code)
        {
            var marked = new HashSet<Label>();
            foreach (object instruction in code)
                foreach (Label label in Labels(instruction))
                    if (!marked.Add(label)) throw new InvalidProgramException("Duplicate CIL label.");
            foreach (object instruction in code)
            {
                object operand = Operand(instruction);
                switch (Opcode(instruction).OperandType)
                {
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.InlineBrTarget:
                        if (!(operand is Label label) || !marked.Contains(label))
                            throw new InvalidProgramException("Branch target was lost: " + instruction);
                        break;
                    case OperandType.InlineSwitch:
                        if (!(operand is Label[] targets) || targets.Any(target => !marked.Contains(target)))
                            throw new InvalidProgramException("Switch target was lost: " + instruction);
                        break;
                }
            }
        }

#if !RELEASE_COMPAT_HOST
        internal static bool ApplyExternal(IList code, string typeName, string methodName) => false;

        internal static void RegisterReleaseCheck(Action<string, Action> run)
        {
            const string pluginDirectory = "TITANWORLDS_COMPAT_PLUGINS";
            string root = Environment.GetEnvironmentVariable(pluginDirectory);
            if (string.IsNullOrWhiteSpace(root))
            {
                Console.WriteLine("SKIP external CheatEnabler/UXAssist DLL composition (set " + pluginDirectory + " to an isolated BepInEx/plugins directory).");
                return;
            }
            run("release DLL transpilers compose on shipped game CIL with valid branch targets",
                () => RunReleaseHost(Path.GetFullPath(root)));
        }

        internal static void RunReleaseHost(string pluginDirectory = null)
        {
            // The distributed HarmonyX and MonoMod require the desktop CLR or Mono.
            string host = Path.Combine(AppContext.BaseDirectory, "ReleaseCompat", "TitanWorlds.ValidationTests.exe");
            if (!File.Exists(host))
                throw new FileNotFoundException("Build the validation project with a game copy containing Managed and BepInEx/core.", host);
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? host : "mono")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (!OperatingSystem.IsWindows()) start.ArgumentList.Add(host);
            start.ArgumentList.Add((string)AppContext.GetData("TitanWorlds.Validation.ManagedDirectory"));
            start.ArgumentList.Add((string)AppContext.GetData("TitanWorlds.Validation.BepInExCore"));
            start.ArgumentList.Add(typeof(TitanWorlds.GameIntegration.EjectorObstructionPatch).Assembly.Location);
            if (pluginDirectory != null) start.ArgumentList.Add(pluginDirectory);
            using var process = Process.Start(start);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Console.Write(stdout.GetAwaiter().GetResult());
            Console.Error.Write(stderr.GetAwaiter().GetResult());
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Release compatibility host exited with code " + process.ExitCode + ".");
        }
#endif
    }
}
