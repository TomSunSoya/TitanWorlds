using System;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // No Unity state. A private read can supply one stream, and can never
    // return a successful playable-world result, including on the happy path.
    internal sealed class PrivateImport
    {
        private enum Phase { Requested, Claimed, Routed, Returned, Rejected }
        private Phase phase;
        internal string Token { get; }
        internal string Path { get; }
        private readonly string nativeName;
        internal bool Returning => phase == Phase.Returned || phase == Phase.Rejected;
        internal bool Routed => phase == Phase.Routed;
        internal bool Succeeded => phase == Phase.Returned;

        internal PrivateImport(string token, string nativeName, string path)
        {
            Require(!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(nativeName) &&
                !string.IsNullOrEmpty(path) && !string.Equals(nativeName, path, StringComparison.OrdinalIgnoreCase),
                "Invalid private request.");
            Token = token;
            Path = path;
            this.nativeName = nativeName;
        }

        internal string Claim(string name, bool allowed)
        {
            if (!allowed || name != Token || phase != Phase.Requested) Reject();
            Require(phase == Phase.Requested, "This request is stale, nested or belongs to another save.");
            phase = Phase.Claimed;
            return Path;
        }

        internal string Resolve(string nativePath, bool owned)
        {
            if (!owned || phase != Phase.Claimed || !string.Equals(nativeName, nativePath, StringComparison.OrdinalIgnoreCase))
                Reject();
            Require(phase == Phase.Claimed, "Unrelated load attempted to consume the private request.");
            phase = Phase.Routed;
            return Path;
        }

        internal bool Finish(ref bool playable, bool owned, Exception error)
        {
            bool valid = Routed && owned && playable && error == null;
            playable = false;
            phase = valid ? Phase.Returned : Phase.Rejected;
            return valid;
        }

        internal void Reject() => phase = Phase.Rejected;
    }
}
