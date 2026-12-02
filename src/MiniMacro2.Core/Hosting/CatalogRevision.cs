using System;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Opaque, registry-specific revision of a command catalog. Unlike a metadata
    /// fingerprint, it also changes when callbacks are replaced without a version bump.
    /// A revision from another registry never matches, even for identical exports.
    /// </summary>
    public readonly struct CatalogRevision : IEquatable<CatalogRevision>
    {
        private readonly Guid _registryId;
        private readonly long _generation;

        internal CatalogRevision(Guid registryId, long generation)
        {
            _registryId = registryId;
            _generation = generation;
        }

        internal bool Matches(Guid registryId, long generation)
            => _registryId != Guid.Empty && _registryId == registryId && _generation == generation;

        public bool Equals(CatalogRevision other)
            => _registryId == other._registryId && _generation == other._generation;

        public override bool Equals(object? obj) => obj is CatalogRevision other && Equals(other);
        public override int GetHashCode()
        {
            unchecked { return (_registryId.GetHashCode() * 397) ^ _generation.GetHashCode(); }
        }
        public static bool operator ==(CatalogRevision left, CatalogRevision right) => left.Equals(right);
        public static bool operator !=(CatalogRevision left, CatalogRevision right) => !left.Equals(right);
    }
}
