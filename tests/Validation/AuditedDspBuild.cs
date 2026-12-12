using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace TitanWorlds.ValidationTests
{
    // Test fixtures are pinned independently of the plugin's more permissive runtime policy.
    internal sealed class AuditedDspBuild
    {
        internal static readonly AuditedDspBuild Baseline = new AuditedDspBuild(
            "EF314425DADE51F529F184F07BE136CD3C2660A6A81515603C7226FBE7AB1D8C",
            "4da04a9a-1afb-4478-934f-c1a2256c5347", 0x060052e5, 0x060052e6);
        internal static readonly AuditedDspBuild Build29659 = new AuditedDspBuild(
            "35475698C4F8212FB67E2345F1C4427C3E6953BE0AB3D049CD5AF61FCA6DF67C",
            "a3d02def-bb21-4a0a-8d49-f164919b9105", 0x060054fe, 0x060054ff);

        internal readonly string Sha256;
        internal readonly Guid Mvid;
        internal readonly int StarUpdateToken;
        internal readonly int StarLateToken;

        private AuditedDspBuild(string sha256, string mvid, int starUpdateToken, int starLateToken)
        {
            Sha256 = sha256;
            Mvid = new Guid(mvid);
            StarUpdateToken = starUpdateToken;
            StarLateToken = starLateToken;
        }

        internal static AuditedDspBuild Require(Module module)
        {
            using var file = File.OpenRead(module.Assembly.Location);
            return Match(Convert.ToHexString(SHA256.HashData(file)), module.ModuleVersionId);
        }

        internal static AuditedDspBuild Match(string sha256, Guid mvid)
        {
            if (sha256 == Baseline.Sha256 && mvid == Baseline.Mvid) return Baseline;
            if (sha256 == Build29659.Sha256 && mvid == Build29659.Mvid) return Build29659;
            throw new InvalidOperationException($"Unaudited DSP assembly SHA-256={sha256} MVID={mvid}.");
        }
    }
}
