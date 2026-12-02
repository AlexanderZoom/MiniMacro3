using System.IO;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Storage;

internal static class StorageNextStageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("advanced storage lists deterministically and uses host path semantics", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var compiled = Compile("""
                dir_create "data"
                file_write "data/b.txt", "b"
                file_write "data/a.txt", "a"
                dir_create "data/sub"
                local files = file_list("data")
                local dirs = dir_list("data")
                log files[0]
                log files[1]
                log dirs[0]
                log path_combine("data", "x.txt")
                log path_name("data/a.txt")
                log path_directory("data/a.txt")
                log path_extension("data/a.txt")
                log path_extension("data/noext")
                """, registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "advanced path/list runtime");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:data/a.txt", "LOG:data/b.txt", "LOG:data/sub",
                "LOG:data/x.txt", "LOG:a.txt", "LOG:data", "LOG:.txt", "LOG:"
            }), "advanced path/list trace: " + string.Join("|", host.Trace));
        });

        await check("advanced storage copy move delete and directory operations work", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var result = await new MacroRuntime().RunAsync(Compile("""
                file_write "a.txt", "payload"
                file_copy "a.txt", "work/b.txt", false
                file_move "work/b.txt", "work/c.txt", false
                file_delete "a.txt"
                dir_create "empty"
                dir_delete "empty", false
                log text(file_exists("a.txt"))
                log text(file_exists("work/b.txt"))
                log file_read("work/c.txt")
                log text(dir_exists("empty"))
                """, registry), registry, host);
            Assert(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] {
                    "LOG:false", "LOG:false", "LOG:payload", "LOG:false"
                }), "advanced mutation trace");
        });

        await check("advanced storage overwrite policy is explicit", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var result = await new MacroRuntime().RunAsync(Compile("""
                file_write "a.txt", "a"
                file_write "b.txt", "b"
                file_copy "a.txt", "b.txt", false
                log "bad"
                """, registry), registry, host);
            Assert(result.Status == MacroRunStatus.Faulted &&
                result.ErrorCode == "MM2-E-HOST" && host.Trace.Count == 0,
                "copy overwrite=false did not fail closed");
            Assert(File.ReadAllText(Path.Combine(host.Root, "b.txt")) == "b",
                "destination overwritten despite false policy");
        });

        await check("every destructive advanced path is confined by host sandbox", async () =>
        {
            foreach (string source in new[] {
                "dir_create \"../escape-dir\"\n",
                "dir_delete \"../escape-dir\", true\n",
                "file_delete \"../escape.txt\"\n",
                "file_copy \"../outside.txt\", \"inside.txt\", true\n",
                "file_move \"../outside.txt\", \"inside.txt\", true\n"
            })
            {
                using var host = new StorageTestHost();
                var registry = Registry(host);
                var result = await new MacroRuntime().RunAsync(
                    Compile(source, registry), registry, host);
                Assert(result.Status == MacroRunStatus.Faulted &&
                    result.ErrorCode == "MM2-E-HOST", "source escape accepted: " + source);
            }

            foreach (string source in new[] {
                "file_write \"inside.txt\", \"x\"\nfile_copy \"inside.txt\", \"../outside.txt\", true\n",
                "file_write \"inside.txt\", \"x\"\nfile_move \"inside.txt\", \"../outside.txt\", true\n"
            })
            {
                using var host = new StorageTestHost();
                var registry = Registry(host);
                string outside = Path.GetFullPath(Path.Combine(host.Root, "..", "outside.txt"));
                if (File.Exists(outside)) File.Delete(outside);
                var result = await new MacroRuntime().RunAsync(
                    Compile(source, registry), registry, host);
                Assert(result.Status == MacroRunStatus.Faulted &&
                    result.ErrorCode == "MM2-E-HOST" && !File.Exists(outside),
                    "destination escape wrote outside scope");
            }
        });

        await check("advanced write capability denial happens before effects", async () =>
        {
            using var host = new StorageTestHost(includeWriteCapability: false);
            var registry = Registry(host);
            var result = await new MacroRuntime().RunAsync(
                Compile("dir_create \"denied\"\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-CAPABILITY" &&
                !Directory.Exists(Path.Combine(host.Root, "denied")),
                "advanced capability denial");
        });

        await check("advanced listing rejects oversized host collections", async () =>
        {
            using var host = new StorageTestHost { ReturnOversizedList = true };
            var registry = Registry(host);
            var result = await new MacroRuntime().RunAsync(
                Compile("local files = file_list(\"data\")\nlog \"bad\"\n", registry),
                registry, host);
            Assert(result.Status == MacroRunStatus.BudgetExceeded &&
                result.ErrorCode == "MM2-E-PROVIDER-STORAGE-BUDGET" &&
                host.Trace.Count == 0, "oversized list boundary");
        });

        await check("legacy file host remains source-compatible and exposes old surface only", async () =>
        {
            using var root = new TemporaryRoot();
            var host = new LegacyStorageHost(root.Path);
            var descriptors = StorageProvider.CreateDescriptors(host);
            Assert(descriptors.Any(x => x.SourceName == "file_exists") &&
                descriptors.All(x => x.SourceName != "file_list" &&
                    x.SourceName != "file_copy" && x.SourceName != "dir_create"),
                "legacy host unexpectedly required advanced interface");
            var registry = new CommandRegistry();
            StorageProvider.Register(registry, host);
            var result = await new MacroRuntime().RunAsync(
                Compile("log text(file_exists(\"missing.txt\"))\n", registry),
                registry, host);
            Assert(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:false" }), "legacy host execution");
        });

        await check("all advanced storage exports carry rich metadata", () =>
        {
            using var host = new StorageTestHost();
            var names = new[] {
                "dir_exists", "file_list", "dir_list", "path_combine", "path_name",
                "path_directory", "path_extension", "dir_create", "dir_delete",
                "file_copy", "file_move", "file_delete"
            };
            var descriptors = StorageProvider.CreateDescriptors(host);
            foreach (string name in names)
            {
                var descriptor = descriptors.Single(x => x.SourceName == name);
                Assert(descriptor.EditorMetadata != null &&
                    descriptor.EditorMetadata.Arguments.Length != 0 &&
                    descriptor.EditorMetadata.Returns.Length != 0 &&
                    descriptor.EditorMetadata.Errors.Length != 0,
                    "advanced storage metadata: " + name);
            }
            return Task.CompletedTask;
        });
    }

    private static CommandRegistry Registry(StorageTestHost host)
    {
        var registry = new CommandRegistry();
        StorageProvider.Register(registry, host);
        return registry;
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success && result.Program != null,
            "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class TemporaryRoot : IDisposable
    {
        internal TemporaryRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "MiniMacro2LegacyStorage", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        internal string Path { get; }
        public void Dispose()
        {
            try { Directory.Delete(Path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class LegacyStorageHost : IExecutionHost, IFileStorageActions
    {
        private readonly string _root;
        internal LegacyStorageHost(string root) { _root = root; }
        internal List<string> Trace { get; } = new();
        public IReadOnlyCollection<string> Capabilities { get; } =
            new[] { "storage.files.read", "storage.files.write" };

        public Task WaitAsync(TimeSpan duration, CancellationToken token)
            => Task.CompletedTask;

        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Trace.Add("LOG:" + message);
            return Task.CompletedTask;
        }

        public Task<bool> FileExistsAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(File.Exists(Resolve(path)));
        }

        public Task<string> ReadTextAsync(string path, CancellationToken token)
            => Task.FromResult(File.ReadAllText(Resolve(path)));

        public Task WriteTextAsync(string path, string text, CancellationToken token)
        {
            File.WriteAllText(Resolve(path), text);
            return Task.CompletedTask;
        }

        public Task AppendTextAsync(string path, string text, CancellationToken token)
        {
            File.AppendAllText(Resolve(path), text);
            return Task.CompletedTask;
        }

        private string Resolve(string path)
        {
            string prefix = System.IO.Path.GetFullPath(_root)
                + System.IO.Path.DirectorySeparatorChar;
            string candidate = System.IO.Path.GetFullPath(System.IO.Path.Combine(_root, path));
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Path escapes legacy test root");
            return candidate;
        }
    }
}
