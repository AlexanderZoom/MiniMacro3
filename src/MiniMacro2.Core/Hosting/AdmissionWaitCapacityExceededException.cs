using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Too many pending opt-in capacity waits were registered.</summary>
    internal sealed class AdmissionWaitCapacityExceededException : InvalidOperationException
    {
        internal AdmissionWaitCapacityExceededException()
            : base("The registry admission wait queue limit has been reached") { }
    }
}
