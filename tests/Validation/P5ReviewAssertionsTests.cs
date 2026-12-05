using System;
using System.IO;
using TitanWorlds.Diagnostics;

namespace TitanWorlds.ValidationTests
{
    internal static class P5ReviewAssertionsTests
    {
        internal static void Register(Action<string, Action> run, string archive)
        {
            run("P5 clock accepts exact import and bounded readiness", () => P5ReviewAssertions.RequireClock(7174, 7174, 7175));
            run("P5 clock rejects a wrong import tick", () => RequireRejected(() => P5ReviewAssertions.RequireClock(7174, 7173, 7175)));
            run("P5 clock rejects missing and invalid ticks", () =>
            {
                RequireRejected(() => P5ReviewAssertions.RequireClock(
                    JsonValue.Parse("{}").Get("saveTick").AsLong(), 7174, 7175));
                RequireRejected(() => P5ReviewAssertions.RequireClock(0, 7174, 7175));
                RequireRejected(() => P5ReviewAssertions.RequireClock(7174, 0, 7175));
                RequireRejected(() => P5ReviewAssertions.RequireClock(-1, 7174, 7175));
            });
            run("P5 clock rejects excessive positive and any negative ready skew", () =>
            {
                RequireRejected(() => P5ReviewAssertions.RequireClock(7174, 7174, 7177));
                RequireRejected(() => P5ReviewAssertions.RequireClock(7174, 7174, 7173));
            });
            run("P5 tooltip requires two localized labels through Unity rich text", () =>
            {
                Require(English("<color=\"#FFFFFFB0\">Rogue system</color>\r\n<b>Stationary virtual anchor</b>"));
                Require(P5ReviewAssertions.IsAnchorTooltip("<b>流浪系统</b>\n静止虚拟锚点",
                    "流浪系统", "静止虚拟锚点", "Gamma Vulpeculae"));
            });
            run("P5 tooltip rejects blank, unrelated, partial and leaked stellar text", () =>
            {
                foreach (string value in new[] { null, "", " \r\n ", "Ordinary text", "Rogue system",
                    "Stationary virtual anchor", "Rogue system\nStationary virtual anchor\nGamma <i>Vulpeculae</i>" })
                    Require(!English(value));
            });
            if (archive == null) return;
            run("P5 historical ready tick replays only fields the old probe observed", () =>
            {
                var saved = Read(archive, "tw046-anchor-new-04", "anchor-checkpoint.json");
                var loaded = Read(archive, "tw046-anchor-load-02", "result.json");
                Require(saved.Get("mainSha256").AsString() == loaded.Get("saveSha256").AsString());
                Require(saved.Get("saveTick").AsLong() == 7174 && loaded.Get("loadStartTick").AsLong() == 7175);
                Require(loaded.Get("loadTick").AsLong() == 0 && !loaded.Get("loadTickRestored").AsBool());
                P5ReviewAssertions.RequireReady(saved.Get("saveTick").AsLong(), loaded.Get("loadStartTick").AsLong());
            });
            foreach (string tag in new[] { "tw046-anchor-new-04", "tw046-anchor-load-02" })
                run("P5 historical tooltip " + tag, () =>
                {
                    Require(Read(archive, tag, "result.json").Get("languageLcid").AsInt() == 1033);
                    bool found = false;
                    foreach (string line in File.ReadLines(Path.Combine(archive, tag, "anchor-evidence.jsonl")))
                    {
                        var row = JsonValue.Parse(line);
                        if (row.Get("event").AsString() != "starmapAnchor") continue;
                        Require(!found && row.Get("host").AsInt() == 1 && English(row.Get("cursorTooltip").AsString()));
                        found = true;
                    }
                    Require(found);
                });
        }

        static JsonValue Read(string archive, string run, string name) =>
            JsonValue.Parse(File.ReadAllText(Path.Combine(archive, run, name)));

        static bool English(string value) => P5ReviewAssertions.IsAnchorTooltip(value,
            "Rogue system", "Stationary virtual anchor", "Gamma Vulpeculae");

        static void RequireRejected(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is InvalidOperationException || error is FormatException) { return; }
            throw new Exception("Invalid P5 clock passed.");
        }

        static void Require(bool condition)
        {
            if (!condition) throw new Exception("P5 review fixture did not match its expected observation.");
        }
    }
}
