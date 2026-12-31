using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    // Zero preserves the actual native primary, or delegates an automatic companion to its host.
    internal enum StarChoice
    {
        Auto, M, K, G, F, A, B, O, RedGiant, BlueGiant, WhiteDwarf, NeutronStar, BlackHole,
        RandomMainSequence, AnyGiant
    }

    internal sealed class HostEdit
    {
        internal int HostId;
        internal int NativeSeed;
        internal PlanetTree Planets;
        internal StarChoice[] Members = Array.Empty<StarChoice>();
        internal int[] Rolls = Array.Empty<int>();

        internal HostEdit Clone()
        {
            var copy = (HostEdit)MemberwiseClone();
            copy.Planets = Planets?.Clone();
            copy.Members = (StarChoice[])Members.Clone();
            copy.Rolls = (int[])Rolls.Clone();
            return copy;
        }

        internal void Resize(int count)
        {
            P2Profile.Require(count >= 1 && count <= MasterDesign.MaxStars, "designer.count", "Choose 1 to 4 stars.");
            Array.Resize(ref Members, count);
            Array.Resize(ref Rolls, count);
        }

        internal static void ApplyChoice(MasterStar target, StarChoice choice)
        {
            target.Spectrum = choice <= StarChoice.O ? (MasterSpectrum)choice : MasterSpectrum.Vanilla;
            target.StellarType = choice switch
            {
                StarChoice.AnyGiant => MasterStellarType.Giant,
                StarChoice.RedGiant => MasterStellarType.RedGiant,
                StarChoice.BlueGiant => MasterStellarType.BlueGiant,
                StarChoice.WhiteDwarf => MasterStellarType.WhiteDwarf,
                StarChoice.NeutronStar => MasterStellarType.NeutronStar,
                StarChoice.BlackHole => MasterStellarType.BlackHole,
                _ => MasterStellarType.Vanilla
            };
        }

        internal bool HasPrimary => Members.Length > 0 && Members[0] != StarChoice.Auto;
        internal bool HasAutomaticCompanion => Members.Length > 1 && Array.IndexOf(Members, StarChoice.Auto, 1, Members.Length - 1) >= 0;

        internal void Validate(int hostCount)
        {
            P2Profile.Require(HostId >= 1 && HostId <= hostCount && NativeSeed != int.MinValue &&
                (Members.Length >= 1 || Planets != null) && Members.Length <= MasterDesign.MaxStars && Rolls.Length == Members.Length,
                "designer.host", "Invalid host or stellar member count.");
            Planets?.Validate(HostId == 1);
            for (int i = 0; i < Members.Length; i++)
                P2Profile.Require(Enum.IsDefined(typeof(StarChoice), Members[i]) && Rolls[i] >= 0 &&
                    (i != 0 || Members[i] <= StarChoice.BlackHole) && (Members[i] != StarChoice.Auto || Rolls[i] == 0), "designer.members",
                    "Invalid star type or reroll counter.");
        }

        internal JsonValue ToJson()
        {
            var members = JsonValue.Array(null);
            for (int i = 0; i < Members.Length; i++)
                members.Items.Add(JsonValue.Object(null).Add("choice", JsonValue.String(Members[i].ToString()))
                    .Add("roll", JsonValue.Number(Rolls[i])));
            var doc = JsonValue.Object(null).Add("host", JsonValue.Number(HostId))
                .Add("nativeSeed", JsonValue.Number(NativeSeed)).Add("members", members);
            if (Planets != null) doc.Add("planets", Planets.ToJson());
            return doc;
        }

        /// <summary>The host edit with every field at its widest admitted value, to bound profile length.</summary>
        internal static HostEdit Widest(int hostId)
        {
            string widest = "";
            foreach (string name in Enum.GetNames(typeof(StarChoice))) if (name.Length > widest.Length) widest = name;
            var choice = (StarChoice)Enum.Parse(typeof(StarChoice), widest);
            var edit = new HostEdit { HostId = hostId, NativeSeed = -int.MaxValue, Planets = PlanetTree.Widest() };
            edit.Resize(MasterDesign.MaxStars);
            for (int i = 0; i < edit.Members.Length; i++)
            {
                edit.Members[i] = choice;
                edit.Rolls[i] = int.MaxValue;
            }
            return edit;
        }

        internal static HostEdit Read(JsonValue data)
        {
            if (data.Has("planets")) PlanetaryLayout.RequireFields(data, "designer.host", "host", "nativeSeed", "members", "planets");
            else PlanetaryLayout.RequireFields(data, "designer.host", "host", "nativeSeed", "members");
            var edit = new HostEdit { HostId = data.Get("host").AsInt(), NativeSeed = data.Get("nativeSeed").AsInt() };
            var items = data.Get("members").AsArray();
            if (data.Has("planets")) edit.Planets = PlanetTree.Read(data.Get("planets"));
            if (items.Count != 0) edit.Resize(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                PlanetaryLayout.RequireFields(items[i], "designer.member", "choice", "roll");
                string name = items[i].Get("choice").AsString();
                if (!Enum.TryParse(name, out StarChoice choice) || choice.ToString() != name)
                    throw new FormatException("Unknown stellar selection.");
                edit.Members[i] = choice;
                edit.Rolls[i] = items[i].Get("roll").AsInt();
            }
            return edit;
        }
    }

    // Only modified hosts are stored. A galaxy seed change must never silently retarget an edit.
    internal sealed class GalaxyEdits
    {
        internal const string Version = "titanworlds-designer-1";
        internal readonly int Seed, StarCount;
        internal readonly SortedDictionary<int, HostEdit> Hosts = new SortedDictionary<int, HostEdit>();

        internal GalaxyEdits(int seed, int count) { Seed = seed; StarCount = count; }

        internal GalaxyEdits Clone()
        {
            var copy = new GalaxyEdits(Seed, StarCount);
            foreach (var pair in Hosts) copy.Hosts.Add(pair.Key, pair.Value.Clone());
            return copy;
        }

        internal HostEdit For(int id) => Hosts.TryGetValue(id, out HostEdit edit) ? edit : null;

        internal HostEdit Stellar(int id) => For(id) is HostEdit edit && edit.Members.Length > 0 ? edit : null;

        internal bool RequiresBirthFlyby => For(1)?.HasPrimary == true;

        internal bool HasMultiple
        {
            get
            {
                foreach (var host in Hosts.Values) if (host.Members.Length > 1) return true;
                return false;
            }
        }

        internal void Validate(int seed, int count, MasterDesign master, P2Profile profile, SystemUpgrades upgrades = null)
        {
            bool extended = upgrades?.Extended == true;
            P2Profile.Require(profile != null &&
                (extended ? profile.UsesSizeMultipliers :
                    master?.UsesGalaxyMultiplicity == true && profile.PlanetaryLayout?.UsesBirthSize == true) &&
                count >= NewGameSettings.MinStarCount && count <= NewGameSettings.MaxStarCount &&
                seed == Seed && count == StarCount && (Hosts.Count > 0 || upgrades?.Vanilla == true) && Hosts.Count <= count, "designer",
                "This design requires its original galaxy seed, system count and compatible layout.");
            foreach (var pair in Hosts)
            {
                P2Profile.Require(pair.Value != null && pair.Key == pair.Value.HostId, "designer.host", "Host ID mismatch.");
                pair.Value.Validate(count);
                if (extended)
                {
                    P2Profile.Require(pair.Key > 1 && upgrades.Hosts.ContainsKey(pair.Key), "upgrades.host",
                        "Only approved outer systems can be edited.");
                    SystemUpgrades.ValidateEdit(pair.Value, master, profile);
                }
            }
        }

        internal JsonValue ToJson()
        {
            var hosts = JsonValue.Array(null);
            foreach (var edit in Hosts.Values) hosts.Items.Add(edit.ToJson());
            return JsonValue.Object(null).Add("version", JsonValue.String(Version)).Add("seed", JsonValue.Number(Seed))
                .Add("starCount", JsonValue.Number(StarCount)).Add("hosts", hosts);
        }

        internal static GalaxyEdits Read(JsonValue data) => Read(data, false);

        internal static GalaxyEdits Read(JsonValue data, bool allowEmpty)
        {
            PlanetaryLayout.RequireFields(data, "designer", "version", "seed", "starCount", "hosts");
            if (data.Get("version").AsString() != Version) throw new FormatException("Unknown designer revision.");
            var result = new GalaxyEdits(data.Get("seed").AsInt(), data.Get("starCount").AsInt());
            var rows = data.Get("hosts").AsArray();
            if ((!allowEmpty && rows.Count < 1) || rows.Count > NewGameSettings.CeilingStarCount) throw new FormatException("Invalid host count.");
            int last = 0;
            foreach (var row in rows)
            {
                HostEdit edit = HostEdit.Read(row);
                edit.Validate(result.StarCount);
                if (edit.HostId <= last) throw new FormatException("Host IDs must be unique and ordered.");
                result.Hosts.Add(last = edit.HostId, edit);
            }
            return result;
        }
    }
}
