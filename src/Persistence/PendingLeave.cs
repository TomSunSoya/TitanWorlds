namespace TitanWorlds.Persistence
{
    /// <summary>
    /// A leave that waits a frame, bound to the session that was refused. The session is an opaque token,
    /// so no Nebula types are needed here.
    /// </summary>
    internal sealed class PendingLeave
    {
        private object _session;
        private bool _pending;

        /// <summary>The session was refused: leave it on the next Take.</summary>
        internal void Note(object session)
        {
            _session = session;
            _pending = session != null;
        }

        /// <summary>True at most once, and only while <paramref name="current"/> is still the refused session.</summary>
        internal bool Take(object current)
        {
            if (!_pending) return false;
            bool same = ReferenceEquals(current, _session);
            Clear();
            return same;
        }

        /// <summary>The session ended.</summary>
        internal void Clear()
        {
            _session = null;
            _pending = false;
        }
    }
}
