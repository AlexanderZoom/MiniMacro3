using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Core.Hosting
{
    public enum CommandKind { Action, Function }

    /// <summary>Immutable metadata and host callback for one externally owned export.</summary>
    public sealed class CommandDescriptor
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        // Legacy callbacks are intentionally supported for host-independent providers.
        // Automation providers should use the host-bound overload below instead.
        public CommandDescriptor(string providerId, string providerVersion, string commandId,
            string sourceName, CommandKind kind, int minArgs, int maxArgs, string capability,
            Func<IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>> invoke,
            string help = "", IReadOnlyList<MacroValueKind>? argumentTypes = null,
            MacroValueKind? resultKind = null, bool hasEffects = true, bool requiresCleanup = false,
            IReadOnlyList<string>? additionalCapabilities = null)
            : this(providerId, providerVersion, commandId, sourceName, kind, minArgs, maxArgs,
                capability, invoke, null, null, help, argumentTypes, resultKind, hasEffects, requiresCleanup,
                additionalCapabilities, null)
        { }

        /// <summary>Invoke against the actual execution host, never a registration-time host.</summary>
        public CommandDescriptor(string providerId, string providerVersion, string commandId,
            string sourceName, CommandKind kind, int minArgs, int maxArgs, string capability,
            Func<IExecutionHost, IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>> invoke,
            string help = "", IReadOnlyList<MacroValueKind>? argumentTypes = null,
            MacroValueKind? resultKind = null, bool hasEffects = true, bool requiresCleanup = false,
            Type? requiredHostInterface = null, IReadOnlyList<string>? additionalCapabilities = null)
            : this(providerId, providerVersion, commandId, sourceName, kind, minArgs, maxArgs,
                capability, null, invoke, requiredHostInterface, help, argumentTypes,
                resultKind, hasEffects, requiresCleanup, additionalCapabilities, null)
        { }

        private readonly Func<IExecutionHost, IReadOnlyList<MacroValue>, CancellationToken,
            Task<MacroValue>>? _hostInvoke;

        private CommandDescriptor(string providerId, string providerVersion, string commandId,
            string sourceName, CommandKind kind, int minArgs, int maxArgs, string capability,
            Func<IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>>? invoke,
            Func<IExecutionHost, IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>>? hostInvoke,
            Type? requiredHostInterface, string help, IReadOnlyList<MacroValueKind>? argumentTypes,
            MacroValueKind? resultKind, bool hasEffects, bool requiresCleanup,
            IReadOnlyList<string>? additionalCapabilities, CommandEditorMetadata? editorMetadata)
        {
            if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(providerVersion)
                || string.IsNullOrWhiteSpace(commandId) || string.IsNullOrWhiteSpace(sourceName))
                throw new ArgumentException("Stable provider/command identities and name are required");
            if (sourceName.Length > 128 || (capability?.Length ?? 0) > 256
                || (help?.Length ?? 0) > 8192)
                throw new ArgumentException("Command metadata exceeds size limits");
            if (minArgs < 0 || maxArgs < minArgs || maxArgs > 16)
                throw new ArgumentOutOfRangeException(nameof(maxArgs));
            ProviderIdentity.ValidateId(providerId, nameof(providerId));
            ProviderIdentity.ValidateVersion(providerVersion, nameof(providerVersion));
            ProviderIdentity.ValidateCommandId(commandId, nameof(commandId));
            if (!IsName(sourceName)) throw new ArgumentException("Invalid source name", nameof(sourceName));
            ValidateUnicode(capability ?? "", nameof(capability));
            ValidateUnicode(help ?? "", nameof(help));

            if (!Enum.IsDefined(typeof(CommandKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            if (resultKind.HasValue && !Enum.IsDefined(typeof(MacroValueKind), resultKind.Value))
                throw new ArgumentOutOfRangeException(nameof(resultKind));
            if (kind == CommandKind.Action && resultKind.HasValue && resultKind != MacroValueKind.Unit)
                throw new ArgumentException("An action cannot declare a result value", nameof(resultKind));
            if (kind == CommandKind.Function && resultKind == MacroValueKind.Unit)
                throw new ArgumentException("A function must return a value", nameof(resultKind));
            // Provider-owned IReadOnlyList implementations may mutate between calls or
            // expose an enumerator inconsistent with their indexed values. Validate
            // precisely the bounded snapshot that execution will later consume.
            var frozenTypes = FreezeArgumentTypes(argumentTypes, maxArgs);
            if (invoke == null && hostInvoke == null)
                throw new ArgumentNullException(nameof(invoke));
            if (requiredHostInterface != null &&
                (!requiredHostInterface.IsInterface || requiredHostInterface.ContainsGenericParameters ||
                 hostInvoke == null))
                throw new ArgumentException("Host contract requires a closed interface and host-bound callback",
                    nameof(requiredHostInterface));
            _hostInvoke = hostInvoke;
            RequiredHostInterface = requiredHostInterface;
            ProviderId = providerId;
            ProviderVersion = providerVersion;
            CommandId = commandId;
            SourceName = sourceName;
            Kind = kind;
            MinArgs = minArgs;
            MaxArgs = maxArgs;
            Capability = capability ?? "";
            Capabilities = CapabilityContract.Freeze(Capability, additionalCapabilities);
            Invoke = invoke ?? ((args, token) =>
                throw new InvalidOperationException("Host-bound command requires a runtime host"));
            Help = help ?? "";
            ArgumentTypes = frozenTypes;
            ResultKind = resultKind;
            HasEffects = hasEffects;
            RequiresCleanup = requiresCleanup;
            EditorMetadata = editorMetadata;
        }
        public string ProviderId { get; }
        public string ProviderVersion { get; }
        public string CommandId { get; }
        public string SourceName { get; }
        public CommandKind Kind { get; }
        public int MinArgs { get; }
        public int MaxArgs { get; }
        /// <summary>Legacy primary capability, or empty when none is declared.</summary>
        public string Capability { get; }
        /// <summary>Immutable list of every capability required for this command, in stable order.</summary>
        public IReadOnlyList<string> Capabilities { get; }
        public string Help { get; }
        public IReadOnlyList<MacroValueKind>? ArgumentTypes { get; }
        public MacroValueKind? ResultKind { get; }
        public bool HasEffects { get; }
        public bool RequiresCleanup { get; }
        /// <summary>Optional syntax/example/insert metadata for host editors and autocomplete.</summary>
        public CommandEditorMetadata? EditorMetadata { get; }

        /// <summary>
        /// Return an equivalent immutable descriptor carrying editor metadata.
        /// Existing constructor signatures remain unchanged for binary/source compatibility.
        /// </summary>
        public CommandDescriptor WithEditorMetadata(CommandEditorMetadata editorMetadata)
        {
            if (editorMetadata == null) throw new ArgumentNullException(nameof(editorMetadata));
            var additional = Capabilities.Where(x =>
                    Capability.Length == 0 || !string.Equals(x, Capability, StringComparison.Ordinal))
                .ToArray();
            return new CommandDescriptor(ProviderId, ProviderVersion, CommandId, SourceName,
                Kind, MinArgs, MaxArgs, Capability, _hostInvoke == null ? Invoke : null,
                _hostInvoke, RequiredHostInterface, Help, ArgumentTypes, ResultKind,
                HasEffects, RequiresCleanup, additional, editorMetadata);
        }

        /// <summary>Legacy host-independent callback; host-bound exports require runtime invocation.</summary>
        public Func<IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>> Invoke { get; }
        /// <summary>Optional host interface required before the first external side effect.</summary>
        public Type? RequiredHostInterface { get; }
        internal Task<MacroValue> InvokeForHost(IExecutionHost host,
            IReadOnlyList<MacroValue> args, CancellationToken token)
            => _hostInvoke == null ? Invoke(args, token) : _hostInvoke(host, args, token);

        internal string Identity => string.Join("|", new[] {
            Encode(ProviderId), Encode(ProviderVersion), Encode(CommandId), Encode(SourceName),
            ((int)Kind).ToString(CultureInfo.InvariantCulture), MinArgs.ToString(CultureInfo.InvariantCulture),
            MaxArgs.ToString(CultureInfo.InvariantCulture), Encode(Capability),
            Encode(string.Join("", Capabilities.Select(Encode))),
            ArgumentTypes == null ? "untyped" : string.Join(",", ArgumentTypes.Select(t => ((int)t).ToString(CultureInfo.InvariantCulture))),
            ResultKind.HasValue ? ((int)ResultKind.Value).ToString(CultureInfo.InvariantCulture) : "unspecified",
            HasEffects ? "effects" : "pure", RequiresCleanup ? "cleanup" : "no-cleanup",
            _hostInvoke == null ? "legacy-callback" : "runtime-host-callback",
            Encode(RequiredHostInterface?.FullName ?? "") });

        private static IReadOnlyList<MacroValueKind>? FreezeArgumentTypes(
            IReadOnlyList<MacroValueKind>? argumentTypes, int maxArgs)
        {
            if (argumentTypes == null) return null;
            var types = ProviderInputSnapshot.Indexed(argumentTypes, 16, nameof(argumentTypes));
            if (types.Length != maxArgs)
                throw new ArgumentException("Argument type count must equal maxArgs", nameof(argumentTypes));
            for (int i = 0; i < types.Length; i++)
            {
                MacroValueKind kind = types[i];
                if (!Enum.IsDefined(typeof(MacroValueKind), kind) || kind == MacroValueKind.Unit)
                    throw new ArgumentException("Invalid argument type", nameof(argumentTypes));
            }
            return Array.AsReadOnly(types);
        }

        private static void ValidateUnicode(string value, string field)
        {
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Invalid Unicode in command metadata", field);
            }
        }
        private static string Encode(string text) => text.Length.ToString(CultureInfo.InvariantCulture) + ":" + text;
        internal static bool IsName(string name)
        {
            if (string.IsNullOrEmpty(name) || !(IsAlpha(name[0]) || name[0] == '_')) return false;
            foreach (char c in name)
                if (!(IsAlpha(c) || c == '_' || c >= '0' && c <= '9')) return false;
            return !ReservedNames.Contains(name);
        }
        private static bool IsAlpha(char c) => c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z';
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
        { "macro", "proc", "local", "run", "return", "if", "else", "while", "repeat", "for", "in",
          "break", "continue", "true", "false",
          "and", "or", "not", "wait", "waituntil", "log",
          "text", "number", "abs", "min", "max", "round", "length", "lower", "upper", "trim", "contains", "random",
          "array_add", "array_insert", "array_remove", "array_clear", "array_contains", "array_indexof",
          "array_sort", "array_reverse", "array_slice", "dict_has", "dict_get", "dict_set",
          "dict_remove", "dict_keys", "dict_values", "dict_clear" };
    }
}
