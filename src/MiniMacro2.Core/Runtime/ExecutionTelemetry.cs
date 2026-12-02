using System;
using System.Collections.Generic;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Internal per-run collector; never records arguments, values or host exception messages.</summary>
    internal sealed class ExecutionTelemetry
    {
        internal const int MaxEvents = 256;
        private readonly List<MacroTraceEvent> _events = new List<MacroTraceEvent>();
        private readonly bool _captureTrace;
        internal ExecutionTelemetry(bool captureTrace) { _captureTrace = captureTrace; }
        internal MacroRunUsage Usage { get; private set; } = new MacroRunUsage(0, 0, TimeSpan.Zero);
        internal bool Truncated { get; private set; }
        internal void Record(string kind, SourceSpan? span = null, string? providerId = null,
            string? commandId = null)
        {
            if (!_captureTrace) return;
            if (_events.Count == MaxEvents) { Truncated = true; return; }
            _events.Add(new MacroTraceEvent(kind, span, providerId, commandId));
        }
        internal void SetUsage(int steps, int hostOperations, TimeSpan requestedWait,
            int peakLiveBindings, long peakLiveStringBytes, int completedHostOperations,
            int actionAttempts, int functionAttempts, int waitAttempts, int logAttempts)
            => Usage = new MacroRunUsage(steps, hostOperations, requestedWait,
                peakLiveBindings, peakLiveStringBytes, completedHostOperations,
                actionAttempts, functionAttempts, waitAttempts, logAttempts);
        internal IReadOnlyList<MacroTraceEvent> Snapshot()
            => Array.AsReadOnly(_events.ToArray());
    }
}
