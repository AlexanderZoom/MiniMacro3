using System;
using System.Collections.Generic;
using System.Linq;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Callback-free export metadata for inspectors, menus and capability review.</summary>
    public sealed class CatalogCommandInfo
    {
        internal CatalogCommandInfo(CommandDescriptor descriptor)
        {
            SourceName = descriptor.SourceName;
            CommandId = descriptor.CommandId;
            Kind = descriptor.Kind;
            MinArgs = descriptor.MinArgs;
            MaxArgs = descriptor.MaxArgs;
            Capability = descriptor.Capability;
            Capabilities = descriptor.Capabilities;
            Help = descriptor.Help;
            HasEffects = descriptor.HasEffects;
            RequiresCleanup = descriptor.RequiresCleanup;
            ResultKind = descriptor.ResultKind;
            ArgumentTypes = descriptor.ArgumentTypes == null ? null
                : Array.AsReadOnly(descriptor.ArgumentTypes.ToArray());
            RequiredHostInterfaceName = descriptor.RequiredHostInterface?.FullName ?? "";
            EditorMetadata = descriptor.EditorMetadata;
        }
        public string SourceName { get; }
        public string CommandId { get; }
        public CommandKind Kind { get; }
        public int MinArgs { get; }
        public int MaxArgs { get; }
        public string Capability { get; }
        public IReadOnlyList<string> Capabilities { get; }
        public string Help { get; }
        public bool HasEffects { get; }
        public bool RequiresCleanup { get; }
        public MacroValueKind? ResultKind { get; }
        public IReadOnlyList<MacroValueKind>? ArgumentTypes { get; }
        public string RequiredHostInterfaceName { get; }
        public CommandEditorMetadata? EditorMetadata { get; }
    }

    /// <summary>One installed provider, independently of the owning plugin assembly.</summary>
    public sealed class CatalogProviderInfo
    {
        internal CatalogProviderInfo(string id, CommandDescriptor[] exports)
        {
            ProviderId = id;
            ProviderVersion = exports[0].ProviderVersion;
            Commands = Array.AsReadOnly(exports.OrderBy(x => x.SourceName, StringComparer.Ordinal)
                .Select(x => new CatalogCommandInfo(x)).ToArray());
            Capabilities = Array.AsReadOnly(exports.SelectMany(x => x.Capabilities)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }
        public string ProviderId { get; }
        public string ProviderVersion { get; }
        public IReadOnlyList<CatalogCommandInfo> Commands { get; }
        public IReadOnlyList<string> Capabilities { get; }
    }

    internal static class ProviderCatalogView
    {
        internal static IReadOnlyList<CatalogProviderInfo> Create(IEnumerable<CommandDescriptor> descriptors)
            => Array.AsReadOnly(descriptors.GroupBy(x => x.ProviderId, StringComparer.Ordinal)
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => new CatalogProviderInfo(x.Key, x.ToArray())).ToArray());
    }
}
