using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Validated per-attempt settings shared by preflight and execution.</summary>
    internal sealed class RuntimeRunOptions
    {
        internal RuntimeRunOptions(int stepLimit, int randomSeed, int maxStringBytes,
            int maxLogEventsPerMinute, int maxHostOperations, TimeSpan maxRequestedWait,
            IReadOnlyList<MacroValue> entryArguments, int maxLiveBindings, int maxLiveStringBytes, bool waitForCapacity,
            TimeSpan? maxAdmissionWait, bool waitForHostCapacity, TimeSpan? maxHostAdmissionWait)
        {
            StepLimit = stepLimit;
            RandomSeed = randomSeed;
            MaxStringBytes = maxStringBytes;
            MaxLogEventsPerMinute = maxLogEventsPerMinute;
            MaxHostOperations = maxHostOperations;
            MaxRequestedWait = maxRequestedWait;
            EntryArguments = entryArguments;
            MaxLiveBindings = maxLiveBindings;
            MaxLiveStringBytes = maxLiveStringBytes;
            WaitForCapacity = waitForCapacity;
            MaxAdmissionWait = maxAdmissionWait;
            WaitForHostCapacity = waitForHostCapacity;
            MaxHostAdmissionWait = maxHostAdmissionWait;
        }
        internal bool WaitForCapacity { get; }
        internal TimeSpan? MaxAdmissionWait { get; }
        internal bool WaitForHostCapacity { get; }
        internal TimeSpan? MaxHostAdmissionWait { get; }
        internal int StepLimit { get; }
        internal int RandomSeed { get; }
        internal int MaxStringBytes { get; }
        internal int MaxLogEventsPerMinute { get; }
        internal int MaxHostOperations { get; }
        internal int MaxLiveBindings { get; }
        internal int MaxLiveStringBytes { get; }
        internal TimeSpan MaxRequestedWait { get; }
        internal IReadOnlyList<MacroValue> EntryArguments { get; }
    }
}
