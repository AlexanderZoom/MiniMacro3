using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Unsafe host cleanup prevents both new sessions and certification of
    /// terminal provider shutdown until the owner verifies physical recovery.
    /// </summary>
    public sealed class HostRecoveryRequiredException : InvalidOperationException
    {
        internal HostRecoveryRequiredException()
            : base("Host cleanup recovery required before execution or provider unload") { }
    }
}
