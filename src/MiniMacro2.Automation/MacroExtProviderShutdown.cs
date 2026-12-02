using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Terminal provider-unload boundary across a CommandRegistry and a MacroExt
    /// physical host. The owning application retains responsibility for DLL
    /// disposal, permissions, and recovering uncertain input before unloading.
    /// </summary>
    public static class MacroExtProviderShutdown
    {
        /// <summary>
        /// Close both admission gates before awaiting quiescence. Live macros are
        /// not cancelled. Noncooperative callbacks can keep the drain pending.
        /// </summary>
        public static Task ShutdownAsync(CommandRegistry registry, MacroExtEventHost host,
            CancellationToken cancellationToken = default)
            => ShutdownCoreAsync(registry, host, false, cancellationToken);

        /// <summary>
        /// Close both admission gates and cooperatively cancel active macros.
        /// The shutdown remains permanent if the caller stops waiting.
        /// </summary>
        public static Task ShutdownAndCancelAsync(CommandRegistry registry, MacroExtEventHost host,
            CancellationToken cancellationToken = default)
            => ShutdownCoreAsync(registry, host, true, cancellationToken);

        private static async Task ShutdownCoreAsync(CommandRegistry registry, MacroExtEventHost host,
            bool cancel, CancellationToken cancellationToken)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (host == null) throw new ArgumentNullException(nameof(host));
            // Both calls begin synchronously: admission closes before the first
            // suspension here, so a third party cannot enter an unclosed gate.
            Task catalog = cancel ? registry.ShutdownAndCancelAsync(cancellationToken)
                : registry.ShutdownAsync(cancellationToken);
            Task physical = host.ShutdownAsync(cancellationToken);
            await Task.WhenAll(catalog, physical).ConfigureAwait(false);
        }
    }
}
