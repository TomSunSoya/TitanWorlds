namespace TitanWorlds.Persistence
{
    /// <summary>
    /// A Nebula lobby client's Start: one check with the host, then at most one start. No Nebula types here;
    /// the TitanWorlds.Nebula plugin sends the packets and acts on the result. Time is in seconds.
    /// </summary>
    internal sealed class LobbyStart
    {
        /// <summary>A lost reply frees the button after this long.</summary>
        internal const double CheckTimeout = 10;

        /// <summary>After a start, presses are ignored this long unless the selector closes first.</summary>
        internal const double StartHold = 5;

        internal const string NotFinalMessage = "The host is still starting its game. Press Start again in a moment.";
        internal const string ChangedMessage = "The host's galaxy changed. Press Start again to join it.";

        internal enum Phase { Idle, Checking, Starting }

        internal enum Outcome { Ignored, NotFinal, Changed, Unstartable, Start }

        // Never reset: a reply from an earlier check or session can then never match.
        private static int _lastId;

        private Phase _phase;
        private double _since;
        private int _pendingId;

        internal Phase Current => _phase;

        /// <summary>The id of the check the last true Press asked for; its request carries it.</summary>
        internal int PendingId => _pendingId;

        /// <summary>True when the caller must send a check; false when this press is ignored.</summary>
        internal bool Press(double now)
        {
            double hold = _phase == Phase.Checking ? CheckTimeout : StartHold;
            if (_phase != Phase.Idle && now - _since < hold) return false;
            _phase = Phase.Checking;
            _since = now;
            _pendingId = ++_lastId;
            return true;
        }

        /// <summary>The host's answer to check <paramref name="id"/>: imports its world when final and decides what the client does next.</summary>
        internal Outcome Reply(int id, string ids, byte[] world, double now)
        {
            if (_phase != Phase.Checking || id != _pendingId) return Outcome.Ignored;
            HostWorldSync.HostWorld host = HostWorldSync.Parse(world);
            if (!host.Final)
            {
                _phase = Phase.Idle;
                return Outcome.NotFinal;
            }
            bool changed = HostWorldSync.GalaxyChanged(HostWorldSync.Current, HostWorldSync.SplitIds(ids));
            HostWorldSync.Import(host);
            if (HostWorldSync.Current.Kind == HostWorldSync.Kind.Unsupported)
            {
                _phase = Phase.Idle;
                return Outcome.Unstartable;
            }
            if (changed)
            {
                _phase = Phase.Idle;
                return Outcome.Changed;
            }
            _phase = Phase.Starting;
            _since = now;
            return Outcome.Start;
        }

        /// <summary>The selector closed or the session ended.</summary>
        internal void Reset() => _phase = Phase.Idle;

        internal static string Message(Outcome outcome) =>
            outcome == Outcome.NotFinal ? NotFinalMessage : outcome == Outcome.Changed ? ChangedMessage : null;
    }
}
