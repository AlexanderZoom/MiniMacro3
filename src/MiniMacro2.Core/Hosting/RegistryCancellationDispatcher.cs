using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Fan out cooperative cancellation without executing host token registrations
    /// on the maintenance caller thread or under the registry lock.
    /// </summary>
    internal static class RegistryCancellationDispatcher
    {
        internal static async Task<bool> RequestAllAsync(RegistrySessionLease[] sessions,
            CancellationToken waitToken)
        {
            if (sessions.Length == 0) return true;
            var requests = sessions.Select(session => Task.Run(() =>
            {
                try { session.RequestCancellation(); return true; }
                catch (Exception) { return false; }
            })).ToArray();
            var allRequests = Task.WhenAll(requests);
            // Cancelling this wait never cancels host callbacks or grants unload
            // permission. Active session leases continue to block catalog writes.
            await ProviderMaintenanceGate.WaitForQuiescenceAsync(allRequests, waitToken)
                .ConfigureAwait(false);
            return (await allRequests.ConfigureAwait(false)).All(succeeded => succeeded);
        }
    }
}
