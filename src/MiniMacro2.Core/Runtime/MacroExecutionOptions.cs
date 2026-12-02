using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Per-run limits and entry selection. Mutable only before invocation; the
    /// runtime copies property values synchronously when RunWithOptionsAsync is called.
    /// Every limit is downward-only relative to the built-in Core defaults.
    /// </summary>
    public sealed class MacroExecutionOptions
    {
        public string? EntryName { get; set; }
        public IReadOnlyList<MacroValue>? EntryArguments { get; set; }
        public int StepLimit { get; set; } = 1_000_000;
        public int RandomSeed { get; set; } = 1;
        public TimeSpan? MaxDuration { get; set; }
        public int MaxStringBytes { get; set; } = ExecutionResourceBudget.DefaultStringBytes;
        public int MaxLogEventsPerMinute { get; set; } = ExecutionResourceBudget.DefaultLogEventsPerMinute;
        public int MaxHostOperations { get; set; } = ExecutionResourceBudget.DefaultHostOperations;
        public TimeSpan? MaxRequestedWait { get; set; }
        public int MaxLiveBindings { get; set; } = ExecutionResourceBudget.DefaultLiveBindings;
        public int MaxLiveStringBytes { get; set; } = ExecutionResourceBudget.DefaultLiveStringBytes;
        public bool CaptureTrace { get; set; }
        /// <summary>
        /// Wait asynchronously for a free registry session rather than failing
        /// immediately. Cancellation, the execution deadline, catalog updates and
        /// provider maintenance still take precedence; host callbacks are not invoked
        /// before admission. Default false preserves existing execution behavior.
        /// </summary>
        public bool WaitForCapacity { get; set; }
        /// <summary>
        /// Optional upper bound for waiting in the registry admission queue.
        /// Independent of MaxDuration: whichever expires first wins. Only valid
        /// with WaitForCapacity; maximum ten minutes. Queue expiry does not
        /// cancel any admitted host callback or consume a session slot.
        /// </summary>
        public TimeSpan? MaxAdmissionWait { get; set; }
        /// <summary>
        /// Opt in to asynchronous FIFO host-scoped admission when the execution
        /// host implements IAsyncExecutionSessionLease. Independent of registry
        /// WaitForCapacity; false preserves the legacy immediate host lease.
        /// </summary>
        public bool WaitForHostCapacity { get; set; }
        /// <summary>
        /// Optional host-only queue deadline, independent of MaxDuration and
        /// MaxAdmissionWait. Valid only with WaitForHostCapacity (maximum 10 min).
        /// </summary>
        public TimeSpan? MaxHostAdmissionWait { get; set; }

    }
}
