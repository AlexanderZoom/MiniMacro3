using System.Collections.Generic;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// One FIFO place in a registry's bounded admission queue. State and links
    /// are protected by CommandRegistry's lock; the completion is never awaited
    /// or continued under that lock.
    /// </summary>
    internal sealed class RegistryAdmissionWaiter
    {
        internal TaskCompletionSource<bool> Ready { get; private set; } = NewSignal();
        internal LinkedListNode<RegistryAdmissionWaiter>? Node;

        // A short maintenance window can wake this waiter, then close before
        // its continuation runs. If no slot is available after revalidation,
        // wait on a *fresh* signal instead of hot-looping on a completed Task.
        // The owning registry lock serializes this with queue Pulse/Remove.
        internal void RearmIfSignalled()
        {
            if (Ready.Task.IsCompleted) Ready = NewSignal();
        }

        private static TaskCompletionSource<bool> NewSignal()
            => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
