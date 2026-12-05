using System.Collections.Generic;
using System.Threading;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Nestable, thread-local call context. Vanilla generation normally runs on the
    /// main thread; the context is recorded so a failure can be attributed to the
    /// preview, new-game or save-load entry instead of being a mystery error.
    /// </summary>
    public static class GenerationContext
    {
        public const string Preview = "Preview";
        public const string NewGame = "NewGame";
        public const string Load = "Load";
        public const string Vanilla = "Vanilla";

        internal static bool PublishesActiveWorld(string context) =>
            context == NewGame || context == Load;

        [System.ThreadStatic]
        private static List<(int Token, string Context, object Descriptor, bool Claimed)> _stack;

        private static int _nextToken;

        public static string Current
        {
            get
            {
                var stack = _stack;
                return stack == null || stack.Count == 0 ? Vanilla : stack[stack.Count - 1].Context;
            }
        }

        public static int Push(string context) => Push(context, null);

        internal static int Push(string context, object descriptor)
        {
            if (_stack == null)
            {
                _stack = new List<(int Token, string Context, object Descriptor, bool Claimed)>(4);
            }
            int token = Interlocked.Increment(ref _nextToken);
            // Harmony passes the default state of zero when a prefix did not push a scope.
            if (token == 0) token = Interlocked.Increment(ref _nextToken);
            _stack.Add((token, context, descriptor, false));
            return token;
        }

        internal static string TakeForGeneration(object descriptor)
        {
            var stack = _stack;
            if (stack == null || stack.Count == 0) return Vanilla;
            int last = stack.Count - 1;
            var frame = stack[last];
            if (!PublishesActiveWorld(frame.Context)) return frame.Context;
            if (frame.Claimed || frame.Descriptor == null || !ReferenceEquals(frame.Descriptor, descriptor)) return Vanilla;
            frame.Claimed = true;
            stack[last] = frame;
            return frame.Context;
        }

        public static void Pop(int token)
        {
            var stack = _stack;
            // A token closes only its own active, innermost scope on this thread.
            // Ignoring an invalid token keeps finalizers from replacing a generation error.
            if (stack != null && stack.Count > 0 && stack[stack.Count - 1].Token == token)
                stack.RemoveAt(stack.Count - 1);
        }
    }
}
