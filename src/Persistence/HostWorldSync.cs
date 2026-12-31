using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using TitanWorlds.Api;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.Persistence
{
    /// <summary>
    /// What a Nebula client needs to generate the host's galaxy: the host's frozen contract (running world)
    /// or its previewed new-game settings (lobby). No Nebula types here; the TitanWorlds.Nebula plugin calls it.
    /// </summary>
    internal static class HostWorldSync
    {
        internal const int FormatVersion = 5;
        internal const int MaximumPayload = 32 * 1024 * 1024;

        internal enum Kind : byte { None = 0, Contract = 1, Settings = 2, Unsupported = 3 }

        internal sealed class HostWorld
        {
            internal Kind Kind;
            /// <summary>The host's game is loaded: this is the world its clients generate. Not part of the identity.</summary>
            internal bool Final;
            internal string Reason;
            internal string ContractJson;
            // Selects the host's save schema; a client never applies it (its factories arrive migrated).
            internal bool LegacyBuildPlane;
            internal P2Contract Contract;
            internal string SettingsJson;
            internal string PreviewFingerprint;
            /// <summary>The suns the host's census may hold (0: none); a client generates its preview with it.</summary>
            internal int CensusBudget;
            // The preview's descriptor fields that Nebula's lobby leaves at the client's own values.
            internal GenerationInput HostInput;
            internal FrozenNewGameSettings Frozen;
            internal GalaxySetupHooks.Selection Selection;

            internal HostWorld WithFinal(bool final)
            {
                var copy = (HostWorld)MemberwiseClone();
                copy.Final = final;
                return copy;
            }
        }

        /// <summary>The host's world on a client; null on the host and in single player.</summary>
        internal static HostWorld Current { get; private set; }

        internal static bool IsClient => Current != null;

        internal static bool HostLegacyBuildPlane => Current?.LegacyBuildPlane == true;

        internal static P2Contract HostContract => Current?.Kind == Kind.Contract ? Current.Contract : null;

        // ---- Nebula entry points (TitanWorlds.Nebula plugin) ----

        /// <summary>The build and sync format; Nebula's handshake needs it equal on both sides. "inactive" when this install patches nothing.</summary>
        internal static string Version => TitanWorldsPlugin.IsActive ? ActiveVersion : "inactive";

        internal static string ActiveVersion => TitanWorldsPlugin.PluginVersion + "+sync" + FormatVersion;

        internal static void Export(BinaryWriter w, bool final)
        {
            HostWorld world = CurrentExport(final);
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_EXPORT kind=" + world.Kind);
            Write(w, world);
        }

        private static HostWorld CurrentExport(bool final)
        {
            try
            {
                return (TitanWorldsPlugin.IsActive ? Capture() : new HostWorld { Kind = Kind.None }).WithFinal(final);
            }
            catch (Exception e)
            {
                // The host must still answer the join; the client reports why it cannot follow.
                TitanWorldsPlugin.SafeLogError("TW_NEBULA_EXPORT_FAILED " + e);
                return Unsupported("the host could not export its Titan Worlds world (" + e.GetType().Name + ")").WithFinal(final);
            }
        }

        internal static void Import(BinaryReader r) => Import(Read(r));

        // ---- host ----

        internal static HostWorld Capture() => Capture(DSPGame.GameDesc);

        /// <summary>What the host is, or is about to be, running; the preview it started from is a separate id.</summary>
        internal static HostWorld Capture(GameDesc startDescriptor)
        {
            // The start window: the panel forgot its preview and the new galaxy is not registered yet.
            if (PendingStart(startDescriptor) is HostWorld pending) return pending;
            GameData data = GameMain.data;
            GalaxyData galaxy = data?.galaxy;
            if (galaxy != null)
            {
                if (VirtualAnchorRuntime.HasRegisteredWorld(galaxy))
                    return Unsupported("the experimental virtual anchor is not synchronized to Nebula clients");
                if (P2Runtime.ContractFor(galaxy) is P2Contract contract)
                    return FromContract(contract, LegacyBeltPlane.HasScaledFactory(data));
                if (P2Contract.DescriptorIsCustom(data.gameDesc))
                    return Unsupported("the Titan Worlds world has no frozen contract in this session");
                if (StartedFor(galaxy) is HostWorld started) return started;
            }
            return CaptureLobby(GalaxySetupHooks.PreviewedSetup());
        }

        internal static HostWorld CaptureLobby(GalaxySetupHooks.Setup previewed)
        {
            return previewed == null ? new HostWorld { Kind = Kind.None } : FromSettings(previewed.Previewed, previewed.PreviewDescriptor);
        }

        /// <summary>The sidecar document of this world, with the build-plane schema the host would save it under.</summary>
        internal static HostWorld FromContract(P2Contract contract, bool scaledFactory = false) =>
            contract.Upgrades != null ? Unsupported("upgraded galaxies are single-player only") : new HostWorld
        { Kind = Kind.Contract, ContractJson = SaveMetadataStore.WorldJson(contract, TitanWorldsPlugin.PluginVersion, scaledFactory) };

        internal static HostWorld FromSettings(FrozenNewGameSettings frozen, GameDesc previewDescriptor)
        {
            if (frozen.VirtualAnchor || frozen.RequiresMovingStars)
                return Unsupported("the previewed Titan Worlds design is not synchronized to Nebula clients");
            var settings = new NewGameSettings
            {
                Mode = frozen.Mode, Expanded = frozen.Expanded, AstrophysicalRules = frozen.UsesAstrophysicalRules,
                Seed = frozen.Seed, StarCount = frozen.StarCount, Layout = frozen.CopyLayout(), Master = frozen.CopyMaster(),
                Edits = frozen.CopyEdits()
            };
            return new HostWorld
            {
                Kind = Kind.Settings, SettingsJson = UserProfileJson.Serialize(settings),
                PreviewFingerprint = frozen.CentralPreviewFingerprint ?? "",
                CensusBudget = P2Runtime.CensusBudgetFor(frozen),
                HostInput = VanillaSnapshotAdapter.CaptureInput(previewDescriptor)
            };
        }

        private static HostWorld Unsupported(string reason) => new HostWorld { Kind = Kind.Unsupported, Reason = reason };

        /// <summary>One length-prefixed blob, so a reader consumes exactly TitanWorlds' bytes whatever it understands.</summary>
        internal static void Write(BinaryWriter w, HostWorld world) => Write(w, world, MaximumPayload);

        internal static void Write(BinaryWriter w, HostWorld world, int maximum)
        {
            byte[] blob = Encode(world);
            if (blob.Length > maximum)
                blob = Encode(Unsupported("the host's Titan Worlds world is too large to synchronize").WithFinal(world.Final));
            w.Write(blob.Length);
            w.Write(blob);
        }

        private static byte[] Encode(HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true))
                {
                    w.Write(FormatVersion);
                    w.Write((byte)world.Kind);
                    w.Write(world.Final);
                    switch (world.Kind)
                    {
                        case Kind.Contract: w.Write(world.ContractJson); break;
                        case Kind.Settings:
                            w.Write(world.SettingsJson);
                            w.Write(world.PreviewFingerprint ?? "");
                            w.Write(world.CensusBudget);
                            w.Write(world.HostInput.StarNameLcid);
                            w.Write(world.HostInput.PlayerProto);
                            w.Write(world.HostInput.CreationVersion ?? "");
                            break;
                        case Kind.Unsupported: w.Write(world.Reason ?? ""); break;
                    }
                }
                return stream.ToArray();
            }
        }

        /// <summary>Read a payload; a malformed or unverifiable one becomes Unsupported with the reason, never an exception.</summary>
        internal static HostWorld Read(BinaryReader r)
        {
            byte[] blob;
            try
            {
                int length = r.ReadInt32();
                if (length < 0) return Unsupported("the host's world data has an invalid length");
                if (length > MaximumPayload)
                {
                    Skip(r, length);
                    return Unsupported("the host's world data is too large");
                }
                blob = r.ReadBytes(length);
                if (blob.Length != length) return Unsupported("the host's world data is truncated");
            }
            catch (Exception e)
            {
                return Unsupported("the host's world data is unreadable (" + e.GetType().Name + ")");
            }
            try
            {
                using (var inner = new BinaryReader(new MemoryStream(blob)))
                    return Decode(inner);
            }
            catch (Exception e)
            {
                return Unsupported("the host's world data is invalid (" + e.GetType().Name + ": " + e.Message + ")");
            }
        }

        // Drains an oversized blob in chunks, so the reader still ends on the next mod's bytes.
        private static void Skip(BinaryReader r, int length)
        {
            var buffer = new byte[64 * 1024];
            while (length > 0)
            {
                int read = r.Read(buffer, 0, Math.Min(buffer.Length, length));
                if (read <= 0) return;
                length -= read;
            }
        }

        private static HostWorld Decode(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version != FormatVersion) return Unsupported("unsupported sync format " + version);
            var kind = (Kind)r.ReadByte();
            if (!Enum.IsDefined(typeof(Kind), kind)) return Unsupported("unknown sync kind " + (int)kind);
            bool final = r.ReadBoolean();
            switch (kind)
            {
                case Kind.Unsupported: return Unsupported(r.ReadString()).WithFinal(final);
                case Kind.Contract: return ParseContract(r.ReadString()).WithFinal(final);
                case Kind.Settings:
                    return ParseSettings(r.ReadString(), r.ReadString(), r.ReadInt32(), new GenerationInput
                        { StarNameLcid = r.ReadInt32(), PlayerProto = r.ReadInt32(), CreationVersion = r.ReadString() }).WithFinal(final);
                default: return new HostWorld { Kind = Kind.None, Final = final };
            }
        }

        private static HostWorld ParseContract(string json)
        {
            JsonValue doc = JsonValue.Parse(json);
            if (doc.Get("schema").AsString() != SaveMetadataStore.SchemaName)
                return Unsupported("unsupported contract schema");
            int schema = doc.Get("schemaVersion").AsInt();
            if (!SaveMetadataStore.IsSupportedSchema(schema))
                return Unsupported("unsupported contract schema version " + schema);
            P2Contract contract = SaveMetadataStore.ReadContract(doc, out string error);
            return error != null ? Unsupported(error) : new HostWorld
            { Kind = Kind.Contract, ContractJson = json, Contract = contract, LegacyBuildPlane = SaveMetadataStore.IsLegacyBuildPlane(schema) };
        }

        /// <summary>Why no host could send this census budget for this many systems, or null: 0 (no provider) or a capacity that allows them.</summary>
        internal static string BudgetReason(int budget, int systems)
        {
            if (budget == 0) return null;
            if (budget < StarCapacity.Default || budget > StarCapacity.Ceiling)
                return "the host's census budget " + budget + " is not a star capacity from " + StarCapacity.Default + " to " + StarCapacity.Ceiling;
            int most = NewGameSettings.MaxStarCountFor(budget);
            return systems <= most ? null : "the host's census budget " + budget + " allows " + most + " systems, not " + systems;
        }

        private static HostWorld ParseSettings(string json, string fingerprint, int budget, GenerationInput hostInput)
        {
            NewGameSettings settings = UserProfileJson.ParseLobby(json, out string capacityError);
            if (capacityError != null) return Unsupported(capacityError);
            if (BudgetReason(budget, settings.StarCount) is string badBudget) return Unsupported(badBudget);
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = fingerprint.Length == 0 ? null : fingerprint;
            frozen.CensusBudget = budget;
            return new HostWorld
            {
                Kind = Kind.Settings, SettingsJson = json, PreviewFingerprint = fingerprint, CensusBudget = budget,
                HostInput = hostInput, Frozen = frozen
            };
        }

        // ---- world identity ----

        // The start the host's panel is dispatching, keyed by its descriptor; then the world that start produced.
        private static HostWorld _startingWorld;
        private static GameDesc _startDescriptor;
        private static HostWorld _startedWorld;
        private static WeakReference _startedGalaxy;

        /// <summary>What a client holding this world generates: equal ids, equal galaxy (settings, census budget and descriptor fields).</summary>
        internal static string Identity(HostWorld world)
        {
            switch (world.Kind)
            {
                case Kind.Settings:
                    return Hash(world.SettingsJson, world.PreviewFingerprint, world.CensusBudget.ToString(),
                        world.HostInput.StarNameLcid.ToString(), world.HostInput.PlayerProto.ToString(), world.HostInput.CreationVersion);
                case Kind.Contract: return "contract:" + Hash(world.ContractJson);
                case Kind.Unsupported: return "unsupported";
                default: return "none";
            }
        }

        private static string Hash(params string[] parts)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new UTF8Encoding(false), true))
                    foreach (string part in parts) w.Write(part ?? "");
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "");
            }
        }

        /// <summary>The host is about to start a new game from this preview, with this descriptor.</summary>
        internal static void NoteStart(FrozenNewGameSettings settings, GameDesc previewDescriptor)
        {
            _startingWorld = FromSettings(settings, previewDescriptor);
            _startDescriptor = previewDescriptor;
        }

        /// <summary>The start of this descriptor failed or was cancelled.</summary>
        internal static void CancelStart(GameDesc descriptor)
        {
            if (!ReferenceEquals(_startDescriptor, descriptor)) return;
            _startingWorld = null;
            _startDescriptor = null;
        }

        /// <summary>The start's world while its game is being created, else null.</summary>
        internal static HostWorld PendingStart(GameDesc current) =>
            _startingWorld != null && current != null && ReferenceEquals(current, _startDescriptor) ? _startingWorld : null;

        /// <summary>
        /// A new game's galaxy exists. When it came from the recorded start, remember that start's world (expanded
        /// or not) for as long as the galaxy runs; a load drops a pending start.
        /// </summary>
        internal static void NoteWorld(GameDesc descriptor, object galaxy, string context)
        {
            if (context == GenerationContext.Load) _startingWorld = null;
            if (context != GenerationContext.NewGame || _startingWorld == null || !ReferenceEquals(descriptor, _startDescriptor)) return;
            _startedWorld = _startingWorld;
            _startedGalaxy = new WeakReference(galaxy);
            _startingWorld = null;
            _startDescriptor = null;
        }

        /// <summary>The start the running galaxy came from, else null.</summary>
        internal static HostWorld StartedFor(object galaxy) =>
            _startedWorld != null && galaxy != null && ReferenceEquals(_startedGalaxy?.Target, galaxy) ? _startedWorld : null;

        /// <summary>
        /// A lobby client's answer: the ids it may hold and still start (the host's world, and the preview the
        /// running game came from) and the host's world as Write produces it.
        /// </summary>
        internal static void Reply(bool final, out string ids, out byte[] world)
        {
            object galaxy = GameMain.data?.galaxy;
            Reply(CurrentExport(final), StartedFor(galaxy), out ids, out world);
        }

        internal static void Reply(HostWorld current, HostWorld started, out string ids, out byte[] world)
        {
            var list = new List<string> { Identity(current) };
            if (started != null && !list.Contains(Identity(started))) list.Add(Identity(started));
            ids = string.Join(";", list);
            world = Encoded(current);
        }

        internal static string[] SplitIds(string joined) =>
            string.IsNullOrEmpty(joined) ? new string[0] : joined.Split(';');

        /// <summary>True when the client's world is not one the host accepts: its galaxy is not the host's.</summary>
        internal static bool GalaxyChanged(HostWorld imported, IEnumerable<string> hostIds)
        {
            if (imported == null) return false;
            string id = Identity(imported);
            foreach (string host in hostIds)
                if (host == id) return false;
            return true;
        }

        private static byte[] Encoded(HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new UTF8Encoding(false), true)) Write(w, world);
                return stream.ToArray();
            }
        }

        // ---- client ----

        /// <summary>Decode a world the host sent in a reply.</summary>
        internal static HostWorld Parse(byte[] world)
        {
            using (var r = new BinaryReader(new MemoryStream(world ?? new byte[0])))
                return Read(r);
        }

        /// <summary>
        /// Adopt the host's world. A contract this install cannot adopt becomes unsupported with the reason,
        /// so nothing starts that would fail after the host paused for the join.
        /// </summary>
        internal static void Import(HostWorld world)
        {
            if (world.Kind == Kind.Contract)
            {
                try
                {
                    if (world.Contract.Upgrades != null)
                        throw new TitanWorldsGenerationException("Nebula", "upgrades", "Upgraded galaxies are single-player only.");
                    P2Runtime.RequireAdoptable(world.Contract);
                }
                catch (TitanWorldsGenerationException e) { world = Unsupported(e.Reason).WithFinal(world.Final); }
            }
            else if (world.Kind == Kind.Settings && world.Frozen != null)
            {
                try { P2Runtime.RequireAdoptableSettings(world.Frozen); }
                catch (TitanWorldsGenerationException e) { world = Unsupported(e.Reason).WithFinal(world.Final); }
            }
            Current = world;
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_IMPORT kind=" + world.Kind + " final=" + world.Final +
                (world.Kind == Kind.Unsupported ? " reason=" + world.Reason : ""));
            if (world.Kind == Kind.Unsupported)
                TitanWorldsRuntime.Enqueue("Titan Worlds cannot join this Nebula game: " + world.Reason + ".");
        }

        internal static void Clear()
        {
            Current = null;
            _startingWorld = null;
            _startDescriptor = null;
            _startedWorld = null;
            _startedGalaxy = null;
        }

        // ---- lobby descriptor ----

        // Nebula's values of a descriptor before the first adoption; every later resolve starts from them.
        private sealed class Original
        {
            internal int Algo, Seed, StarCount, StarNameLcid, PlayerProto;
            internal string Version;
        }

        private static readonly ConditionalWeakTable<GameDesc, Original> Originals = new ConditionalWeakTable<GameDesc, Original>();

        /// <summary>Put Nebula's own values back, so the previous world's adoption leaves nothing in the descriptor.</summary>
        internal static void RestoreDescriptor(GameDesc desc)
        {
            if (desc == null || !Originals.TryGetValue(desc, out Original o)) return;
            desc.galaxyAlgo = o.Algo;
            desc.galaxySeed = o.Seed;
            desc.starCount = o.StarCount;
            desc.starNameLCID = o.StarNameLcid;
            desc.playerProto = o.PlayerProto;
            desc.creationVersion = ParseVersion(o.Version ?? "");
        }

        /// <summary>Mark this descriptor as the lobby's, so a contract preview adopts into it.</summary>
        internal static void TrackLobby(GameDesc desc) =>
            Originals.GetValue(desc, d => new Original
            {
                Algo = d.galaxyAlgo, Seed = d.galaxySeed, StarCount = d.starCount, StarNameLcid = d.starNameLCID,
                PlayerProto = d.playerProto, Version = d.creationVersion.ToFullString()
            });

        private static void Adopt(GameDesc desc, int seed, int starCount, GenerationInput host, int? algo = null)
        {
            TrackLobby(desc);
            desc.galaxySeed = seed;
            desc.starCount = starCount;
            if (algo.HasValue) desc.galaxyAlgo = algo.Value;
            // Nebula's SetForNewGame leaves these three at its own values (star names at 0, where the host's galaxy
            // screen sets its language); the host's decide the galaxy (creationVersion.Build selects a StarGen branch).
            desc.starNameLCID = host.StarNameLcid;
            desc.playerProto = host.PlayerProto;
            desc.creationVersion = ParseVersion(host.CreationVersion ?? "");
        }

        private static global::Version ParseVersion(string text)
        {
            var version = new global::Version();
            version.FromFullString(text);
            return version;
        }

        /// <summary>
        /// Called before the client's descriptor is captured. True when the host's world fully decides the
        /// generation (the caller must skip the client's own profile).
        /// </summary>
        internal static bool ResolveClientDescriptor(GameDesc desc, string context, bool marked)
        {
            HostWorld world = Current;
            if (world == null) return false;
            if (world.Kind != Kind.Unsupported && context == GenerationContext.NewGame && !world.Final)
                throw new TitanWorldsGenerationException("Nebula", "hostWorld",
                    "the host's world was not confirmed after its game started. Leave the lobby and join again.");
            switch (world.Kind)
            {
                case Kind.Settings:
                    return false;
                case Kind.Contract:
                    // The menu's own preview descriptor stays vanilla; the lobby's and the started one follow the contract.
                    if (!marked && context != GenerationContext.NewGame && !Originals.TryGetValue(desc, out _)) return true;
                    GenerationInput input = world.Contract.Input;
                    // The lobby's star slider also clamps the count to its own range (32 and up), below Titan Worlds' 20.
                    Adopt(desc, input.Seed, input.RequestedStarCount, input, input.AlgorithmVersion);
                    return true;
                case Kind.Unsupported:
                    if (context == GenerationContext.NewGame)
                        throw new TitanWorldsGenerationException("Nebula", "hostWorld", world.Reason);
                    return true;
                default:
                    if (marked)
                        throw new TitanWorldsGenerationException("Nebula", "gameDesc.galaxyAlgo",
                            "the descriptor is a Titan Worlds world but the host sent no Titan Worlds data.");
                    return true;
            }
        }

        /// <summary>The previewed host settings as the selection of this descriptor (lobby path).</summary>
        internal static bool TryClientSelection(GameDesc desc, out GalaxySetupHooks.Selection selection)
        {
            selection = null;
            HostWorld world = Current;
            if (world?.Kind != Kind.Settings) return false;
            // The lobby descriptor carries the host's menu seed; the host's Titan Worlds seed replaces it at its start.
            Adopt(desc, world.Frozen.Seed, world.Frozen.StarCount, world.HostInput);
            selection = world.Selection ?? (world.Selection = new GalaxySetupHooks.Selection(world.Frozen));
            return true;
        }
    }
}
