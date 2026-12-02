using System;
using System.Diagnostics;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>One session's monotonic clock, shared by polling and rate limits.</summary>
    internal sealed class ExecutionClock
    {
        private readonly IMonotonicClock? _hostClock;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private TimeSpan _last;

        internal ExecutionClock(IExecutionHost host) { _hostClock = host as IMonotonicClock; }

        internal TimeSpan Read(SourceSpan span)
        {
            TimeSpan now;
            try { now = _hostClock?.MonotonicTime ?? _elapsed.Elapsed; }
            catch (Exception) { throw new MacroFault("MM2-E-CLOCK", "Host monotonic clock failed", span); }
            if (now < TimeSpan.Zero || now < _last)
                throw new MacroFault("MM2-E-CLOCK", "Host monotonic clock moved backwards", span);
            _last = now;
            return now;
        }
    }
}
