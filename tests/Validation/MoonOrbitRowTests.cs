using System;
using System.Linq;
using System.Reflection;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class MoonOrbitRowTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("moon orbit row reserves measured localized heading and AU widths", P5DysonUiTests.WithReferences(Bounds));
            run("moon orbit labels retain generated body indices and literal player names", P5DysonUiTests.WithReferences(Names));
            run("planet detail selection and rename paths own different native text fields", P5DysonUiTests.WithReferences(NativeFields));
        }

        private static void Bounds()
        {
            foreach (var (row, heading, au) in new[] { (230f, 55.6f, 53.3f),
                (300f, 90.25f, 68.9f), (125f, 72f, 67f), (65f, 45f, 78f), (0f, 0f, 0f) })
            {
                float width = MoonOrbitRow.AvailableWidth(row, heading, au, out float left, out float right);
                Check(left >= 0f && right >= 0f && width >= 0f && left + width + right == row,
                    "the annotation rectangle remains inside the row, including when it collapses");
                if (width > 0f)
                    Check(left > heading && right > au, "both adjacent glyph runs have clearance");
                else Check(row <= heading + au + 12f, "enough space should show a parent annotation");
            }
        }

        private static void Names()
        {
            Check(MoonOrbitRow.CompactName("后发座 74 - 2号星", "", "后发座 74 - ") == "2号星", "Chinese native parent number");
            Check(MoonOrbitRow.CompactName("Alpha - VIII", "", "Alpha - ") == "VIII", "native Roman designation");
            Check(MoonOrbitRow.CompactName("Alpha - 27", null, "Alpha - ") == "27", "high native body index");
            string renamed = "Alpha - {0} <i>月🌙</i>" + new string('界', 40);
            Check(MoonOrbitRow.CompactName(renamed, renamed, "Alpha - ") == renamed, "literal custom name keeps its whole prefix");
            Check(MoonOrbitRow.CompactName("Other", "", "Alpha - ") == "Other" &&
                MoonOrbitRow.CompactName("Alpha - ", "", "Alpha - ") == "Alpha - " &&
                MoonOrbitRow.CompactName("Other", "", null) == "Other", "unknown and empty suffixes are retained");
        }

        private static void NativeFields()
        {
            Type detail = typeof(UIPlanetDetail);
            const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
            var data = Operands(detail.GetMethod("OnPlanetDataSet", methods));
            var rename = Operands(detail.GetMethod("OnAstroNameChange", methods));
            Check(data.Contains(detail.GetField("orbitRadiusValueText")) && data.Contains(detail.GetField("orbitRadiusValueTextEx")) &&
                data.Contains(" AU") && data.Contains("环绕恒星"), "native selection writes the numeric AU and the ordinary-star annotation");
            Check(rename.Contains(detail.GetField("nameInput")) && rename.Contains(typeof(PlanetData).GetProperty("astroId").GetMethod) &&
                !rename.Contains(detail.GetField("orbitRadiusValueText")) && !rename.Contains(detail.GetField("orbitRadiusValueTextEx")),
                "native rename refreshes the selected body's name input and leaves the orbit row alone");
            Check(Operands(detail.GetProperty("planet").SetMethod).Contains(detail.GetMethod("OnPlanetDataSet", methods)),
                "selection reuse invokes the native binding and its postfix");
        }

        private static object[] Operands(MethodInfo method) => P5DysonUiTests.OriginalInstructions(method).Cast<object>()
            .Select(instruction => instruction.GetType().GetField("operand").GetValue(instruction)).ToArray();

        private static void Check(bool passed, string reason)
        {
            if (!passed) throw new InvalidOperationException(reason);
        }
    }
}
