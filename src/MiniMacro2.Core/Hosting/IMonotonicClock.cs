using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Optional trusted host clock for deterministic virtual-time tests.
    /// Time must be nonnegative and never move backwards during a run.
    /// Production hosts can omit this contract and use Stopwatch time.
    /// </summary>
    public interface IMonotonicClock
    {
        TimeSpan MonotonicTime { get; }
    }
}
