using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;

namespace TitanWorlds.Models
{
    // Only an explicit copy operation creates this extension. v9 and v10 keep
    // their original hashes, including unmarked Dyson and vein algorithms.
    internal sealed class SystemUpgrades
    {
        internal const int Schema = 11;
        internal const string Revision = "titanworlds-system-upgrade-1";
        internal readonly SortedDictionary<int, Rule> Hosts = new SortedDictionary<int, Rule>();

        internal readonly struct Rule
        {
            internal readonly bool DesignerClearance;
            internal readonly bool PreserveHives;

            internal Rule(bool designerClearance, bool preserveHives)
            {
                DesignerClearance = designerClearance;
                PreserveHives = preserveHives;
            }
        }

        internal void Validate(P2Contract world)
        {
            P2Contract.Require(world.Master?.UsesGalaxyMultiplicity == true && !world.UsesWideSystems &&
                world.Profile?.PlanetaryLayout?.UsesBirthSize == true && world.Edits != null &&
                Hosts.Count > 0 && Hosts.Count < world.Stars.Length, "upgrades", "Unsupported migration layout.");
            foreach (var pair in Hosts)
            {
                int id = pair.Key;
                P2Contract.Require(id > 1 && id <= world.Stars.Length && world.Edits.For(id) != null,
                    "upgrades.host", "Every upgraded host must be a designed outer system.");
                P2Contract.Require(!pair.Value.PreserveHives || world.UsesCombatLayout, "upgrades.hives",
                    "Only combat worlds can retain occupied orbits.");
            }
        }

        internal JsonValue ToJson()
        {
            var hosts = JsonValue.Array(null);
            foreach (var entry in Hosts)
            {
                hosts.Items.Add(JsonValue.Object(null).Add("host", JsonValue.Number(entry.Key))
                    .Add("clearance", JsonValue.String(entry.Value.DesignerClearance ? "designer" : "legacy"))
                    .Add("hives", JsonValue.String(entry.Value.PreserveHives ? "preserved" : "generated")));
            }
            return JsonValue.Object(null).Add("revision", JsonValue.String(Revision)).Add("hosts", hosts);
        }

        internal static SystemUpgrades Read(JsonValue doc)
        {
            PlanetaryLayout.RequireFields(doc, "upgrades", "revision", "hosts");
            var hosts = doc.Get("hosts").AsArray();
            if (doc.Get("revision").AsString() != Revision || hosts.Count < 1 || hosts.Count >= NewGameSettings.MaxStarCount)
                throw new FormatException("Unsupported migration revision or invalid host count.");
            var result = new SystemUpgrades();
            int previous = 1;
            foreach (JsonValue item in hosts)
            {
                PlanetaryLayout.RequireFields(item, "upgrades.host", "host", "clearance", "hives");
                int id = item.Get("host").AsInt();
                string clearance = item.Get("clearance").AsString(), hives = item.Get("hives").AsString();
                if (id <= previous || id > NewGameSettings.MaxStarCount ||
                    (clearance != "legacy" && clearance != "designer") || (hives != "preserved" && hives != "generated"))
                    throw new FormatException("Invalid or unordered migration rule.");
                result.Hosts.Add(id, new Rule(clearance == "designer", hives == "preserved"));
                previous = id;
            }
            return result;
        }
    }
}
