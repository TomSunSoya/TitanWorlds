using System;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Owns the temporary descriptor until the native goal callback dispatches it.</summary>
    internal sealed class GoalDescriptorHandoff<T> where T : class
    {
        internal GoalDescriptorHandoff(T original, T descriptor)
        {
            Original = original;
            Descriptor = descriptor;
        }

        internal T Original { get; }
        internal T Descriptor { get; }
        internal bool Dispatched { get; private set; }

        internal bool TryDispatch(T current)
        {
            if (Dispatched || !ReferenceEquals(current, Descriptor)) return false;
            Dispatched = true;
            return true;
        }

        internal void DispatchFailed() { Dispatched = false; }

        internal T Restore(T current) => ReferenceEquals(current, Descriptor) ? Original : current;
    }
}
