using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Per-registry lifecycle generation for optimistic host-owned enumeration
    /// and prevalidated catalog plans. Every call is protected by the registry's
    /// lock, so a delayed mutation can only publish in its originating window.
    /// </summary>
    internal sealed class ProviderMutationGeneration
    {
        private long _epoch;
        internal ProviderMutationStamp Capture(long catalogGeneration)
            => new ProviderMutationStamp(catalogGeneration, _epoch);
        internal void Advance() => _epoch = checked(_epoch + 1);
        internal bool IsCurrent(ProviderMutationStamp stamp, long catalogGeneration)
            => stamp.CatalogGeneration == catalogGeneration && stamp.LifecycleEpoch == _epoch;
        internal void RequireCurrent(ProviderMutationStamp stamp, long catalogGeneration)
        {
            if (!IsCurrent(stamp, catalogGeneration))
                throw new InvalidOperationException(
                    "Provider mutation was superseded during enumeration; retry with fresh exports");
        }
    }

    internal readonly struct ProviderMutationStamp
    {
        internal ProviderMutationStamp(long catalogGeneration, long lifecycleEpoch)
        {
            CatalogGeneration = catalogGeneration;
            LifecycleEpoch = lifecycleEpoch;
        }
        internal long CatalogGeneration { get; }
        internal long LifecycleEpoch { get; }
    }
}
