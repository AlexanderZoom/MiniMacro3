using System;
using System.Collections.Generic;
using System.Linq;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal sealed class MacroFault : Exception
    {
        internal MacroFault(string code, string message, SourceSpan span, Exception? inner = null,
            IReadOnlyList<string>? callStack = null, string? providerId = null, string? commandId = null)
            : base(message, inner)
        {
            Code = code;
            Span = span;
            CallStack = Array.AsReadOnly(callStack == null ? Array.Empty<string>() : callStack.ToArray());
            ProviderId = providerId;
            CommandId = commandId;
        }
        internal string Code { get; }
        internal SourceSpan Span { get; }
        internal IReadOnlyList<string> CallStack { get; }
        internal string? ProviderId { get; }
        internal string? CommandId { get; }

        internal MacroFault WithFrame(string frame)
            => new MacroFault(Code, Message, Span, this, CallStack.Concat(new[] { frame }).ToArray(), ProviderId, CommandId);

        internal MacroFault WithProvider(string providerId, string commandId)
            => new MacroFault(Code, Message, Span, this, CallStack, providerId, commandId);
    }

    /// <summary>Internal non-error signal used only to carry global exit across a procedure boundary.</summary>
    internal sealed class RunExitSignal : Exception
    {
    }

    public enum MacroRunStatus { Completed, Cancelled, Faulted, BudgetExceeded, CapabilityMissing, CatalogMismatch }

    public sealed class MacroRunResult
    {
        internal MacroRunResult(MacroRunStatus status, MacroValue value, string code, string message, SourceSpan? span,
            IReadOnlyList<string>? callStack = null, string? providerId = null, string? commandId = null,
            Guid runId = default, IReadOnlyList<MacroTraceEvent>? trace = null,
            bool traceTruncated = false, MacroRunUsage? usage = null)
        {
            RunId = runId;
            Status = status; Value = value; ErrorCode = code; ErrorMessage = message; Span = span;
            CallStack = Array.AsReadOnly(callStack == null ? Array.Empty<string>() : callStack.ToArray());
            ProviderId = providerId; CommandId = commandId;
            Trace = trace ?? Array.AsReadOnly(Array.Empty<MacroTraceEvent>());
            TraceTruncated = traceTruncated;
            Usage = usage ?? new MacroRunUsage(0, 0, TimeSpan.Zero);
        }
        /// <summary>Unique correlation ID assigned by MacroRuntime for each run attempt, including failures.</summary>
        public Guid RunId { get; }
        /// <summary>Immutable, opt-in, bounded trace without argument values or exception messages.</summary>
        public IReadOnlyList<MacroTraceEvent> Trace { get; }
        public bool TraceTruncated { get; }
        /// <summary>Execution counters; zero for attempts rejected before a session starts.</summary>
        public MacroRunUsage Usage { get; }
        internal MacroRunResult WithTelemetry(Guid runId, ExecutionTelemetry telemetry)
            => new MacroRunResult(Status, Value, ErrorCode, ErrorMessage, Span,
                CallStack, ProviderId, CommandId, runId, telemetry.Snapshot(),
                telemetry.Truncated, telemetry.Usage);
        public MacroRunStatus Status { get; }
        public MacroValue Value { get; }
        public string ErrorCode { get; }
        public string ErrorMessage { get; }
        public SourceSpan? Span { get; }
        public IReadOnlyList<string> CallStack { get; }
        public string? ProviderId { get; }
        public string? CommandId { get; }
    }

    internal enum FlowKind { Normal, Return, Break, Continue, Exit }

    internal sealed class Flow
    {
        internal static Flow Normal { get; } = new Flow(FlowKind.Normal, MacroValue.Unit);
        internal Flow(FlowKind kind, MacroValue value) { Kind = kind; Value = value; }
        internal FlowKind Kind { get; }
        internal MacroValue Value { get; }
    }
}
