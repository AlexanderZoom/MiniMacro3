using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Compatibility;
using MiniMacro2.Coordination;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Storage;

namespace MiniMacro2.Net48Consumer
{
    internal static class Program
    {
        private const string PackageVersion = "1.2.0";
        private const string StableAssemblyVersion = "1.0.0.0";

        private static int Main()
        {
            try
            {
                RunAsync().GetAwaiter().GetResult();
                Console.WriteLine(
                    "NET48_CONSUMER_PASS: package 1.2.0, language 2, coordination/shared/storage runtime");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("NET48_CONSUMER_FAIL: " + error);
                return 1;
            }
        }

        private static async Task RunAsync()
        {
            VerifyAssemblyContracts();

            Require(MacroEngineRouter.Select("2") == MacroEngineSelection.MiniMacro2,
                "engine routing version changed");

            var automation = AutomationProvider.CreateDescriptors();
            Require(automation.Any(x => x.SourceName == "key") &&
                automation.Any(x => x.SourceName == "sr_result"),
                "base Automation descriptors unavailable");

            var extensions = AutomationExtensionProvider.CreateDescriptors();
            foreach (string name in new[] {
                "keystate", "mousestate", "moverel", "clickat", "doubleclick",
                "clipboard", "screenwidth", "screenheight", "window_exists",
                "window_activate", "window_title"
            })
                Require(extensions.Any(x => x.SourceName == name),
                    "Automation extension descriptor missing: " + name);

            var host = new Net48Host();
            var registry = new CommandRegistry();
            StorageProvider.Register(registry, host);

            var shared = new SharedDataStore("net48-consumer");
            SharedDataProvider.Register(registry, shared);

            var coordination = new CoordinationStore("net48-consumer");
            CoordinationProvider.Register(registry, coordination);

            var editor = LanguageEditorCatalog.Create(registry.Snapshot());
            Require(editor.Any(x => x.Trigger == "switch") &&
                editor.Any(x => x.Trigger == "type_of" &&
                    x.Arguments.Length != 0 && x.Returns.Length != 0) &&
                editor.Any(x => x.Trigger == "json_parse") &&
                editor.Any(x => x.Trigger == "shared_wait_change" &&
                    x.Errors.Length != 0) &&
                editor.Any(x => x.Trigger == "message_wait" &&
                    x.Arguments.Length != 0) &&
                editor.Any(x => x.Trigger == "file_copy" &&
                    x.Capabilities.Contains("storage.files.write")),
                "editor metadata did not project next-stage language/provider surface");

            const string source =
                "local values = [1, 2, 3]\n" +
                "values[1] = 5\n" +
                "local data = {\"values\": values}\n" +
                "data[\"values\"][0] = 4\n" +
                "const limit = 3\n" +
                "local n = 1\n" +
                "n += 2\n" +
                "local parts = split(\"a,b\", \",\")\n" +
                "local match = regex_extract(\"x42\", \"[0-9]+\")\n" +
                "local parsed = json_parse(\"{\\\"nested\\\":[7,true],\\\"text\\\":\\\"Привет\\\"}\")\n" +
                "shared_set \"counter\", 2\n" +
                "local total = shared_add(\"counter\", 3)\n" +
                "local snapshot = shared_snapshot([\"counter\"])\n" +
                "local unchanged = shared_wait_change(snapshot[\"revision\"], 0ms)\n" +
                "message_send \"queue\", {\"id\": 9}\n" +
                "local message = message_wait(\"queue\", 1ms)\n" +
                "signal_set \"ready\"\n" +
                "local ready = signal_wait(\"ready\", 0ms)\n" +
                "signal_reset \"ready\"\n" +
                "dir_create \"data\"\n" +
                "file_write \"data/a.txt\", \"payload\"\n" +
                "file_copy \"data/a.txt\", \"data/b.txt\", false\n" +
                "local files = file_list(\"data\")\n" +
                "local combined = path_combine(\"data\", \"c.txt\")\n" +
                "log text(values[1])\n" +
                "log text(data[\"values\"][0])\n" +
                "log text(n == limit)\n" +
                "log join(parts, \"|\")\n" +
                "log match\n" +
                "log parsed[\"text\"]\n" +
                "log text(parsed[\"nested\"][0])\n" +
                "log text(total)\n" +
                "log text(floor(2.9))\n" +
                "log type_of({\"x\": 1})\n" +
                "log text(bit_or(4, 8))\n" +
                "log text(unchanged)\n" +
                "log text(message[\"value\"][\"id\"])\n" +
                "log text(ready)\n" +
                "log files[0]\n" +
                "log files[1]\n" +
                "log combined\n";

            var compilation = new MacroCompiler().Compile(source, registry, "net48.mm2");
            Require(compilation.Success && compilation.Program != null,
                "next-stage source failed to compile: " +
                string.Join("; ", compilation.Diagnostics));

            MacroRunResult result = await new MacroRuntime()
                .RunAsync(compilation.Program!, registry, host)
                .ConfigureAwait(false);

            Require(result.Status == MacroRunStatus.Completed,
                "next-stage runtime failed: " + result.ErrorCode + " " + result.ErrorMessage);

            string[] expected = {
                "5", "4", "true", "a|b", "42", "Привет", "7", "5", "2",
                "dictionary", "12", "false", "9", "true",
                "data/a.txt", "data/b.txt", "data/c.txt"
            };
            Require(host.Logs.SequenceEqual(expected),
                "unexpected next-stage runtime trace: " + string.Join("|", host.Logs));

            Require(shared.TryGet("counter", out MacroValue? sharedValue) &&
                sharedValue != null && sharedValue.AsNumber() == 5,
                "shared provider state did not survive execution");
        }

        private static void VerifyAssemblyContracts()
        {
            Assembly[] assemblies = {
                typeof(MacroCompiler).Assembly,
                typeof(AutomationProvider).Assembly,
                typeof(StorageProvider).Assembly,
                typeof(CoordinationProvider).Assembly,
                typeof(MacroEngineRouter).Assembly
            };

            foreach (Assembly assembly in assemblies)
            {
                string name = assembly.GetName().Name ?? "<unknown>";
                Require(assembly.GetName().Version?.ToString() == StableAssemblyVersion,
                    name + " AssemblyVersion changed");

                var framework = assembly.GetCustomAttributes(
                    typeof(TargetFrameworkAttribute), false)
                    .Cast<TargetFrameworkAttribute>().SingleOrDefault();
                Require(framework != null &&
                    framework.FrameworkName == ".NETStandard,Version=v2.0",
                    name + " no longer targets netstandard2.0");

                var file = assembly.GetCustomAttributes(
                    typeof(AssemblyFileVersionAttribute), false)
                    .Cast<AssemblyFileVersionAttribute>().SingleOrDefault();
                Require(file != null && file.Version == PackageVersion + ".0",
                    name + " FileVersion is not synchronized");

                var informational = assembly.GetCustomAttributes(
                    typeof(AssemblyInformationalVersionAttribute), false)
                    .Cast<AssemblyInformationalVersionAttribute>().SingleOrDefault();
                Require(informational != null &&
                    (informational.InformationalVersion == PackageVersion ||
                     informational.InformationalVersion.StartsWith(
                         PackageVersion + "+", StringComparison.Ordinal)),
                    name + " InformationalVersion is not synchronized");
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class Net48Host : IExecutionHost, IAdvancedFileStorageActions
        {
            private readonly Dictionary<string, string> _files =
                new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly HashSet<string> _directories =
                new HashSet<string>(StringComparer.Ordinal);
            private static readonly IReadOnlyCollection<string> StorageCapabilities =
                Array.AsReadOnly(new[] { "storage.files.read", "storage.files.write" });

            public IReadOnlyCollection<string> Capabilities => StorageCapabilities;
            public List<string> Logs { get; } = new List<string>();

            public Task WaitAsync(TimeSpan duration, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }

            public Task LogAsync(string message, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Logs.Add(message);
                return Task.CompletedTask;
            }

            public Task<bool> FileExistsAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(_files.ContainsKey(Normalize(path)));
            }

            public Task<string> ReadTextAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string normalized = Normalize(path);
                if (!_files.TryGetValue(normalized, out string? value))
                    throw new InvalidOperationException("Missing virtual file");
                return Task.FromResult(value);
            }

            public Task WriteTextAsync(string path, string text, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string normalized = Normalize(path);
                EnsureParent(normalized);
                _files[normalized] = text;
                return Task.CompletedTask;
            }

            public Task AppendTextAsync(string path, string text, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string normalized = Normalize(path);
                EnsureParent(normalized);
                _files.TryGetValue(normalized, out string? current);
                _files[normalized] = (current ?? "") + text;
                return Task.CompletedTask;
            }

            public Task<bool> DirectoryExistsAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(_directories.Contains(Normalize(path)));
            }

            public Task<IReadOnlyList<string>> ListFilesAsync(string path,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string prefix = Normalize(path) + "/";
                string[] values = _files.Keys.Where(x =>
                    x.StartsWith(prefix, StringComparison.Ordinal) &&
                    x.IndexOf('/', prefix.Length) < 0).ToArray();
                return Task.FromResult<IReadOnlyList<string>>(values);
            }

            public Task<IReadOnlyList<string>> ListDirectoriesAsync(string path,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string prefix = Normalize(path) + "/";
                string[] values = _directories.Where(x =>
                    x.StartsWith(prefix, StringComparison.Ordinal) &&
                    x.IndexOf('/', prefix.Length) < 0).ToArray();
                return Task.FromResult<IReadOnlyList<string>>(values);
            }

            public Task<string> CombinePathAsync(string left, string right,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(Normalize(Normalize(left) + "/" + Normalize(right)));
            }

            public Task<string> GetNameAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string value = Normalize(path);
                int slash = value.LastIndexOf('/');
                return Task.FromResult(slash < 0 ? value : value.Substring(slash + 1));
            }

            public Task<string> GetDirectoryAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string value = Normalize(path);
                int slash = value.LastIndexOf('/');
                if (slash <= 0) throw new InvalidOperationException("No virtual directory");
                return Task.FromResult(value.Substring(0, slash));
            }

            public Task<string> GetExtensionAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string name = GetNameAsync(path, token).GetAwaiter().GetResult();
                int dot = name.LastIndexOf('.');
                return Task.FromResult(dot < 0 ? "" : name.Substring(dot));
            }

            public Task CreateDirectoryAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                _directories.Add(Normalize(path));
                return Task.CompletedTask;
            }

            public Task DeleteDirectoryAsync(string path, bool recursive,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string value = Normalize(path);
                string prefix = value + "/";
                bool hasChildren = _files.Keys.Any(x =>
                        x.StartsWith(prefix, StringComparison.Ordinal)) ||
                    _directories.Any(x => x.StartsWith(prefix, StringComparison.Ordinal));
                if (hasChildren && !recursive)
                    throw new InvalidOperationException("Virtual directory is not empty");
                if (recursive)
                {
                    foreach (string file in _files.Keys.Where(x =>
                        x.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                        _files.Remove(file);
                    foreach (string directory in _directories.Where(x =>
                        x.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                        _directories.Remove(directory);
                }
                _directories.Remove(value);
                return Task.CompletedTask;
            }

            public Task CopyFileAsync(string source, string destination, bool overwrite,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string from = Normalize(source);
                string to = Normalize(destination);
                if (!_files.TryGetValue(from, out string? value))
                    throw new InvalidOperationException("Missing virtual source");
                if (!overwrite && _files.ContainsKey(to))
                    throw new InvalidOperationException("Virtual destination exists");
                EnsureParent(to);
                _files[to] = value;
                return Task.CompletedTask;
            }

            public Task MoveFileAsync(string source, string destination, bool overwrite,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string from = Normalize(source);
                string to = Normalize(destination);
                if (!_files.TryGetValue(from, out string? value))
                    throw new InvalidOperationException("Missing virtual source");
                if (!overwrite && _files.ContainsKey(to))
                    throw new InvalidOperationException("Virtual destination exists");
                EnsureParent(to);
                _files[to] = value;
                _files.Remove(from);
                return Task.CompletedTask;
            }

            public Task DeleteFileAsync(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                _files.Remove(Normalize(path));
                return Task.CompletedTask;
            }

            private void EnsureParent(string path)
            {
                int slash = path.LastIndexOf('/');
                if (slash > 0) _directories.Add(path.Substring(0, slash));
            }

            private static string Normalize(string path)
            {
                if (string.IsNullOrWhiteSpace(path))
                    throw new InvalidOperationException("Invalid virtual path");
                string value = path.Replace('\\', '/').Trim('/');
                string[] parts = value.Split(new[] { '/' },
                    StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts.Any(x => x == "." || x == ".."))
                    throw new InvalidOperationException("Path escapes virtual scope");
                return string.Join("/", parts);
            }
        }
    }
}
