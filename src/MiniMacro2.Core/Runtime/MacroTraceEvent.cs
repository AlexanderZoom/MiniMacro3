using System;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>One bounded, argument-free event from a single macro run.</summary>
    public sealed class MacroTraceEvent
    {
        internal MacroTraceEvent(string kind, SourceSpan? span, string? providerId, string? commandId)
        {
            Kind = kind;
            Span = span;
            ProviderId = providerId;
            CommandId = commandId;
        }
        public string Kind { get; }
        public SourceSpan? Span { get; }
        public string? ProviderId { get; }
        public string? CommandId { get; }
    }

}
