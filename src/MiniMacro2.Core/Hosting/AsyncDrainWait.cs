using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Observe a host-owned drain without cancelling or disposing the underlying
    /// session, provider or maintenance lease. Cancellation affects only the
    /// waiting caller and is checked even when the drain has already completed.
    /// </summary>
    internal static class AsyncDrainWait
    {
        internal static async Task WaitAsync(Task drained, CancellationToken cancellationToken)
        {
            if (drained == null) throw new ArgumentNullException(nameof(drained));
            cancellationToken.ThrowIfCancellationRequested();
            if (drained.IsCompleted || !cancellationToken.CanBeCanceled)
            {
                await drained.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            var cancelled = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                // If completion and cancellation race, always recheck the token.
                // Task.WhenAny alone cannot establish cancellation precedence:
                // it may select an already-completed drain first.
                Task completed = await Task.WhenAny(drained, cancelled.Task).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await completed.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }
}
