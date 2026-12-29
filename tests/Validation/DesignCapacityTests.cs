using System;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using Sync = TitanWorlds.Persistence.HostWorldSync;

namespace TitanWorlds.ValidationTests
{
    /// <summary>Designer profile size scales with hosts, and the capacity check precedes design data.</summary>
    internal static class DesignCapacityTests
    {
        private const int Ceiling = NewGameSettings.CeilingStarCount;

        public static void Register(Action<string, Action> run)
        {
            run("widest host built by hand stays within MaximumHostLength", WidestHost);
            run("999 widest non-birth hosts round-trip at the ceiling capacity", () => StarCapacityTests.With(2048, WidestCeiling));
            run("128 dense hosts round-trip at a raised capacity", () => StarCapacityTests.With(1024, Dense128));
            run("999 dense hosts round-trip at the ceiling capacity", () => StarCapacityTests.With(2048, DenseCeiling));
            run("single-player start notes a 128-host design", () => StarCapacityTests.With(1024, StartNote));
            run("designer document over DesignLengthFor(starCount) is too large", OverLength);
            run("non-designer document over 16 KiB is too large", NonDesignerLength);
            run("escaped designer key over 16 KiB parses", EscapedKey);
            run("long non-designer profile naming designer as a value is too large", ValueOnly);
            run("long profile with designer only as a nested key is too large", NestedKeyOnly);
            run("ParseShallow keeps root members and skips the rest", Shallow);
            run("profile root fields are bounded in local and lobby reads before parsing excess data", ProfileRootFields);
            run("lower-capacity lobby client gets the capacity message for a big design", LobbyBelow);
            run("designed world above the capacity is refused with the capacity message", CapacityBeforeDesign);
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static NewGameSettings Dense(int count)
        {
            NewGameSettings s = DesignerTests.Draft(4);
            s.StarCount = count;
            s.Edits = new GalaxyEdits(s.Seed, count);
            for (int id = 1; id <= count; id++)
            {
                PlanetTree tree = DesignerTests.Home();
                while (tree.Children(0).Count < PlanetaryLayout.MaximumPrimaries) tree.Add(0, false, 10);
                foreach (DesignBody primary in tree.Children(0).FindAll(n => !n.Giant && n.Steps == 10))
                    for (int i = 0; i < PlanetaryLayout.MaximumMoonsPerParent && tree.Nodes.Count < PlanetaryLayout.MaximumBodies; i++)
                        tree.Add(primary.Key, false, 2);
                foreach (DesignBody body in tree.Nodes)
                {
                    body.Roll = 1000000 + id;
                    if (body.Giant) continue;
                    body.ThemeId = 6;
                    body.Rotation = BodyRotationChoice.TidalLocked4;
                    body.IncludeVeins = 0x5554u;
                    body.ExcludeVeins = 0x2AAAu;
                }
                if (id != 1) tree.BirthKey = 0;
                var edit = new HostEdit { HostId = id, NativeSeed = -2000000000 + id, Planets = tree };
                edit.Resize(MasterDesign.MaxStars);
                for (int i = 0; i < edit.Members.Length; i++)
                {
                    edit.Members[i] = i == 0 ? StarChoice.NeutronStar : StarChoice.RandomMainSequence;
                    edit.Rolls[i] = 2000000000 + id;
                }
                s.Edits.Hosts.Add(id, edit);
            }
            return s;
        }

        private static void RoundTrip(int count)
        {
            string json = UserProfileJson.Serialize(Dense(count));
            Check(json.Length <= UserProfileJson.DesignLengthFor(count), "within the bound");
            Check(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json, "parse back identically");
            Check(UserProfileJson.ParseLobby(json, out string error) != null && error == null, "lobby reads it at its own capacity");
        }

        private static void Dense128()
        {
            Check(UserProfileJson.Serialize(Dense(128)).Length > 524288, "more than the old 512 KiB bound");
            RoundTrip(128);
        }

        private static void DenseCeiling() => RoundTrip(Ceiling);

        private static void StartNote()
        {
            GameDesc desc = HostWorldSyncTests.HostPreview();
            FrozenNewGameSettings frozen = Dense(128).Freeze();
            Sync.HostWorld world = Sync.FromSettings(frozen, desc);
            Check(world.Kind == Sync.Kind.Settings && world.SettingsJson.Length > 524288, "settings world: " + world.Kind + " " + world.Reason);
            Sync.NoteStart(frozen, desc);
            try { Check(Sync.PendingStart(desc) is Sync.HostWorld pending && pending.Kind == Sync.Kind.Settings, "pending start"); }
            finally { Sync.CancelStart(desc); }
        }

        private static HostEdit BuildWidestNonBirthHost(int hostId, bool fourPrimaries, out string text)
        {
            var bodies = new System.Text.StringBuilder();
            for (int i = 0; i < 32; i++)
            {
                int parent = fourPrimaries
                    ? (i < 4 ? 0 : 2147483646 - ((i - 4) / 8))
                    : (i < 16 ? 0 : 2147483646 - (i - 16));
                int steps = fourPrimaries || i < 16 ? 10 : 2;
                if (i > 0) bodies.Append(',');
                bodies.Append("{\"key\":" + (2147483646 - i) + ",\"parent\":" + parent + ",\"giant\":false,\"steps\":" +
                    steps + ",\"roll\":2147483647,\"fixed\":false,\"locked\":false,\"theme\":2147483647," +
                    "\"rotation\":\"ClockwiseRotate\",\"includeVeins\":21844,\"excludeVeins\":10922}");
            }
            string first = "{\"choice\":\"NeutronStar\",\"roll\":2147483647}";
            string members = "{\"choice\":\"RandomMainSequence\",\"roll\":2147483647}";
            text = "{\"host\":" + hostId + ",\"nativeSeed\":-2147483647,\"members\":[" + first + "," + members + "," +
                members + "," + members + "],\"planets\":{\"next\":2147483647,\"birth\":0,\"bodies\":[" + bodies + "]}}";
            HostEdit host = HostEdit.Read(JsonValue.Parse(text));
            host.Validate(Ceiling);
            return host;
        }

        private static void WidestHost()
        {
            // 16 rocky primaries and 16 moons, and 4 rocky primaries with 28 ten-step moons, every field at its widest admitted value.
            foreach (bool fourPrimaries in new[] { false, true })
            {
                HostEdit host = BuildWidestNonBirthHost(Ceiling, fourPrimaries, out string text);
                int length = host.ToJson().ToJson().Length;
                Check(length == text.Length, "the hand-built host serializes as written");
                Check(length <= UserProfileJson.MaximumHostLength,
                    "within MaximumHostLength: " + length + " vs " + UserProfileJson.MaximumHostLength);
                Check(UserProfileJson.MaximumHostLength - length < 400,
                    "the bound is tight: " + UserProfileJson.MaximumHostLength + " vs " + length);
            }
        }

        private static void WidestCeiling()
        {
            NewGameSettings s = Dense(1);
            s.StarCount = Ceiling;
            HostEdit birth = s.Edits.Hosts[1];
            s.Edits = new GalaxyEdits(s.Seed, Ceiling);
            s.Edits.Hosts.Add(1, birth);
            HostEdit template = BuildWidestNonBirthHost(Ceiling, true, out _);
            for (int id = 2; id <= Ceiling; id++)
            {
                HostEdit copy = template.Clone();
                copy.HostId = id;
                s.Edits.Hosts.Add(id, copy);
            }
            string json = UserProfileJson.Serialize(s);
            int bound = UserProfileJson.DesignLengthFor(Ceiling);
            Check(json.Length <= bound, "within the ceiling bound: " + json.Length + " vs " + bound);
            Check(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json, "parse back identically");
            Check(UserProfileJson.ParseLobby(json, out string error) != null && error == null,
                "lobby reads it at the ceiling capacity: " + error);
        }

        private static string Pad(string json, int length) => json.Substring(0, 1) + new string(' ', length - json.Length) + json.Substring(1);

        private static void OverLength()
        {
            NewGameSettings s = Dense(20);
            string json = UserProfileJson.Serialize(s);
            int bound = UserProfileJson.DesignLengthFor(20);
            Check(UserProfileJson.Parse(Pad(json, bound)).Edits.Hosts.Count == 20, "exactly at the bound parses");
            ExpectTooLarge(() => UserProfileJson.Parse(Pad(json, bound + 1)));
            ExpectTooLarge(() => UserProfileJson.ParseLobby(Pad(json, bound + 1), out _));
            ExpectTooLarge(() => UserProfileJson.Parse(Pad(json, UserProfileJson.DesignLengthFor(Ceiling) + 1)));
        }

        private static void NonDesignerLength()
        {
            string simple = UserProfileJson.Serialize(NewGameSettings.CreateNaturalGeneration());
            ExpectTooLarge(() => UserProfileJson.Parse(Pad(simple, UserProfileJson.MaximumLength + 1)));
            ExpectTooLarge(() => UserProfileJson.Parse("{\"starCount\":100}".PadRight(UserProfileJson.MaximumLength + 1)));
        }

        private static void EscapedKey()
        {
            string json = UserProfileJson.Serialize(Dense(20));
            string escaped = json.Replace("\"designer\"", "\"\\u0064esigner\"");
            Check(escaped != json && escaped.Length > UserProfileJson.MaximumLength, "escaped and long");
            Check(UserProfileJson.Serialize(UserProfileJson.Parse(escaped)) == json, "same design");
            Check(UserProfileJson.ParseLobby(escaped, out string error) != null && error == null, "lobby accepts it");
        }

        // A nested duplicate key makes the full parser report MalformedJson, so TooLarge proves no tree was built.
        private static string LongProfile(int version, string extra, string designer = "")
        {
            string head = "{\"schema\":\"" + UserProfileJson.Schema + "\",\"schemaVersion\":" + version + designer +
                ",\"starCount\":20," + extra + ",\"pad\":\"";
            return head + new string('x', UserProfileJson.MaximumLength) + "\"}";
        }

        private static void ValueOnly()
        {
            string json = LongProfile(4, "\"label\":\"designer\",\"x\":{\"a\":\"designer\",\"a\":0}");
            ExpectTooLarge(() => UserProfileJson.Parse(json));
            ExpectTooLarge(() => UserProfileJson.ParseLobby(json, out _));
        }

        private static void NestedKeyOnly()
        {
            string json = LongProfile(UserProfileJson.DesignerVersion, "\"x\":{\"designer\":{},\"designer\":0}");
            ExpectTooLarge(() => UserProfileJson.Parse(json));
        }

        private static void Shallow()
        {
            JsonValue root = JsonValue.ParseShallow(
                "{\"\\u0061\":\"\\u0062\",\"n\":-1.5,\"t\":true,\"z\":null,\"o\":{\"k\":[1,{\"k\":2,\"k\":3}]},\"l\":[{\"q\":1}]}", 4);
            Check(root.Get("a").StringValue == "b" && root.Get("n").NumberValue == -1.5, "escaped key and string decoded");
            Check(root.Get("t").BoolValue && root.Get("z").Type == JsonValue.Kind.Null, "scalars kept");
            Check(root.Get("o").Type == JsonValue.Kind.Object && root.Get("o").Members.Count == 0, "object member empty");
            Check(root.Get("l").Type == JsonValue.Kind.Array && root.Get("l").Items.Count == 0, "array member empty");
            Check(JsonValue.ParseShallow("[1,{\"a\":1}]", 4).Items.Count == 0, "array root empty");
            foreach (string bad in new[]
            {
                "{\"a\":1,\"a\":2}", "{\"o\":{\"s\":\"\\q\"}}", "{\"o\":[\"\\u12G4\"]}", "{\"o\":[\"\\u12\"]}",
                "{\"o\":[\"\\u 041\"]}", "{\"o\":[[[[1]]]]}", "{\"a\":1} x"
            })
            {
                // One grammar: the full parse refuses the same input.
                foreach (Func<string, JsonValue> parse in new Func<string, JsonValue>[] { t => JsonValue.ParseShallow(t, 3), t => JsonValue.Parse(t, 3) })
                {
                    try { parse(bad); }
                    catch (FormatException) { continue; }
                    throw new InvalidOperationException("accepted " + bad);
                }
            }
        }

        private static void ProfileRootFields()
        {
            var world = Sync.FromSettings(Dense(20).Freeze(), HostWorldSyncTests.HostPreview());
            Check(world.Kind == Sync.Kind.Settings && world.SettingsJson.Length > UserProfileJson.MaximumLength,
                "use a valid long settings payload");
            string original = world.SettingsJson;
            Check(HostWorldSyncTests.RoundTrip(world).Kind == Sync.Kind.Settings, "valid lobby round-trip");

            // The same root budget applies to short profiles and the shallow pass for long profiles.
            string shortProfile = UserProfileJson.Serialize(NewGameSettings.CreateNaturalGeneration());
            foreach (string valid in new[] { shortProfile, original })
            {
                string extra = valid.Insert(1, "\"a\":0,\"b\":1,\"c\":2,\"d\":3,\"e\":4,");
                ExpectTooLarge(() => UserProfileJson.Parse(extra));
                ExpectTooLarge(() => UserProfileJson.ParseLobby(extra, out _));
                string duplicate = valid.Insert(1, "\"\\u0073chema\":null,");
                foreach (Action parse in new Action[] { () => UserProfileJson.Parse(duplicate),
                    () => UserProfileJson.ParseLobby(duplicate, out _) })
                {
                    try { parse(); }
                    catch (UserProfileFormatException ex) when (ex.Error == UserProfileFormatError.MalformedJson)
                    {
                        Check(ex.InnerException?.Message == "duplicate JSON member: schema", "escaped duplicate key");
                        continue;
                    }
                    throw new InvalidOperationException("expected a duplicate-key rejection");
                }
            }

            world.SettingsJson = original.Insert(1, "\"a\":0,\"b\":1,\"c\":2,\"d\":3,\"e\":4,");
            Check(HostWorldSyncTests.RoundTrip(world).Kind == Sync.Kind.Unsupported, "invalid lobby settings refused");
            world.SettingsJson = original;
            Check(HostWorldSyncTests.RoundTrip(world).Kind == Sync.Kind.Settings, "the next valid read succeeds");
        }

        private static void ExpectTooLarge(Action action)
        {
            try { action(); }
            catch (UserProfileFormatException ex)
            {
                Check(ex.Error == UserProfileFormatError.TooLarge, "expected TooLarge, got " + ex.Error);
                return;
            }
            throw new InvalidOperationException("expected TooLarge");
        }

        private static void LobbyBelow()
        {
            string json = null;
            StarCapacityTests.With(1024, () => json = UserProfileJson.Serialize(Dense(128)));
            string reason = NewGameSettings.TooManySystemsReason(128);
            Check(reason != null, "128 systems exceed the default capacity");
            Check(UserProfileJson.ParseLobby(json, out string error) == null && error == reason, "exactly the capacity message");
        }

        private static void CapacityBeforeDesign()
        {
            P2Contract world = DesignerTests.SampleWorld();
            string json = P2ContractJson.ToCanonicalJson(world);
            string tooMany = NewGameSettings.TooManySystemsReason(100);
            Check(tooMany != null, "100 systems exceed the default capacity");
            string raised = json.Replace("\"requestedStarCount\":20", "\"requestedStarCount\":100");
            Check(raised != json, "fixture field");
            ExpectReason(() => P2ContractJson.FromJson(JsonValue.Parse(raised)), tooMany, "contract JSON");
            world.Input.RequestedStarCount = 100;
            ExpectReason(() => world.ValidateStructure(), tooMany, "ValidateStructure");
        }

        private static void ExpectReason(Action action, string reason, string what)
        {
            try { action(); }
            catch (TitanWorldsGenerationException ex)
            {
                Check(ex.Message.Contains(reason), what + " raised another error: " + ex.Message);
                return;
            }
            throw new InvalidOperationException(what + " accepted");
        }
    }
}
