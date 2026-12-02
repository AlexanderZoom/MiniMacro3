using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Storage
{
    /// <summary>
    /// Optional host-owned file surface. The implementation defines and enforces
    /// the allowed path root. WriteTextAsync must replace the target safely
    /// according to host policy; no filesystem is opened by MiniMacro2.Core.
    /// </summary>
    public interface IFileStorageActions
    {
        Task<bool> FileExistsAsync(string path, CancellationToken token);
        Task<string> ReadTextAsync(string path, CancellationToken token);
        Task WriteTextAsync(string path, string text, CancellationToken token);
        Task AppendTextAsync(string path, string text, CancellationToken token);
    }

    /// <summary>
    /// Optional additive filesystem surface. The host owns path syntax, root
    /// confinement and authorization; both sides of copy/move must remain inside
    /// the same host-controlled storage scope.
    /// </summary>
    public interface IAdvancedFileStorageActions : IFileStorageActions
    {
        Task<bool> DirectoryExistsAsync(string path, CancellationToken token);
        Task<IReadOnlyList<string>> ListFilesAsync(string path, CancellationToken token);
        Task<IReadOnlyList<string>> ListDirectoriesAsync(string path, CancellationToken token);
        Task<string> CombinePathAsync(string left, string right, CancellationToken token);
        Task<string> GetNameAsync(string path, CancellationToken token);
        Task<string> GetDirectoryAsync(string path, CancellationToken token);
        Task<string> GetExtensionAsync(string path, CancellationToken token);
        Task CreateDirectoryAsync(string path, CancellationToken token);
        Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken token);
        Task CopyFileAsync(string source, string destination, bool overwrite,
            CancellationToken token);
        Task MoveFileAsync(string source, string destination, bool overwrite,
            CancellationToken token);
        Task DeleteFileAsync(string path, CancellationToken token);
    }

    /// <summary>
    /// Optional host-owned durable value surface. Names are scoped by the host.
    /// SaveValueAsync must commit safely before completing. Null load means missing.
    /// </summary>
    public interface IPersistentValueActions
    {
        Task SaveValueAsync(string name, MacroValue value, CancellationToken token);
        Task<MacroValue?> LoadValueAsync(string name, CancellationToken token);
    }

    /// <summary>
    /// Opt-in storage command pack. Registration is explicit; existing consumers
    /// receive no file or persistence access unless the owning host adds this assembly.
    /// </summary>
    public static class StorageProvider
    {
        private const string ProviderId = "org.minimacro2.storage";
        private const string ProviderVersion = "2";

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors()
        {
            var exports = new List<CommandDescriptor>();
            AddJson(exports);
            AddFiles(exports);
            AddAdvancedFiles(exports);
            AddPersistentValues(exports);
            StorageEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors(IExecutionHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            var exports = new List<CommandDescriptor>();
            AddJson(exports);
            if (host is IFileStorageActions) AddFiles(exports);
            if (host is IAdvancedFileStorageActions) AddAdvancedFiles(exports);
            if (host is IPersistentValueActions) AddPersistentValues(exports);
            StorageEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static IReadOnlyList<CommandDescriptor> CreateJsonDescriptors()
        {
            var exports = new List<CommandDescriptor>();
            AddJson(exports);
            StorageEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static void RegisterAll(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors());
        }

        public static void Register(CommandRegistry registry, IExecutionHost host)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors(host));
        }

        public static void RegisterJson(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateJsonDescriptors());
        }

        private static void AddJson(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "json-parse",
                "json_parse", CommandKind.Function, 1, 1, "",
                (args, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    string source = StorageValueLimits.InputText(args[0]);
                    MacroValue result = JsonValueCodec.Parse(source);
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(result);
                }, "Parse bounded JSON; null and duplicate object keys are rejected",
                new[] { MacroValueKind.String }, hasEffects: false));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "json-stringify",
                "json_stringify", CommandKind.Function, 1, 1, "",
                (args, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    string result = JsonValueCodec.Stringify(args[0]);
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(MacroValue.From(result));
                }, "Serialize number/bool/string/array/dictionary to bounded deterministic JSON",
                resultKind: MacroValueKind.String, hasEffects: false));
        }

        private static void AddFiles(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-exists",
                "file_exists", CommandKind.Function, 1, 1, "storage.files.read",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    bool result = await ((IFileStorageActions)host)
                        .FileExistsAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.From(result);
                }, "Check a path inside the host-controlled storage scope",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-read",
                "file_read", CommandKind.Function, 1, 1, "storage.files.read",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    string text = await ((IFileStorageActions)host)
                        .ReadTextAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.From(StorageValueLimits.ResultText(text));
                }, "Read bounded UTF-8-compatible text from the host-controlled storage scope",
                new[] { MacroValueKind.String }, MacroValueKind.String, false,
                requiredHostInterface: typeof(IFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-write",
                "file_write", CommandKind.Action, 2, 2, "storage.files.write",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    string text = StorageValueLimits.InputText(args[1]);
                    token.ThrowIfCancellationRequested();
                    await ((IFileStorageActions)host)
                        .WriteTextAsync(path, text, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Safely replace text through the host-owned storage implementation",
                new[] { MacroValueKind.String, MacroValueKind.String },
                requiredHostInterface: typeof(IFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-append",
                "file_append", CommandKind.Action, 2, 2, "storage.files.write",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    string text = StorageValueLimits.InputText(args[1]);
                    token.ThrowIfCancellationRequested();
                    await ((IFileStorageActions)host)
                        .AppendTextAsync(path, text, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Append bounded text through the host-owned storage implementation",
                new[] { MacroValueKind.String, MacroValueKind.String },
                requiredHostInterface: typeof(IFileStorageActions)));
        }

        private static void AddAdvancedFiles(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "dir-exists",
                "dir_exists", CommandKind.Function, 1, 1, "storage.files.read",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    bool result = await ((IAdvancedFileStorageActions)host)
                        .DirectoryExistsAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.From(result);
                }, "Check a directory inside the host-controlled storage scope",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-list",
                "file_list", CommandKind.Function, 1, 1, "storage.files.read",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    var result = await ((IAdvancedFileStorageActions)host)
                        .ListFilesAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return StorageValueLimits.PathList(result);
                }, "List bounded file paths in deterministic ordinal order",
                new[] { MacroValueKind.String }, MacroValueKind.Array, false,
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "dir-list",
                "dir_list", CommandKind.Function, 1, 1, "storage.files.read",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    var result = await ((IAdvancedFileStorageActions)host)
                        .ListDirectoriesAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return StorageValueLimits.PathList(result);
                }, "List bounded directory paths in deterministic ordinal order",
                new[] { MacroValueKind.String }, MacroValueKind.Array, false,
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));

            exports.Add(PathFunction("path-combine", "path_combine", 2,
                async (service, args, token) => await service.CombinePathAsync(
                    StorageValueLimits.Path(args[0]), StorageValueLimits.Path(args[1]), token)
                    .ConfigureAwait(false), allowEmpty: false,
                "Combine two paths according to the host storage path semantics"));
            exports.Add(PathFunction("path-name", "path_name", 1,
                async (service, args, token) => await service.GetNameAsync(
                    StorageValueLimits.Path(args[0]), token).ConfigureAwait(false),
                allowEmpty: false, "Return the final host-defined path component"));
            exports.Add(PathFunction("path-directory", "path_directory", 1,
                async (service, args, token) => await service.GetDirectoryAsync(
                    StorageValueLimits.Path(args[0]), token).ConfigureAwait(false),
                allowEmpty: false, "Return the host-defined directory component"));
            exports.Add(PathFunction("path-extension", "path_extension", 1,
                async (service, args, token) => await service.GetExtensionAsync(
                    StorageValueLimits.Path(args[0]), token).ConfigureAwait(false),
                allowEmpty: true, "Return the host-defined extension, or empty text"));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "dir-create",
                "dir_create", CommandKind.Action, 1, 1, "storage.files.write",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    token.ThrowIfCancellationRequested();
                    await ((IAdvancedFileStorageActions)host)
                        .CreateDirectoryAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Create one directory through the host-controlled storage scope",
                new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "dir-delete",
                "dir_delete", CommandKind.Action, 2, 2, "storage.files.write",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    bool recursive = args[1].AsBool();
                    token.ThrowIfCancellationRequested();
                    await ((IAdvancedFileStorageActions)host)
                        .DeleteDirectoryAsync(path, recursive, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Delete a directory with explicit recursive policy",
                new[] { MacroValueKind.String, MacroValueKind.Bool },
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));

            exports.Add(FileTransfer("file-copy", "file_copy",
                (service, source, destination, overwrite, token) =>
                    service.CopyFileAsync(source, destination, overwrite, token),
                "Copy a file with explicit overwrite policy"));
            exports.Add(FileTransfer("file-move", "file_move",
                (service, source, destination, overwrite, token) =>
                    service.MoveFileAsync(source, destination, overwrite, token),
                "Move a file with explicit overwrite policy"));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "file-delete",
                "file_delete", CommandKind.Action, 1, 1, "storage.files.write",
                async (host, args, token) =>
                {
                    string path = StorageValueLimits.Path(args[0]);
                    token.ThrowIfCancellationRequested();
                    await ((IAdvancedFileStorageActions)host)
                        .DeleteFileAsync(path, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Delete one file through the host-controlled storage scope",
                new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IAdvancedFileStorageActions)));
        }

        private static CommandDescriptor PathFunction(string commandId, string sourceName,
            int arity, Func<IAdvancedFileStorageActions, IReadOnlyList<MacroValue>,
                CancellationToken, Task<string>> invoke, bool allowEmpty, string help)
            => new CommandDescriptor(ProviderId, ProviderVersion, commandId, sourceName,
                CommandKind.Function, arity, arity, "",
                async (host, args, token) =>
                {
                    string result = await invoke((IAdvancedFileStorageActions)host, args, token)
                        .ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.From(allowEmpty
                        ? StorageValueLimits.PathFragmentResult(result)
                        : StorageValueLimits.PathResult(result));
                }, help, arity == 1
                    ? new[] { MacroValueKind.String }
                    : new[] { MacroValueKind.String, MacroValueKind.String },
                MacroValueKind.String, false,
                requiredHostInterface: typeof(IAdvancedFileStorageActions));

        private static CommandDescriptor FileTransfer(string commandId, string sourceName,
            Func<IAdvancedFileStorageActions, string, string, bool, CancellationToken, Task> invoke,
            string help)
            => new CommandDescriptor(ProviderId, ProviderVersion, commandId, sourceName,
                CommandKind.Action, 3, 3, "storage.files.write",
                async (host, args, token) =>
                {
                    string source = StorageValueLimits.Path(args[0]);
                    string destination = StorageValueLimits.Path(args[1]);
                    bool overwrite = args[2].AsBool();
                    token.ThrowIfCancellationRequested();
                    await invoke((IAdvancedFileStorageActions)host, source, destination,
                        overwrite, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, help, new[] {
                    MacroValueKind.String, MacroValueKind.String, MacroValueKind.Bool
                }, requiredHostInterface: typeof(IAdvancedFileStorageActions));

        private static void AddPersistentValues(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "save-value",
                "save_value", CommandKind.Action, 2, 2, "storage.values.write",
                async (host, args, token) =>
                {
                    string name = StorageValueLimits.Name(args[0]);
                    StorageValueLimits.PersistentValue(args[1]);
                    token.ThrowIfCancellationRequested();
                    await ((IPersistentValueActions)host)
                        .SaveValueAsync(name, args[1], token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }, "Persist one immutable MiniMacro2 value in the host-defined scope",
                requiredHostInterface: typeof(IPersistentValueActions)));

            exports.Add(new CommandDescriptor(ProviderId, ProviderVersion, "load-value",
                "load_value", CommandKind.Function, 2, 2, "storage.values.read",
                async (host, args, token) =>
                {
                    string name = StorageValueLimits.Name(args[0]);
                    StorageValueLimits.PersistentValue(args[1]);
                    MacroValue? value = await ((IPersistentValueActions)host)
                        .LoadValueAsync(name, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (value == null) return args[1];
                    StorageValueLimits.PersistentValue(value);
                    return value;
                }, "Load one persistent value or return the supplied default",
                requiredHostInterface: typeof(IPersistentValueActions)));
        }
    }
}
