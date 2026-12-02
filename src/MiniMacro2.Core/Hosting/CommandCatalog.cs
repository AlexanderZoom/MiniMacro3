using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MiniMacro2.Core.Hosting
{
    public sealed class CommandCatalog
    {
        private readonly Dictionary<string, CommandDescriptor> _commands;
        private readonly IReadOnlyList<CommandDescriptor> _publicCommands;
        private readonly IReadOnlyList<CatalogProviderInfo> _providers;
        internal CommandCatalog(IEnumerable<CommandDescriptor> commands, Guid registryId, long generation)
        {
            RegistryId = registryId;
            Generation = generation;
            _commands = commands.ToDictionary(c => c.SourceName, StringComparer.Ordinal);
            // Use one deterministic ordering for the exported inventory and
            // fingerprint, without sorting the entire catalog twice.
            var ordered = _commands.Values.OrderBy(c => c.SourceName, StringComparer.Ordinal).ToArray();
            _publicCommands = Array.AsReadOnly(ordered);
            _providers = ProviderCatalogView.Create(ordered);
            string identity = string.Join("\n", ordered.Select(c => c.Identity));
            using (var sha = SHA256.Create())
                Fingerprint = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
        }
        // Fingerprint is portable contract metadata; identity and generation also guard callbacks.
        internal Guid RegistryId { get; }
        internal long Generation { get; }
        public string Fingerprint { get; }
        /// <summary>Opaque revision for optimistic host-owned catalog transactions.</summary>
        public CatalogRevision Revision => new CatalogRevision(RegistryId, Generation);
        public IReadOnlyList<CommandDescriptor> Commands => _publicCommands;
        /// <summary>Stable, callback-free provider/export inventory for host editors.</summary>
        public IReadOnlyList<CatalogProviderInfo> Providers => _providers;
        public bool TryGet(string sourceName, out CommandDescriptor descriptor)
        {
            if (_commands.TryGetValue(sourceName, out var value)) { descriptor = value; return true; }
            descriptor = null!;
            return false;
        }
    }
}
