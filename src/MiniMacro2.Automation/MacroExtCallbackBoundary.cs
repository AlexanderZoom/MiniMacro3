using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Automation
{
    /// <summary>Reusable cancellation-safe drain, defensive callbacks and color parsing.</summary>
    internal static class MacroExtCallbackBoundary
    {
        internal static async Task WaitForDrainAsync(Task pending, CancellationToken token)
        {
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            // Cancellation belongs to the observer, not to the host callback or
            // its drain. In particular, an already-completed drain must not win
            // a race against a cancellation requested by the owning application.
            token.ThrowIfCancellationRequested();
            if (pending.IsCompleted || !token.CanBeCanceled)
            {
                await pending.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return;
            }
            var cancelled = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
            {
                await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                // Observe the original callback drain, never the cancellation
                // sentinel. This preserves exceptions from the real drain.
                await pending.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }

        // Each subscriber receives its own copy. A malicious or buggy plugin
        // cannot change the keys seen by later subscribers or our held-key journal.
        // Preserve multicast semantics: an exception stops subsequent callbacks.
        internal static void DispatchKeyboard(Action<string[], string> handler,
            string[] keys, string action)
        {
            foreach (Delegate subscriber in handler.GetInvocationList())
                ((Action<string[], string>)subscriber)((string[])keys.Clone(), action);
        }

        internal static bool IsColor(string? color)
        {
            if (color == null || color.Length != 7 || color[0] != '#') return false;
            for (int i = 1; i < color.Length; i++)
                if (!(color[i] >= '0' && color[i] <= '9' || color[i] >= 'A' && color[i] <= 'F'
                    || color[i] >= 'a' && color[i] <= 'f')) return false;
            return true;
        }
    }
}
