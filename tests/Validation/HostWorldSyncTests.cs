using System;
using System.IO;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;
using Sync = TitanWorlds.Persistence.HostWorldSync;

namespace TitanWorlds.ValidationTests
{
    internal static class HostWorldSyncTests
    {
        internal static void Register(Action<string, Action> runTest)
        {
            // The contract pre-check of the import needs a verified build, as on a real client.
            void run(string name, Action test) => runTest(name, () => Verified(test));
            run("nebula sync round-trips a frozen contract bit-exact", ContractRoundTrip);
            run("nebula sync round-trips orbital period 0x408E366F291E5C62 bit-exact", MonoMissRoundTrip);
            run("nebula sync keeps the build-plane schema of the host's world", BuildPlaneSchema);
            run("nebula sync round-trips previewed settings and fingerprint", SettingsRoundTrip);
            run("nebula sync keeps none and unsupported kinds", SimpleKinds);
            run("nebula sync turns a tampered or truncated payload into unsupported", BadPayloads);
            run("nebula sync consumes exactly its own bytes in every branch", ConsumesOwnBytes);
            run("nebula sync exports an oversized world as unsupported", OversizedExport);
            run("nebula lobby export needs a current preview", LobbyExport);
            run("nebula lobby display never feeds a clamped count back into the host galaxy", LobbySlider);
            run("nebula client never starts its own game", ClientNeverStarts);
            run("nebula client descriptor follows the host contract and refuses a mismatch", ClientDescriptor);
            run("nebula lobby client takes the descriptor fields of the host's preview", LobbyDescriptor);
            run("nebula client with a vanilla host skips its own profile", VanillaHost);
            run("nebula world id is stable and follows every deciding field", IdentityFields);
            run("nebula world id of none, unsupported and a contract", IdentityKinds);
            run("nebula started game accepts its own preview only", StartedFrom);
            run("nebula lobby start check starts as is or adopts the host world", StartDecision);
            run("nebula reply ids split from their text", IdsText);
            run("nebula payload carries the final flag of every kind", FinalRoundTrip);
            run("nebula contract import fails the adoption pre-check as unsupported", ContractPreCheck);
            run("nebula start window exports the pending start", StartWindow);
            run("nebula start of another descriptor or a load keeps no pending world", StartDescriptorTie);
            run("nebula non-expanded start is remembered and answered as settings", NonExpandedStart);
            run("nebula start failure and cancel forget the pending world", StartFailure);
            run("nebula lobby descriptor is restored on every import", DescriptorRestore);
            run("nebula new game refuses a world that was not final", NotFinalRefused);
            run("nebula settings payload carries the census budget and its identity", CensusBudgetPayload);
            run("nebula settings of more systems than the client's capacity read as unsupported with the capacity wording", TooManySystems);
            run("nebula settings accept only a census budget a host can send", BudgetRange);
            run("nebula settings apply profile size and depth limits before capacity checks", BoundedLobbySettings);
            run("nebula previous sync format is refused clearly", () =>
                Check(ReadBlob(Blob(4, 0, 0, 0, 2, 0)).Reason == "unsupported sync format 4", "format 4"));
            run("nebula sync version is inactive without the plugin", () => Check(Sync.Version == "inactive", "version"));
            run("nebula handshake version carries the sync format", () =>
                Check(Sync.ActiveVersion == TitanWorlds.Plugin.TitanWorldsPlugin.PluginVersion + "+sync" + Sync.FormatVersion, Sync.ActiveVersion));
        }

        internal static void Verified(Action test)
        {
            var previous = TitanWorlds.Plugin.TitanWorldsPlugin.Identity;
            try
            {
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = new TitanWorlds.Compatibility.BuildIdentity { StaticVerified = true };
                test();
            }
            finally { TitanWorlds.Plugin.TitanWorldsPlugin.Identity = previous; }
        }

        private static void LobbySlider()
        {
            foreach (var kind in new[] { Sync.Kind.Settings, Sync.Kind.Contract })
            {
                int scope = GenerationContext.Push(GenerationContext.Preview);
                try
                {
                    foreach (int host in new[] { 20, 64, 256 })
                    {
                        int descriptor = host;
                        int slider = Math.Clamp(host, 32, 80);
                        if (Nebula.LobbyStarCount.AllowChange(true, kind)) descriptor = slider;
                        Check(descriptor == host, $"host count {host} changed to {descriptor} for {kind}");
                    }
                    Check(!Nebula.LobbyStarCount.AllowChange(true, kind), "ignore client display callbacks");
                    Check(Nebula.LobbyStarCount.AllowChange(false, kind), "host and single player keep control");
                    Check(Nebula.LobbyStarCount.AllowChange(true, Sync.Kind.None) &&
                        Nebula.LobbyStarCount.AllowChange(true, Sync.Kind.Unsupported) &&
                        Nebula.LobbyStarCount.AllowChange(true, null), "no imported Titan Worlds preview");
                }
                finally { GenerationContext.Pop(scope); }
                Check(Nebula.LobbyStarCount.AllowChange(true, kind), "outside starmap refresh");
            }
        }

        internal static Sync.HostWorld RoundTrip(Sync.HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, world);
                stream.Position = 0;
                using (var r = new BinaryReader(stream)) return Sync.Read(r);
            }
        }

        private static void CensusBudgetPayload()
        {
            Sync.HostWorld a = Preview(1);
            a.CensusBudget = 255;
            Sync.HostWorld read = RoundTrip(a);
            Check(read.CensusBudget == 255 && read.Frozen.CensusBudget == 255, "read back");
            Sync.HostWorld b = a.WithFinal(false);
            b.CensusBudget = 2048;
            Check(Sync.Identity(a) != Sync.Identity(b) && Sync.Identity(a) == Sync.Identity(a.WithFinal(true)), "identity follows the budget");
            Check(Sync.GalaxyChanged(a, new[] { Sync.Identity(b) }), "a client holding another budget redraws");
            Check(RoundTrip(Preview(1)).CensusBudget == 0, "no provider, no budget");
            StarCapacityTests.With(1024, () => CensusSpreadTests.WithProvider(true, () =>
                Check(RoundTrip(Preview(1)).CensusBudget == 1024, "the host's own budget")));
        }

        private static void BoundedLobbySettings()
        {
            Sync.HostWorld host = Preview(1);
            string tooMany = NewGameSettings.TooManySystemsReason(100);
            Check(tooMany != null, "default system cap");
            foreach (var (invalid, error) in new[]
            {
                ("{\"starCount\":100}".PadRight(UserProfileJson.MaximumLength + 1), UserProfileFormatError.TooLarge),
                ("{\"starCount\":100,\"extra\":" + new string('[', 10) + "0" + new string(']', 10) + "}", UserProfileFormatError.MalformedJson)
            })
            {
                try
                {
                    UserProfileJson.ParseLobby(invalid, out _);
                    throw new InvalidOperationException("expected " + error);
                }
                catch (UserProfileFormatException ex) { Check(ex.Error == error, "profile limit " + error); }
                host.SettingsJson = invalid;
                Sync.HostWorld read = RoundTrip(host);
                Check(read.Kind == Sync.Kind.Unsupported && read.Reason != null && read.Reason != tooMany &&
                    read.Reason.Contains(nameof(UserProfileFormatException)), "bounded profile rejected before capacity");
            }
        }

        private static void BudgetRange()
        {
            foreach (int budget in new[] { -1, 0, 254, 255, 2048, 2049 })
            {
                Sync.HostWorld host = Preview(1);
                host.CensusBudget = budget;
                Sync.HostWorld read = RoundTrip(host);
                bool sendable = budget == 0 || budget == 255 || budget == 2048;
                Check(sendable ? read.Kind == Sync.Kind.Settings && read.Frozen.CensusBudget == budget :
                    read.Kind == Sync.Kind.Unsupported && read.Reason == Sync.BudgetReason(budget, 64) && read.Reason != null,
                    "budget " + budget + ": " + read.Kind + " " + read.Reason);
            }
            StarCapacityTests.With(2048, () =>
            {
                NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
                settings.Expanded = true;
                settings.StarCount = 120;
                Sync.HostWorld host = Sync.FromSettings(settings.Freeze(), HostPreview());
                host.CensusBudget = 255;
                Sync.HostWorld read = RoundTrip(host);
                Check(read.Kind == Sync.Kind.Unsupported && read.Reason == Sync.BudgetReason(255, 120) && read.Reason.Contains("allows 80"),
                    "120 systems at 255: " + read.Reason);
                host.CensusBudget = 2048;
                Check(RoundTrip(host).Kind == Sync.Kind.Settings, "120 systems at 2048");
            });
        }

        private static void TooManySystems()
        {
            Sync.HostWorld host = null;
            StarCapacityTests.With(2048, () =>
            {
                NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
                settings.Expanded = true;
                settings.StarCount = 100;
                host = Sync.FromSettings(settings.Freeze(), HostPreview());
            });
            Sync.HostWorld read = RoundTrip(host);
            Check(read.Kind == Sync.Kind.Unsupported && read.Reason == NewGameSettings.TooManySystemsReason(100) && read.Reason != null,
                "refused: " + read.Reason);
        }

        private static void ContractRoundTrip()
        {
            P2Contract original = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), true, true);
            Sync.HostWorld read = RoundTrip(Sync.FromContract(original));
            Check(read.Kind == Sync.Kind.Contract, "kind " + read.Kind + " " + read.Reason);
            Check(read.Contract.ContractSha256 == original.ContractSha256 &&
                read.Contract.InputFingerprint == original.InputFingerprint, "hashes");
            Check(P2ContractJson.ToCanonicalJson(read.Contract) == P2ContractJson.ToCanonicalJson(original), "canonical json");
        }

        private static void MonoMissRoundTrip()
        {
            // Ported from PR #13: Mono's "R" can emit 966.80427764625 for bits 0x408E366F291E5C62.
            const long bits = 0x408E366F291E5C62;
            double period = BitConverter.Int64BitsToDouble(bits);
            P2Contract original = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), true, true);
            original.Stars[0].Bodies[0].OrbitalPeriodSeconds = period;
            original.InputFingerprint = P2ContractJson.ComputeInputFingerprint(original);
            original.ContractSha256 = P2ContractJson.ComputeContractSha256(original);

            Sync.HostWorld read = RoundTrip(Sync.FromContract(original));
            Check(read.Kind == Sync.Kind.Contract, "kind " + read.Kind + " " + read.Reason);
            double got = read.Contract.Stars[0].Bodies[0].OrbitalPeriodSeconds;
            Check(BitConverter.DoubleToInt64Bits(got) == bits, "orbital period bits changed: " + BitConverter.DoubleToInt64Bits(got).ToString("X16"));
            Check(read.Contract.InputFingerprint == original.InputFingerprint &&
                read.Contract.ContractSha256 == original.ContractSha256, "hashes");
        }

        private static void BuildPlaneSchema()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            Sync.HostWorld legacy = RoundTrip(Sync.FromContract(contract, false));
            Sync.HostWorld scaled = RoundTrip(Sync.FromContract(contract, true));
            Check(legacy.Kind == Sync.Kind.Contract && legacy.LegacyBuildPlane, "schema 1 is the legacy plane");
            Check(scaled.Kind == Sync.Kind.Contract && !scaled.LegacyBuildPlane, "schema 2 is not");
            Check(scaled.Contract.ContractSha256 == legacy.Contract.ContractSha256, "same contract");
            try
            {
                Sync.Import(legacy);
                Check(Sync.HostLegacyBuildPlane, "legacy adopted");
                Sync.Import(scaled);
                Check(!Sync.HostLegacyBuildPlane, "scaled adopted");
            }
            finally { Sync.Clear(); }
        }

        private static void SettingsRoundTrip()
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = 4242;
            settings.StarCount = 40;
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = "abc123";
            Sync.HostWorld read = RoundTrip(Sync.FromSettings(frozen, HostPreview()));
            Check(read.Kind == Sync.Kind.Settings, "kind " + read.Kind + " " + read.Reason);
            Check(read.HostInput.StarNameLcid == 1033 && read.HostInput.PlayerProto == 1 &&
                read.HostInput.CreationVersion == "0.10.35.29659", "host input");
            Check(read.Frozen.Seed == 4242 && read.Frozen.StarCount == 40 && read.Frozen.Mode == frozen.Mode &&
                read.Frozen.UsesAstrophysicalRules == frozen.UsesAstrophysicalRules, "settings");
            Check(read.Frozen.CentralPreviewFingerprint == "abc123", "fingerprint");
            Check(UserProfileJson.Serialize(new NewGameSettings
            {
                Mode = read.Frozen.Mode, Expanded = read.Frozen.Expanded, AstrophysicalRules = read.Frozen.UsesAstrophysicalRules,
                Seed = 4242, StarCount = 40, Layout = read.Frozen.CopyLayout()
            }) == read.SettingsJson, "layout");
            frozen.CentralPreviewFingerprint = null;
            Check(RoundTrip(Sync.FromSettings(frozen, HostPreview())).Frozen.CentralPreviewFingerprint == null, "absent fingerprint");
        }

        private static void SimpleKinds()
        {
            Check(RoundTrip(new Sync.HostWorld { Kind = Sync.Kind.None }).Kind == Sync.Kind.None, "none");
            Sync.HostWorld bad = RoundTrip(new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "why" });
            Check(bad.Kind == Sync.Kind.Unsupported && bad.Reason == "why", "unsupported");
        }

        private static void BadPayloads()
        {
            Sync.HostWorld good = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true));
            string seed = "\"seed\":12345678";
            Check(good.ContractJson.Contains(seed), "fixture");
            var tampered = new Sync.HostWorld { Kind = Sync.Kind.Contract, ContractJson = good.ContractJson.Replace(seed, "\"seed\":12345679") };
            Sync.HostWorld read = RoundTrip(tampered);
            Check(read.Kind == Sync.Kind.Unsupported && read.Reason.Contains("does not match"), "tampered: " + read.Reason);

            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, good);
                stream.SetLength(stream.Length / 2);
                stream.Position = 0;
                using (var r = new BinaryReader(stream)) Check(Sync.Read(r).Kind == Sync.Kind.Unsupported, "truncated");
            }
            Check(ReadBlob(Blob(9, 1, 7, 7, 7)).Reason.Contains("format"), "format version");
        }

        private const int Trailer = 0x5EC0DE;

        private static byte[] Blob(params byte[] inner)
        {
            var bytes = new byte[inner.Length + 4];
            BitConverter.GetBytes(inner.Length).CopyTo(bytes, 0);
            inner.CopyTo(bytes, 4);
            return bytes;
        }

        // Reads the payload from a stream followed by another mod's int; asserts that int is still next.
        private static Sync.HostWorld ReadBlob(byte[] payload, bool complete = true)
        {
            var bytes = new byte[payload.Length + 4];
            payload.CopyTo(bytes, 0);
            BitConverter.GetBytes(Trailer).CopyTo(bytes, payload.Length);
            using (var stream = new MemoryStream(bytes))
            using (var r = new BinaryReader(stream))
            {
                Sync.HostWorld world = Sync.Read(r);
                if (complete)
                {
                    Check(stream.Position == payload.Length, "position " + stream.Position + " vs " + payload.Length);
                    Check(r.ReadInt32() == Trailer, "next mod's bytes");
                }
                return world;
            }
        }

        private static byte[] Written(Sync.HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, world);
                return stream.ToArray();
            }
        }

        private static void ConsumesOwnBytes()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            Check(ReadBlob(Written(Sync.FromContract(contract))).Kind == Sync.Kind.Contract, "contract");
            Check(ReadBlob(Written(Sync.FromSettings(settings.Freeze(), HostPreview()))).Kind == Sync.Kind.Settings, "settings");
            Check(ReadBlob(Written(new Sync.HostWorld { Kind = Sync.Kind.None })).Kind == Sync.Kind.None, "none");
            Check(ReadBlob(Written(new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "r" })).Reason == "r", "unsupported");
            Check(ReadBlob(Blob(9, 0, 0, 0, 1, 5, 5, 5)).Kind == Sync.Kind.Unsupported, "unknown version");
            Check(ReadBlob(Blob(Sync.FormatVersion, 0, 0, 0, 77)).Reason.Contains("kind"), "unknown kind");
            Check(ReadBlob(Blob(Sync.FormatVersion, 0, 0, 0, 2, 200)).Kind == Sync.Kind.Unsupported, "garbage inside the blob");
            byte[] good = Written(Sync.FromContract(contract));
            var cut = new byte[good.Length / 2];
            Array.Copy(good, cut, cut.Length);
            using (var stream = new MemoryStream(cut))
            using (var r = new BinaryReader(stream))
            {
                Check(Sync.Read(r).Kind == Sync.Kind.Unsupported && stream.Position == cut.Length, "truncated");
            }
            // The blob claims more than the cap: skipped, not parsed, and the next mod's bytes follow.
            var big = new byte[4 + Sync.MaximumPayload + 1];
            BitConverter.GetBytes(big.Length - 4).CopyTo(big, 0);
            Check(ReadBlob(big).Reason.Contains("too large"), "oversized");
            Check(ReadBlob(BitConverter.GetBytes(-5)).Kind == Sync.Kind.Unsupported, "negative length");
        }

        private static void OversizedExport()
        {
            var world = new Sync.HostWorld { Kind = Sync.Kind.Contract, ContractJson = new string('x', Sync.MaximumPayload + 1) };
            byte[] written = Written(world);
            Check(written.Length < 1024, "the oversized payload is not sent: " + written.Length);
            Sync.HostWorld read = ReadBlob(written);
            Check(read.Kind == Sync.Kind.Unsupported && read.Reason.Contains("too large"), "oversized export " + read.Reason);
        }

        private static void ClientNeverStarts()
        {
            Check(!GalaxySetupHooks.StartsThroughLobby, "single player starts itself");
            try
            {
                Sync.Import(new Sync.HostWorld { Kind = Sync.Kind.None });
                Check(GalaxySetupHooks.StartsThroughLobby, "a client starts through the lobby");
            }
            finally { Sync.Clear(); }
            Check(!GalaxySetupHooks.StartsThroughLobby, "cleared after the game");
        }

        private static void LobbyExport()
        {
            FrozenNewGameSettings previewed = NewGameSettings.CreateNaturalGeneration().Freeze();
            FrozenNewGameSettings panelStart = previewed; // what the open panel would start now
            var setup = new GalaxySetupHooks.Setup { Previewed = previewed, PreviewDescriptor = HostPreview(), PanelStart = () => panelStart };
            Sync.HostWorld Export() => Sync.CaptureLobby(GalaxySetupHooks.PreviewedSetup(new[] { setup }));
            Check(Export().Kind == Sync.Kind.Settings, "current preview");
            panelStart = NewGameSettings.CreateNaturalGeneration().Freeze();
            Check(Export().Kind == Sync.Kind.None, "draft changed since the preview");
            panelStart = null;
            Check(Export().Kind == Sync.Kind.None, "preview computing or failed");
            panelStart = previewed;
            Check(Export().Kind == Sync.Kind.Settings, "current again");
            setup.ForgetPreview(); // what closing the panel does
            Check(Export().Kind == Sync.Kind.None, "panel closed");
        }

        // The galaxy screen sets the player's language for star names; Nebula's lobby leaves a client at 0.
        internal static GameDesc HostPreview() =>
            new GameDesc { starNameLCID = 1033, playerProto = 1, creationVersion = new global::Version(0, 10, 35) { Build = 29659 } };

        private static void LobbyDescriptor()
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = 4242;
            settings.StarCount = 40;
            try
            {
                Sync.Import(RoundTrip(Sync.FromSettings(settings.Freeze(), HostPreview())));
                GameDesc lobby = Marked(20200403);
                lobby.galaxySeed = 99;
                lobby.starCount = 64;
                Check(Sync.TryClientSelection(lobby, out GalaxySetupHooks.Selection selection) && selection != null, "selection");
                Check(lobby.galaxySeed == 4242 && lobby.starCount == 40, "seed and count");
                Check(lobby.starNameLCID == 1033 && lobby.playerProto == 1 && lobby.creationVersion.ToFullString() == "0.10.35.29659",
                    "descriptor fields " + lobby.starNameLCID + " " + lobby.creationVersion.ToFullString());
            }
            finally { Sync.Clear(); }
        }

        private static Sync.HostWorld Preview(int seed, string fingerprint = "fp", GameDesc input = null)
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = seed;
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = fingerprint;
            return Sync.FromSettings(frozen, input ?? HostPreview());
        }

        private static void IdentityFields()
        {
            string id = Sync.Identity(Preview(4242));
            Check(id == Sync.Identity(Preview(4242)), "same payload");
            Check(id == Sync.Identity(RoundTrip(Preview(4242))), "same after the wire");
            Check(id != Sync.Identity(Preview(4243)), "setting");
            Check(id != Sync.Identity(Preview(4242, "other")), "fingerprint");
            GameDesc lcid = HostPreview();
            lcid.starNameLCID = 2052;
            Check(id != Sync.Identity(Preview(4242, "fp", lcid)), "star name language");
            GameDesc proto = HostPreview();
            proto.playerProto = 2;
            Check(id != Sync.Identity(Preview(4242, "fp", proto)), "player proto");
            GameDesc build = HostPreview();
            build.creationVersion = new global::Version(0, 10, 35) { Build = 1 };
            Check(id != Sync.Identity(Preview(4242, "fp", build)), "creation version");
        }

        private static void IdentityKinds()
        {
            Check(Sync.Identity(new Sync.HostWorld { Kind = Sync.Kind.None }) == "none", "none");
            Check(Sync.Identity(new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "r" }) == "unsupported", "unsupported");
            Check(Sync.Identity(Preview(1)) != "none", "settings differ from none");
            Sync.HostWorld contract = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true));
            Check(Sync.Identity(contract).StartsWith("contract:") && Sync.Identity(contract) == Sync.Identity(RoundTrip(contract)), "contract");
        }

        private static readonly Sync.HostWorld NoWorld = new Sync.HostWorld { Kind = Sync.Kind.None };

        private static bool Refresh(Sync.HostWorld client, string ids) => Sync.GalaxyChanged(client, Sync.SplitIds(ids));

        private static Sync.HostWorld Adopted(byte[] world)
        {
            try
            {
                Sync.Import(Sync.Parse(world));
                return Sync.Current;
            }
            finally { Sync.Clear(); }
        }

        private static FrozenNewGameSettings Frozen(int seed, bool expanded = true)
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = seed;
            if (!expanded) settings.Expanded = false;
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = "fp";
            return frozen;
        }

        private static void Reply(Sync.HostWorld current, Sync.HostWorld started, out string ids, out byte[] world) =>
            Sync.Reply(current, started, out ids, out world);

        private static void StartedFrom()
        {
            Sync.HostWorld current = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true));
            var galaxy = new object();
            GameDesc start = HostPreview();
            Sync.HostWorld p = Preview(1), q = Preview(2);
            try
            {
                Reply(current, Sync.StartedFor(galaxy), out string ids, out byte[] world);
                Check(Sync.GalaxyChanged(p, Sync.SplitIds(ids)), "no start remembered");
                Check(Sync.Identity(Adopted(world)) == Sync.Identity(current), "answers with the host's contract");
                Sync.NoteStart(Frozen(1), start);
                Sync.NoteWorld(start, galaxy, GenerationContext.NewGame);
                Reply(current, Sync.StartedFor(galaxy), out ids, out world);
                Check(!Sync.GalaxyChanged(p, Sync.SplitIds(ids)), "the preview it started from");
                Check(Sync.GalaxyChanged(q, Sync.SplitIds(ids)) && Sync.GalaxyChanged(NoWorld, Sync.SplitIds(ids)), "another preview or none");
                Check(Sync.Identity(Adopted(world)) == Sync.Identity(current) && Sync.SplitIds(ids).Length == 2, "the contract stays the answer");
                Check(Sync.StartedFor(new object()) == null, "another game is running");
                Sync.Clear();
                Check(Sync.StartedFor(galaxy) == null, "session ended");
            }
            finally { Sync.Clear(); }
        }

        private static void StartDecision()
        {
            Sync.HostWorld contract = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true));
            Sync.Reply(Preview(1), null, out string lobby, out byte[] lobbyWorld);
            Sync.Reply(NoWorld, null, out string vanilla, out byte[] vanillaWorld);
            Check(!Sync.GalaxyChanged(null, new string[0]), "not a client");
            Check(Sync.GalaxyChanged(contract, new string[0]), "a contract is compared too");
            Check(!Refresh(Preview(1), lobby), "matching");
            Check(Refresh(Preview(2), lobby), "stale settings");
            Check(Sync.Identity(Adopted(lobbyWorld)) == Sync.Identity(Preview(1)), "adopts the host's preview");
            Check(Refresh(NoWorld, lobby), "client holds none, host previews");
            Check(!Refresh(NoWorld, vanilla), "none matches none");
            Check(Refresh(Preview(1), vanilla), "client holds settings, host is vanilla");
            Check(Adopted(vanillaWorld).Kind == Sync.Kind.None, "adopts none");
            Check(Refresh(Preview(1), ""), "empty reply");
        }

        private static void IdsText()
        {
            Check(Sync.SplitIds("a;none;contract:AB").Length == 3, "split");
            Check(Sync.SplitIds("").Length == 0 && Sync.SplitIds(null).Length == 0, "empty");
        }

        private static GameDesc Marked(int algo = P2Contract.CustomGalaxyAlgorithm) =>
            new GameDesc { galaxyAlgo = algo, starNameLCID = 0, playerProto = 1, creationVersion = new global::Version(0, 10, 99) };

        private static void ClientDescriptor()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            contract.Input.StarNameLcid = 2052;
            contract.Input.CreationVersion = "0.10.35.29151";
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
            try
            {
                Sync.Import(RoundTrip(Sync.FromContract(contract).WithFinal(true)));
                GameDesc desc = Marked();
                Check(Sync.ResolveClientDescriptor(desc, GenerationContext.NewGame, true), "resolved");
                Check(desc.starNameLCID == 2052 && desc.creationVersion.ToFullString() == "0.10.35.29151", "adopted");
                Check(ReferenceEquals(Sync.HostContract, Sync.Current.Contract) && Sync.HostContract != null, "contract");
                GameDesc lobby = Marked();
                lobby.starCount = 32;
                Check(Sync.ResolveClientDescriptor(lobby, GenerationContext.Preview, true) && lobby.starCount == contract.Input.RequestedStarCount,
                    "the lobby's clamped star count follows the contract");
                Check(Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.Preview, false), "unmarked lobby preview stays vanilla");
                // The host's selector descriptor reached a joiner unmarked (the host's game was just created).
                GameDesc late = Marked(20200403);
                late.galaxySeed = 5;
                Check(Sync.ResolveClientDescriptor(late, GenerationContext.NewGame, false), "unmarked new game resolved");
                Check(late.galaxyAlgo == contract.Input.AlgorithmVersion && late.galaxySeed == contract.Input.Seed &&
                    late.starCount == contract.Input.RequestedStarCount, "seed, count and marker follow the contract");
            }
            finally { Sync.Clear(); }
            Check(!Sync.IsClient && Sync.HostContract == null, "cleared");
        }

        private static void VanillaHost()
        {
            try
            {
                Sync.Import(new Sync.HostWorld { Kind = Sync.Kind.None, Final = true });
                Check(Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.NewGame, false), "vanilla skip");
                try
                {
                    Sync.ResolveClientDescriptor(Marked(), GenerationContext.NewGame, true);
                    throw new InvalidOperationException("marked descriptor accepted without host data");
                }
                catch (TitanWorldsGenerationException) { }
            }
            finally { Sync.Clear(); }
        }

        private static void FinalRoundTrip()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            foreach (bool final in new[] { true, false })
            {
                Check(RoundTrip(Sync.FromContract(contract).WithFinal(final)).Final == final, "contract " + final);
                Check(RoundTrip(Preview(1).WithFinal(final)).Final == final, "settings " + final);
                Check(RoundTrip(NoWorld.WithFinal(final)).Final == final, "none " + final);
                Check(RoundTrip(new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "r", Final = final }).Final == final, "unsupported " + final);
            }
            Check(Sync.Identity(Preview(1)) == Sync.Identity(Preview(1).WithFinal(true)), "final is not part of the id");
            Check(Sync.FormatVersion == 5, "the format with the census budget");
        }

        private static void ContractPreCheck()
        {
            Sync.HostWorld host = RoundTrip(Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true)));
            var previous = TitanWorlds.Plugin.TitanWorldsPlugin.Identity;
            try
            {
                Sync.Import(host);
                Check(Sync.Current.Kind == Sync.Kind.Contract, "a verified build adopts");
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = null;
                Sync.Import(host);
                Check(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains("identity"), "import: " + Sync.Current.Reason);
                try
                {
                    P2Runtime.RequireAdoptable(host.Contract);
                    throw new InvalidOperationException("the shared check passed");
                }
                catch (TitanWorldsGenerationException) { }
            }
            finally
            {
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = previous;
                Sync.Clear();
            }
        }

        private static void StartWindow()
        {
            GameDesc start = HostPreview();
            try
            {
                Check(Sync.Capture(start).Kind == Sync.Kind.None, "nothing pending");
                Sync.NoteStart(Frozen(7), start);
                Sync.HostWorld pending = Sync.Capture(start);
                Check(pending.Kind == Sync.Kind.Settings && Sync.Identity(pending) == Sync.Identity(Preview(7)), "the pending start");
                Check(Sync.Capture(HostPreview()).Kind == Sync.Kind.None, "another descriptor starts");
                Sync.NoteWorld(start, new object(), GenerationContext.NewGame);
                Check(Sync.Capture(start).Kind == Sync.Kind.None, "the galaxy exists: no longer pending");
            }
            finally { Sync.Clear(); }
        }

        private static void StartDescriptorTie()
        {
            GameDesc start = HostPreview(), other = HostPreview();
            var galaxy = new object();
            try
            {
                Sync.NoteStart(Frozen(1), start);
                Sync.NoteWorld(other, galaxy, GenerationContext.NewGame);
                Check(Sync.StartedFor(galaxy) == null && Sync.PendingStart(start) != null, "another descriptor's game is unrelated");
                Sync.NoteWorld(start, galaxy, GenerationContext.Preview);
                Check(Sync.StartedFor(galaxy) == null && Sync.PendingStart(start) != null, "a preview is not the start");
                Sync.NoteWorld(start, galaxy, GenerationContext.Load);
                Check(Sync.PendingStart(start) == null && Sync.StartedFor(galaxy) == null, "a load drops the pending start");
                Sync.NoteStart(Frozen(1), start);
                Sync.NoteWorld(start, galaxy, GenerationContext.NewGame);
                Check(Sync.StartedFor(galaxy) != null && Sync.PendingStart(start) == null, "the start's own game");
            }
            finally { Sync.Clear(); }
        }

        private static void NonExpandedStart()
        {
            GameDesc start = HostPreview();
            var galaxy = new GalaxyData();
            GameData previous = GameMain.data;
            try
            {
                // The running game: a galaxy without a contract, as a vanilla-equivalent panel start leaves it.
                var data = (GameData)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameData));
                data.galaxy = galaxy;
                data.gameDesc = new GameDesc();
                GameMain.data = data;
                Check(Sync.Capture(null).Kind == Sync.Kind.None, "before the start");
                Sync.NoteStart(Frozen(9, expanded: false), start);
                Sync.NoteWorld(start, galaxy, GenerationContext.NewGame);
                Sync.HostWorld started = Sync.StartedFor(galaxy);
                Check(started != null && started.Kind == Sync.Kind.Settings, "remembered");
                Check(Sync.Identity(Sync.Capture(null)) == Sync.Identity(started), "the running game exports its start");
                data.galaxy = new GalaxyData();
                Check(Sync.Capture(null).Kind == Sync.Kind.None, "another galaxy is not that start");
                data.galaxy = galaxy;
                Reply(started, started, out string ids, out byte[] world);
                Check(Sync.SplitIds(ids).Length == 1 && !Refresh(started, ids) && Refresh(NoWorld, ids), "a client holding none follows it");
                Sync.HostWorld adopted = Adopted(world);
                Check(adopted.Kind == Sync.Kind.Settings && adopted.Frozen.Seed == 9 && !adopted.Frozen.Expanded, "answered as settings");
            }
            finally
            {
                GameMain.data = previous;
                Sync.Clear();
            }
        }

        private static void StartFailure()
        {
            GameDesc start = HostPreview();
            var setup = new GalaxySetupHooks.Setup();
            try
            {
                bool recorded = false, rethrown = false;
                try
                {
                    GalaxySetupHooks.RunStart(setup, Frozen(1), start, () =>
                    {
                        recorded = setup.Starting && Sync.PendingStart(start) != null;
                        throw new InvalidOperationException("dispatch");
                    });
                }
                catch (InvalidOperationException) { rethrown = true; }
                Check(recorded && rethrown, "the start is recorded while it dispatches");
                Check(!setup.Starting && Sync.PendingStart(start) == null, "a failed dispatch forgets the start");

                // A record that throws used to leave Starting set, which lets the native Start through.
                rethrown = false;
                try { GalaxySetupHooks.RunStart(setup, null, start, () => { }); }
                catch (NullReferenceException) { rethrown = true; }
                Check(rethrown && !setup.Starting, "a failed record resets Starting");

                GalaxySetupHooks.RunStart(setup, Frozen(2), start, () => { });
                Check(Sync.PendingStart(start) != null && !setup.Starting, "a dispatched start stays recorded");
                GalaxySetupHooks.AbandonStart(HostPreview());
                Check(Sync.PendingStart(start) != null, "another descriptor's cancel keeps it");
                GalaxySetupHooks.AbandonStart(start);
                Check(Sync.PendingStart(start) == null, "a cancelled goal screen forgets it");
            }
            finally { Sync.Clear(); }
        }

        private static void DescriptorRestore()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            GameDesc lobby = Marked(20200403);
            lobby.galaxySeed = 99;
            lobby.starCount = 64;
            lobby.starNameLCID = 0;
            string version = lobby.creationVersion.ToFullString();
            void Original(string at)
            {
                Check(lobby.galaxyAlgo == 20200403 && lobby.galaxySeed == 99 && lobby.starCount == 64 && lobby.starNameLCID == 0 &&
                    lobby.playerProto == 1 && lobby.creationVersion.ToFullString() == version, "Nebula's values " + at);
            }
            try
            {
                Sync.Import(RoundTrip(Preview(4242).WithFinal(true)));
                Sync.RestoreDescriptor(lobby);
                Check(Sync.TryClientSelection(lobby, out _) && lobby.galaxySeed == 4242 && lobby.starNameLCID == 1033, "settings adopted");
                lobby.galaxyAlgo = P2Contract.CustomGalaxyAlgorithm; // what the expanded selection writes

                Sync.Import(NoWorld.WithFinal(true));
                Sync.RestoreDescriptor(lobby);
                Original("after none");
                Check(Sync.ResolveClientDescriptor(lobby, GenerationContext.NewGame, P2Contract.DescriptorIsCustom(lobby)), "none starts vanilla");

                Sync.Import(RoundTrip(Sync.FromContract(contract).WithFinal(true)));
                Sync.RestoreDescriptor(lobby);
                Check(Sync.ResolveClientDescriptor(lobby, GenerationContext.Preview, false) && lobby.galaxySeed == contract.Input.Seed &&
                    lobby.starCount == contract.Input.RequestedStarCount && lobby.galaxyAlgo == contract.Input.AlgorithmVersion,
                    "the contract fills the descriptor it was adopted into before");

                Sync.Import(RoundTrip(Preview(5).WithFinal(true)));
                Sync.RestoreDescriptor(lobby);
                Original("after settings again");
                Check(Sync.TryClientSelection(lobby, out _) && lobby.galaxySeed == 5, "the next settings");

                GameDesc fresh = Marked(20200403);
                Sync.Import(RoundTrip(Sync.FromContract(contract).WithFinal(true)));
                Check(Sync.ResolveClientDescriptor(fresh, GenerationContext.Preview, false) && fresh.galaxyAlgo == 20200403,
                    "the menu's own preview stays vanilla");
                Sync.TrackLobby(fresh);
                Check(Sync.ResolveClientDescriptor(fresh, GenerationContext.Preview, false) && fresh.galaxyAlgo == contract.Input.AlgorithmVersion,
                    "a redraw tracks the lobby descriptor");
            }
            finally { Sync.Clear(); }
        }

        private static void NotFinalRefused()
        {
            P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            foreach (Sync.HostWorld world in new[] { Preview(1), NoWorld, RoundTrip(Sync.FromContract(contract)) })
            {
                try
                {
                    Sync.Import(world.WithFinal(false));
                    bool refused = false;
                    try { Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.NewGame, false); }
                    catch (TitanWorldsGenerationException e) { refused = e.Reason.Contains("not confirmed"); }
                    Check(refused, world.Kind + " not final");
                    Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.Preview, false);
                    Sync.Import(world.WithFinal(true));
                    Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.NewGame, false);
                }
                finally { Sync.Clear(); }
            }
            try
            {
                Sync.Import(new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "the reason" });
                try { Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.NewGame, false); throw new InvalidOperationException("accepted"); }
                catch (TitanWorldsGenerationException e) { Check(e.Reason == "the reason", "unsupported keeps its reason"); }
            }
            finally { Sync.Clear(); }
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
