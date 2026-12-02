using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Optional wall-clock source for calendar functions. The returned offset is
    /// the host-selected time zone for this execution. Hosts that do not implement
    /// this interface use UTC without changing the mandatory IExecutionHost contract.
    /// </summary>
    public interface IWallClock
    {
        DateTimeOffset CurrentTime { get; }
    }
}
