using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Concurrent execution admission was refused before host access.</summary>
    internal sealed class SessionCapacityExceededException : InvalidOperationException
    {
        internal SessionCapacityExceededException()
            : base("The host registry concurrent session limit has been reached") { }
    }
}
