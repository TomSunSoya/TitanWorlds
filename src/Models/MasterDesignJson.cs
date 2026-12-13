using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>The common representation of a Master hierarchy in profiles and generation contracts.</summary>
    internal static class MasterDesignJson
    {
        private static readonly string[] DesignFields = { "stars", "orbits" };
        private static readonly string[] CentralDesignFields = { "stars", "orbits", "central" };
        private static readonly string[] GalacticDesignFields = { "stars", "orbits", "central", "galactic", "autoFitOrbits", "wide" };
        private static readonly string[] StarFields = { "id", "massWeight", "spectrum", "layout" };
        private static readonly string[] CentralStarFields = { "id", "massWeight", "spectrum", "layout", "stellarType" };
        private static readonly string[] OrbitFields =
        {
            "id", "leftId", "rightId", "separationAu", "periodSeconds", "inclinationDegrees", "phaseDegrees"
        };
        private static readonly string[] CentralOrbitFields =
        {
            "id", "leftId", "rightId", "separationAu", "periodMultiplier", "inclinationDegrees", "phaseDegrees"
        };

        internal static JsonValue ToJson(MasterDesign design)
        {
            var stars = new List<JsonValue>(design.Stars.Length);
            foreach (MasterStar star in design.Stars)
            {
                JsonValue member = JsonValue.Object(null)
                    .Add("id", JsonValue.Number(star.Id))
                    .Add("massWeight", JsonValue.Number(star.MassWeight))
                    .Add("spectrum", JsonValue.String(star.Spectrum.ToString()))
                    .Add("layout", star.Layout.ToJson());
                if (design.IsCentral)
                    member.Add("stellarType", JsonValue.String(star.StellarType.ToString()));
                stars.Add(member);
            }

            var orbits = new List<JsonValue>(design.Orbits.Length);
            foreach (MasterOrbit orbit in design.Orbits)
            {
                orbits.Add(JsonValue.Object(null)
                    .Add("id", JsonValue.Number(orbit.Id))
                    .Add("leftId", JsonValue.Number(orbit.LeftId))
                    .Add("rightId", JsonValue.Number(orbit.RightId))
                    .Add("separationAu", JsonValue.Number(orbit.SeparationAu))
                    .Add(design.IsCentral ? "periodMultiplier" : "periodSeconds",
                        JsonValue.Number(design.IsCentral ? orbit.PeriodMultiplier : orbit.PeriodSeconds))
                    .Add("inclinationDegrees", JsonValue.Number(orbit.InclinationDegrees))
                    .Add("phaseDegrees", JsonValue.Number(orbit.PhaseDegrees)));
            }
            JsonValue result = JsonValue.Object(null).Add("stars", JsonValue.Array(stars)).Add("orbits", JsonValue.Array(orbits));
            if (design.IsCentral) result.Add("central", JsonValue.Bool(true));
            if (design.UsesGalaxyMultiplicity)
                result.Add("galactic", JsonValue.Bool(true)).Add("autoFitOrbits", JsonValue.Bool(design.AutoFitCentralOrbits));
            // Omitted when off, so designs without the option keep their JSON and hashes.
            if (design.UsesWideSystems) result.Add("wide", JsonValue.Bool(true));
            return result;
        }

        internal static MasterDesign FromJson(JsonValue doc) => FromJson(doc, false);

        internal static MasterDesign FromJson(JsonValue doc, bool central, bool galactic = false, bool variedSurface = false)
        {
            if (galactic)
            {
                RequireFields(doc, GalacticDesignFields, "master");
                if (!doc.Get("galactic").AsBool()) throw new FormatException("master.galactic must mark the galaxy-wide rules.");
                central = doc.Has("central");
            }
            else RequireFields(doc, central ? CentralDesignFields : DesignFields, "master");
            if (central && !doc.Get("central").AsBool())
                throw new FormatException("master.central must mark a central system.");
            return new MasterDesign
            {
                Stars = ReadArray(doc.Get("stars"), central ? 2 : 1, 4, "master.stars", (value, path) => ReadStar(value, path, central)),
                Orbits = ReadArray(doc.Get("orbits"), 0, 3, "master.orbits", (value, path) => ReadOrbit(value, path, central)),
                IsCentral = central,
                UsesGalaxyMultiplicity = galactic,
                AutoFitCentralOrbits = galactic && doc.Get("autoFitOrbits").AsBool(),
                UsesWideSystems = galactic && doc.Has("wide") && ReadWide(doc),
                UsesVariedSurface = variedSurface
            };
        }

        private static bool ReadWide(JsonValue doc)
        {
            if (!doc.Get("wide").AsBool()) throw new FormatException("master.wide is present only to turn wide systems on.");
            return true;
        }

        private static MasterStar ReadStar(JsonValue data, string path, bool central)
        {
            RequireFields(data, central ? CentralStarFields : StarFields, path);
            string spectrum = data.Get("spectrum").AsString();
            if (!Enum.TryParse(spectrum, out MasterSpectrum parsedSpectrum) || !Enum.IsDefined(typeof(MasterSpectrum), parsedSpectrum) ||
                parsedSpectrum.ToString() != spectrum)
                throw new FormatException(path + ".spectrum must name a supported stellar spectrum.");
            MasterStellarType stellar = MasterStellarType.Vanilla;
            if (central)
            {
                string type = data.Get("stellarType").AsString();
                if (!Enum.TryParse(type, out stellar) || !Enum.IsDefined(typeof(MasterStellarType), stellar) ||
                    stellar.ToString() != type)
                    throw new FormatException(path + ".stellarType must name a supported stellar type.");
            }
            JsonValue layout = data.Get("layout");
            P2Profile profile;
            try { profile = P2Profile.FromJson(layout); }
            catch (TitanWorldsGenerationException error) when (error.Reason == "unknown profile field.")
            {
                // Preserve the public user-profile reader's format-error boundary.
                // Numeric/layout validation still reports its original model path.
                throw new FormatException(path + ".layout contains an unknown field.", error);
            }

            return new MasterStar
            {
                Id = data.Get("id").AsInt(),
                MassWeight = data.Get("massWeight").AsDouble(),
                Spectrum = parsedSpectrum,
                StellarType = stellar,
                Layout = profile
            };
        }

        private static MasterOrbit ReadOrbit(JsonValue data, string path, bool central)
        {
            RequireFields(data, central ? CentralOrbitFields : OrbitFields, path);
            return new MasterOrbit
            {
                Id = data.Get("id").AsInt(),
                LeftId = data.Get("leftId").AsInt(),
                RightId = data.Get("rightId").AsInt(),
                SeparationAu = data.Get("separationAu").AsDouble(),
                PeriodSeconds = central ? 0 : data.Get("periodSeconds").AsDouble(),
                PeriodMultiplier = central ? data.Get("periodMultiplier").AsDouble() : 1,
                InclinationDegrees = data.Get("inclinationDegrees").AsDouble(),
                PhaseDegrees = data.Get("phaseDegrees").AsDouble()
            };
        }

        private static T[] ReadArray<T>(JsonValue value, int minimum, int maximum, string path,
            Func<JsonValue, string, T> read)
        {
            List<JsonValue> items = value.AsArray();
            if (items.Count < minimum || items.Count > maximum)
                throw new FormatException(path + " count must be between " + minimum + " and " + maximum + ".");
            var result = new T[items.Count];
            for (int i = 0; i < result.Length; i++) result[i] = read(items[i], path + "[" + i + "]");
            return result;
        }

        private static void RequireFields(JsonValue value, string[] names, string path)
        {
            if (value.Type != JsonValue.Kind.Object) throw new FormatException(path + " must be a JSON object.");
            foreach (var member in value.Members)
                if (Array.IndexOf(names, member.Key) < 0) throw new FormatException(path + " contains an unknown field.");
        }
    }
}
