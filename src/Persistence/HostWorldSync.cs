using System;
using System.IO;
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
        internal const int FormatVersion = 2;
        internal const int MaximumPayload = 32 * 1024 * 1024;

        internal enum Kind : byte { None = 0, Contract = 1, Settings = 2, Unsupported = 3 }

        internal sealed class HostWorld
        {
            internal Kind Kind;
            internal string Reason;
            internal string ContractJson;
            internal bool LegacyBuildPlane;
            internal P2Contract Contract;
            internal string SettingsJson;
            internal string PreviewFingerprint;
            // The preview's descriptor fields that Nebula's lobby leaves at the client's own values.
            internal GenerationInput HostInput;
            internal FrozenNewGameSettings Frozen;
            internal GalaxySetupHooks.Selection Selection;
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

        internal static void Export(BinaryWriter w)
        {
            HostWorld world;
            try
            {
                world = TitanWorldsPlugin.IsActive ? Capture() : new HostWorld { Kind = Kind.None };
            }
            catch (Exception e)
            {
                // The host must still answer the join; the client reports why it cannot follow.
                TitanWorldsPlugin.SafeLogError("TW_NEBULA_EXPORT_FAILED " + e);
                world = Unsupported("the host could not export its Titan Worlds world (" + e.GetType().Name + ")");
            }
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_EXPORT kind=" + world.Kind);
            Write(w, world);
        }

        internal static void Import(BinaryReader r) => Import(Read(r));

        // ---- host ----

        internal static HostWorld Capture()
        {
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
            }
            return CaptureLobby(GalaxySetupHooks.PreviewedSetup());
        }

        internal static HostWorld CaptureLobby(GalaxySetupHooks.Setup previewed)
        {
            return previewed == null ? new HostWorld { Kind = Kind.None } : FromSettings(previewed.Previewed, previewed.PreviewDescriptor);
        }

        /// <summary>The sidecar document of this world, with the build-plane schema the host would save it under.</summary>
        internal static HostWorld FromContract(P2Contract contract, bool scaledFactory = false) => new HostWorld
        {
            Kind = Kind.Contract,
            ContractJson = scaledFactory
                ? SaveMetadataStore.SerializeScaledFactory(contract, "", 0, TitanWorldsPlugin.PluginVersion, false)
                : SaveMetadataStore.ToJson(contract, "", 0, TitanWorldsPlugin.PluginVersion).ToJson()
        };

        internal static HostWorld FromSettings(FrozenNewGameSettings frozen, GameDesc previewDescriptor)
        {
            if (frozen.VirtualAnchor || frozen.RequiresMovingStars)
                return Unsupported("the previewed Titan Worlds design is not synchronized to Nebula clients");
            var settings = new NewGameSettings
            {
                Mode = frozen.Mode, Expanded = frozen.Expanded, AstrophysicalRules = frozen.UsesAstrophysicalRules,
                Seed = frozen.Seed, StarCount = frozen.StarCount, Layout = frozen.CopyLayout(), Master = frozen.CopyMaster()
            };
            return new HostWorld
            {
                Kind = Kind.Settings, SettingsJson = UserProfileJson.Serialize(settings),
                PreviewFingerprint = frozen.CentralPreviewFingerprint ?? "",
                HostInput = VanillaSnapshotAdapter.CaptureInput(previewDescriptor)
            };
        }

        private static HostWorld Unsupported(string reason) => new HostWorld { Kind = Kind.Unsupported, Reason = reason };

        /// <summary>One length-prefixed blob, so a reader consumes exactly TitanWorlds' bytes whatever it understands.</summary>
        internal static void Write(BinaryWriter w, HostWorld world)
        {
            byte[] blob = Encode(world);
            if (blob.Length > MaximumPayload) blob = Encode(Unsupported("the host's Titan Worlds world is too large to synchronize"));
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
                    switch (world.Kind)
                    {
                        case Kind.Contract: w.Write(world.ContractJson); break;
                        case Kind.Settings:
                            w.Write(world.SettingsJson);
                            w.Write(world.PreviewFingerprint ?? "");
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
            switch (kind)
            {
                case Kind.None: return new HostWorld { Kind = Kind.None };
                case Kind.Unsupported: return Unsupported(r.ReadString());
                case Kind.Contract: return ParseContract(r.ReadString());
                case Kind.Settings:
                    return ParseSettings(r.ReadString(), r.ReadString(), new GenerationInput
                        { StarNameLcid = r.ReadInt32(), PlayerProto = r.ReadInt32(), CreationVersion = r.ReadString() });
                default: return Unsupported("unknown sync kind " + (int)kind);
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

        private static HostWorld ParseSettings(string json, string fingerprint, GenerationInput hostInput)
        {
            NewGameSettings settings = UserProfileJson.Parse(json);
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = fingerprint.Length == 0 ? null : fingerprint;
            return new HostWorld
            { Kind = Kind.Settings, SettingsJson = json, PreviewFingerprint = fingerprint, HostInput = hostInput, Frozen = frozen };
        }

        // ---- client ----

        internal static void Import(HostWorld world)
        {
            Current = world;
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_IMPORT kind=" + world.Kind +
                (world.Kind == Kind.Unsupported ? " reason=" + world.Reason : ""));
            if (world.Kind == Kind.Unsupported)
                TitanWorldsRuntime.Enqueue("Titan Worlds cannot join this Nebula game: " + world.Reason + ".");
        }

        internal static void Clear() => Current = null;

        /// <summary>
        /// Called before the client's descriptor is captured. True when the host's world fully decides the
        /// generation (the caller must skip the client's own profile).
        /// </summary>
        internal static bool ResolveClientDescriptor(GameDesc desc, string context, bool marked)
        {
            HostWorld world = Current;
            if (world == null) return false;
            switch (world.Kind)
            {
                case Kind.Settings:
                    return false;
                case Kind.Contract:
                    if (!marked)
                    {
                        // The lobby previews the menu's own descriptor before Nebula's packet replaces it.
                        if (context == GenerationContext.NewGame)
                            throw new TitanWorldsGenerationException("Nebula", "gameDesc.galaxyAlgo",
                                "the host runs a Titan Worlds world but its descriptor carries no Titan Worlds marker.");
                        return true;
                    }
                    // The lobby's star slider also clamps the count to its own range (32 and up), below Titan Worlds' 20.
                    desc.starCount = world.Contract.Input.RequestedStarCount;
                    AdoptHostInput(desc, world.Contract.Input);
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
            desc.galaxySeed = world.Frozen.Seed;
            desc.starCount = world.Frozen.StarCount;
            AdoptHostInput(desc, world.HostInput);
            selection = world.Selection ?? (world.Selection = new GalaxySetupHooks.Selection(world.Frozen));
            return true;
        }

        // Nebula's SetForNewGame leaves these three at its own values (star names at 0, where the host's galaxy screen
        // sets its language); the host's decide the galaxy (creationVersion.Build selects a StarGen branch).
        // Everything Nebula does send stays verified.
        private static void AdoptHostInput(GameDesc desc, GenerationInput host)
        {
            desc.starNameLCID = host.StarNameLcid;
            desc.playerProto = host.PlayerProto;
            var version = new global::Version();
            version.FromFullString(host.CreationVersion ?? "");
            desc.creationVersion = version;
        }
    }
}
