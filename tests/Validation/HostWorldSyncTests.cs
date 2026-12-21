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
        internal static void Register(Action<string, Action> run)
        {
            run("nebula sync round-trips a frozen contract bit-exact", ContractRoundTrip);
            run("nebula sync keeps the build-plane schema of the host's world", BuildPlaneSchema);
            run("nebula sync round-trips previewed settings and fingerprint", SettingsRoundTrip);
            run("nebula sync keeps none and unsupported kinds", SimpleKinds);
            run("nebula sync turns a tampered or truncated payload into unsupported", BadPayloads);
            run("nebula sync consumes exactly its own bytes in every branch", ConsumesOwnBytes);
            run("nebula sync exports an oversized world as unsupported", OversizedExport);
            run("nebula lobby export needs a current preview", LobbyExport);
            run("nebula client never starts its own game", ClientNeverStarts);
            run("nebula client descriptor follows the host contract and refuses a mismatch", ClientDescriptor);
            run("nebula lobby client takes the descriptor fields of the host's preview", LobbyDescriptor);
            run("nebula client with a vanilla host skips its own profile", VanillaHost);
            run("nebula world id is stable and follows every deciding field", IdentityFields);
            run("nebula world id of none, unsupported and a contract", IdentityKinds);
            run("nebula started game accepts its own preview only", StartedFrom);
            run("nebula lobby start check starts as is or adopts the host world", StartDecision);
            run("nebula reply ids split from their text", IdsText);
            run("nebula sync version is inactive without the plugin", () => Check(Sync.Version == "inactive", "version"));
            run("nebula handshake version carries the sync format", () =>
                Check(Sync.ActiveVersion == TitanWorlds.Plugin.TitanWorldsPlugin.PluginVersion + "+sync" + Sync.FormatVersion, Sync.ActiveVersion));
        }

        private static Sync.HostWorld RoundTrip(Sync.HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, world);
                stream.Position = 0;
                using (var r = new BinaryReader(stream)) return Sync.Read(r);
            }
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
        private static GameDesc HostPreview() =>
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

        private static bool Refresh(Sync.HostWorld client, string ids) => Sync.NeedsRefresh(client, Sync.SplitIds(ids));

        private static Sync.HostWorld Adopted(byte[] world)
        {
            try
            {
                Sync.Import(world);
                return Sync.Current;
            }
            finally { Sync.Clear(); }
        }

        private static void StartedFrom()
        {
            P2Contract running = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            Sync.HostWorld current = Sync.FromContract(running);
            Sync.HostWorld p = Preview(1), q = Preview(2);
            try
            {
                Sync.Reply(current, running, out string ids, out byte[] world);
                Check(Refresh(p, ids), "no start remembered");
                Check(Sync.Identity(Adopted(world)) == Sync.Identity(current), "then the host's contract");
                NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
                settings.Seed = 1;
                FrozenNewGameSettings frozen = settings.Freeze();
                frozen.CentralPreviewFingerprint = "fp";
                Sync.NoteStart(frozen, HostPreview());
                Sync.NoteWorld(running, GenerationContext.NewGame);
                Sync.Reply(current, running, out ids, out world);
                Check(!Refresh(p, ids), "the preview it started from");
                Check(Refresh(q, ids) && Refresh(NoWorld, ids), "another preview or none");
                Check(Sync.Identity(Adopted(world)) == Sync.Identity(p), "adopts the started-from preview");
                Sync.Reply(current, SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true), out ids, out world);
                Check(Refresh(p, ids), "another game is running");
                Sync.Clear();
                Sync.Reply(current, running, out ids, out world);
                Check(Refresh(p, ids), "session ended");
                Sync.NoteStart(frozen, HostPreview());
                Sync.CancelStart();
                Sync.NoteWorld(running, GenerationContext.NewGame);
                Sync.Reply(current, running, out ids, out world);
                Check(Refresh(p, ids), "start failed");
                Sync.NoteStart(frozen, HostPreview());
                Sync.NoteWorld(running, GenerationContext.Load);
                Sync.Reply(current, running, out ids, out world);
                Check(Refresh(p, ids), "a load is not the start");
            }
            finally { Sync.Clear(); }
        }

        private static void StartDecision()
        {
            Sync.HostWorld contract = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true));
            Sync.Reply(Preview(1), null, out string lobby, out byte[] lobbyWorld);
            Sync.Reply(NoWorld, null, out string vanilla, out byte[] vanillaWorld);
            Check(!Sync.NeedsRefresh(contract, new string[0]), "a contract is final");
            Check(!Sync.NeedsRefresh(null, new string[0]), "not a client");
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
                Sync.Import(RoundTrip(Sync.FromContract(contract)));
                GameDesc desc = Marked();
                Check(Sync.ResolveClientDescriptor(desc, GenerationContext.NewGame, true), "resolved");
                Check(desc.starNameLCID == 2052 && desc.creationVersion.ToFullString() == "0.10.35.29151", "adopted");
                Check(ReferenceEquals(Sync.HostContract, Sync.Current.Contract) && Sync.HostContract != null, "contract");
                GameDesc lobby = Marked();
                lobby.starCount = 32;
                Check(Sync.ResolveClientDescriptor(lobby, GenerationContext.Preview, true) && lobby.starCount == contract.Input.RequestedStarCount,
                    "the lobby's clamped star count follows the contract");
                Check(Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.Preview, false), "unmarked lobby preview stays vanilla");
                try
                {
                    Sync.ResolveClientDescriptor(Marked(20200403), GenerationContext.NewGame, false);
                    throw new InvalidOperationException("unmarked descriptor accepted");
                }
                catch (TitanWorldsGenerationException) { }
            }
            finally { Sync.Clear(); }
            Check(!Sync.IsClient && Sync.HostContract == null, "cleared");
        }

        private static void VanillaHost()
        {
            try
            {
                Sync.Import(new Sync.HostWorld { Kind = Sync.Kind.None });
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

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
