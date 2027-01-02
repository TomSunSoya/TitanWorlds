using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;

namespace TitanWorlds.Models
{
    // Only an explicit copy operation creates this extension. v11 remains
    // byte-compatible. v12 retains the source's screening for all hosts.
    internal sealed class SystemUpgrades
    {
        internal const int Schema = 11;
        internal const int ExtendedSchema = 12;
        internal const int VanillaSchema = 13;
        private const string VanillaRevision = "titanworlds-vanilla-overlay-1";
        internal const string Revision = "titanworlds-system-upgrade-1";
        private const string ExtendedRevision = "titanworlds-system-upgrade-2";
        internal readonly bool Extended;
        internal readonly bool Vanilla;
        internal int SchemaVersion => Vanilla ? VanillaSchema : Extended ? ExtendedSchema : Schema;
        internal readonly SortedDictionary<int, Rule> Hosts = new SortedDictionary<int, Rule>();

        private SystemUpgrades(bool extended, bool vanilla = false) { Extended = extended; Vanilla = vanilla; }

        internal static SystemUpgrades VanillaOverlay() => new SystemUpgrades(true, true);

        private static bool NeedsExtension(P2Contract world) => !world.HasGalacticMultiplicity ||
            world.Profile.PlanetaryLayout?.UsesBirthSize != true ||
            world.UsesAstrophysicalRules && !world.UsesUndampedVeinScreening;

        internal SystemUpgrades Clone()
        {
            var copy = new SystemUpgrades(Extended, Vanilla);
            foreach (var pair in Hosts) copy.Hosts.Add(pair.Key, pair.Value);
            return copy;
        }

        internal static SystemUpgrades ForSource(P2Contract world) => world.Upgrades == null
            ? new SystemUpgrades(NeedsExtension(world)) : world.Upgrades.Clone();

        internal static bool Supports(P2Contract world)
        {
            if (world?.Input == null || !world.HasCustomMarker || !world.UsesSizeMultipliers ||
                world.Profile?.GeneratorVersionStamp != world.GeneratorVersion ||
                world.UsesNaturalLayout != (world.Profile.PlanetaryLayout != null) ||
                world.UsesWideSystems || world.HasMovingHierarchy || world.Suns != null ||
                world.Input.IsPeaceMode == world.UsesCombatLayout) return false;
            if (world.Master == null)
                return (world.NaturalBirthProfile != null) == world.UsesNaturalLayout &&
                    world.Galactic == null && world.Central == null;
            if (world.NaturalBirthProfile != null) return false;
            if (world.HasGalacticMultiplicity) return world.Galactic != null && world.Central == null;
            return !world.UsesNaturalLayout && world.Galactic == null &&
                world.HasCentralMultiStar == (world.Central != null);
        }

        internal static void ValidateEdit(HostEdit edit, MasterDesign master, P2Profile profile)
        {
            var layout = profile.PlanetaryLayout;
            P2Contract.Require(master?.UsesGalaxyMultiplicity == true && layout != null || edit.Members.Length == 0, "upgrades.stars",
                "A single-star save must retain its native stars.");
            if (layout == null)
            {
                // A fixed-count generator keeps its own ordering and seed streams.
                // The edit is an attribute overlay, never a new planetary layout.
                P2Contract.Require(edit.HostId > 1 && edit.Planets != null, "upgrades.host", "Missing fixed planetary layout.");
                var original = LayoutPlanner.PlanStar(edit.HostId - 1, edit.NativeSeed, profile);
                var nodes = edit.Planets.EmissionOrder(false);
                P2Contract.Require(nodes.Count == original.Length, "upgrades.fixed", "Fixed body count changed.");
                for (int i = 0; i < nodes.Count; i++)
                {
                    var a = original[i];
                    var b = nodes[i];
                    P2Contract.Require(b.Key == i + 1 && b.Parent == (a.IsMoon ? a.ParentIndex + 1 : 0) &&
                        b.Giant == a.Gas && b.Steps == (a.Gas ? profile.GiantSizeSteps : a.TerrestrialRadius / 100) &&
                        b.ThemeId == 0 && !b.GroupLocked && !b.Fixed && b.Roll == 0, "upgrades.fixed",
                        "Fixed layouts allow mineral and rotation edits only.");
                }
            }
            else if (!layout.RandomizeAllSizes && edit.Planets != null)
                foreach (var node in edit.Planets.Nodes)
                    P2Contract.Require(node.Parent == 0 || node.Steps == SizeChoices.MinimumHalfSteps,
                        "upgrades.moons", "Layout 1 keeps all moons at 1x.");
        }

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
            P2Contract.Require(Supports(world) && world.Edits != null &&
                (Vanilla || Hosts.Count > 0) && Hosts.Count < world.Stars.Length, "upgrades", "Unsupported migration layout.");
            if (Vanilla)
                P2Contract.Require(world.HasGalacticMultiplicity && world.Master.Stars.Length == 1 &&
                    world.Profile.PlanetaryLayout?.UsesBirthSize == true && !world.UsesAstrophysicalRules &&
                    !world.UsesDesignerDysonLimits && world.Edits.Hosts.Count == Hosts.Count &&
                    world.Stars.Length == world.Input.RequestedStarCount && world.Stars.Length <= 80,
                    "upgrades.vanilla", "Invalid native galaxy overlay.");
            else if (Extended)
                P2Contract.Require(NeedsExtension(world) && !world.UsesDesignerDysonLimits &&
                    world.Edits.Hosts.Count == Hosts.Count, "upgrades", "The upgraded layout has unrelated edits.");
            else
                P2Contract.Require(world.HasGalacticMultiplicity && world.Profile.PlanetaryLayout?.UsesBirthSize == true,
                    "upgrades", "The original upgrade format requires Master layout 4.");
            foreach (var pair in Hosts)
            {
                int id = pair.Key;
                P2Contract.Require(id > 1 && id <= world.Stars.Length && world.Edits.For(id) != null,
                    "upgrades.host", "Every upgraded host must be a designed outer system.");
                if (Vanilla)
                    P2Contract.Require(pair.Value.DesignerClearance && !pair.Value.PreserveHives, "upgrades.vanilla",
                        "Only a fully editable native host may be replaced.");
                if (Extended)
                    P2Contract.Require(world.Edits.For(id).Planets != null, "upgrades.host", "Missing planetary layout.");
                P2Contract.Require(world.UsesNaturalLayout || !pair.Value.DesignerClearance,
                    "upgrades.fixed", "Fixed layouts must retain native Dyson intervals.");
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
            return JsonValue.Object(null).Add("revision", JsonValue.String(Vanilla ? VanillaRevision : Extended ? ExtendedRevision : Revision)).Add("hosts", hosts);
        }

        internal static SystemUpgrades Read(JsonValue doc)
        {
            PlanetaryLayout.RequireFields(doc, "upgrades", "revision", "hosts");
            var hosts = doc.Get("hosts").AsArray();
            string version = doc.Get("revision").AsString();
            if ((version != Revision && version != ExtendedRevision && version != VanillaRevision) ||
                (hosts.Count == 0 && version != VanillaRevision) || hosts.Count >= NewGameSettings.MaxStarCount)
                throw new FormatException("Unsupported migration revision or invalid host count.");
            var result = new SystemUpgrades(version != Revision, version == VanillaRevision);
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
