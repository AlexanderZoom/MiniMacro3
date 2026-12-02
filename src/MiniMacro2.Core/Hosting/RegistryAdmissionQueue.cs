using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Host-owned bounded FIFO scheduler for registry session admission. All calls
    /// are made under CommandRegistry's lock. The registry, not this queue, owns
    /// active leases, catalog validity and the maintenance/quarantine decisions.
    /// </summary>
    internal sealed class RegistryAdmissionQueue
    {
        private readonly LinkedList<RegistryAdmissionWaiter> _pending =
            new LinkedList<RegistryAdmissionWaiter>();
        private readonly int _limit;
        private long _refusals;

        internal RegistryAdmissionQueue(int limit) { _limit = limit; }
        internal int Count => _pending.Count;
        internal int Limit => _limit;
        internal long Refusals => _refusals;
        internal bool IsHead(RegistryAdmissionWaiter? waiter)
            => waiter != null && ReferenceEquals(_pending.First?.Value, waiter);

        internal RegistryAdmissionWaiter Enqueue()
        {
            if (_pending.Count >= _limit)
            {
                if (_refusals < long.MaxValue) _refusals++;
                throw new AdmissionWaitCapacityExceededException();
            }
            var waiter = new RegistryAdmissionWaiter();
            waiter.Node = _pending.AddLast(waiter);
            return waiter;
        }

        internal void Remove(RegistryAdmissionWaiter waiter)
        {
            _pending.Remove(waiter.Node!);
            waiter.Node = null;
        }

        /// <summary>
        /// A slot release wakes only the oldest waiter. Security/maintenance
        /// invalidation wakes everyone so no pending macro accesses the host.
        /// </summary>
        internal void Pulse(bool stopAll, bool hasCapacity)
        {
            if (stopAll)
            {
                foreach (var waiter in _pending) waiter.Ready.TrySetResult(true);
            }
            else if (hasCapacity)
                _pending.First?.Value.Ready.TrySetResult(true);
        }
    }
}
