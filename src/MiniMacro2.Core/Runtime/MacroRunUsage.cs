using System;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Per-run counters, including failed operations reserved before host invocation.</summary>
    public sealed class MacroRunUsage
    {
        internal MacroRunUsage(int steps, int hostOperations, TimeSpan requestedWait,
            int peakLiveBindings = 0, long peakLiveStringBytes = 0,
            int completedHostOperations = 0, int actionAttempts = 0, int functionAttempts = 0,
            int waitAttempts = 0, int logAttempts = 0)
        {
            Steps = steps;
            HostOperations = hostOperations;
            RequestedWait = requestedWait;
            PeakLiveBindings = peakLiveBindings;
            PeakLiveStringBytes = peakLiveStringBytes;
            CompletedHostOperations = completedHostOperations;
            ActionAttempts = actionAttempts;
            FunctionAttempts = functionAttempts;
            WaitAttempts = waitAttempts;
            LogAttempts = logAttempts;
        }
        public int Steps { get; }
        public int HostOperations { get; }
        /// <summary>Reserved operations whose callback returned and passed all runtime checks.</summary>
        public int CompletedHostOperations { get; }
        /// <summary>Reserved provider action attempts, including cancelled or faulted attempts.</summary>
        public int ActionAttempts { get; }
        /// <summary>Reserved provider function attempts, including cancelled or faulted attempts.</summary>
        public int FunctionAttempts { get; }
        /// <summary>Reserved host wait attempts, including cancelled or faulted attempts.</summary>
        public int WaitAttempts { get; }
        /// <summary>Reserved host log attempts, including cancelled or faulted attempts.</summary>
        public int LogAttempts { get; }
        public TimeSpan RequestedWait { get; }
        /// <summary>Peak number of simultaneously live lexical bindings.</summary>
        public int PeakLiveBindings { get; }
        /// <summary>Conservative UTF-8 byte sum across live string bindings (aliases counted).</summary>
        public long PeakLiveStringBytes { get; }
    }

}
