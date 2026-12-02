using System.IO;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Storage;

internal static class StorageProviderTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("storage provider is opt-in and absent from a plain Core catalog", () =>
        {
            var result = new MacroCompiler().Compile("log file_read(\"x\")\n",
                new CommandRegistry());
            Assert(!result.Success && result.Program == null, "storage unexpectedly auto-registered");
            Assert(result.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-FUNCTION"),
                "missing storage diagnostic");
            return Task.CompletedTask;
        });

        await check("file provider performs scoped write append exists and read", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var compiled = Compile("""
                file_write "notes/a.txt", "hello"
                file_append "notes/a.txt", " world"
                log text(file_exists("notes/a.txt"))
                log file_read("notes/a.txt")
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "file storage run");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:hello world" }),
                "file storage trace: " + string.Join(",", host.Trace));
            Assert(File.ReadAllText(Path.Combine(host.Root, "notes", "a.txt")) == "hello world",
                "real scoped file content");
        });

        await check("file provider refuses host path escape without outside write", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            string outside = Path.GetFullPath(Path.Combine(host.Root, "..", "escape.txt"));
            if (File.Exists(outside)) File.Delete(outside);
            var run = await new MacroRuntime().RunAsync(
                Compile("file_write \"../escape.txt\", \"bad\"\nlog \"bad\"\n", registry),
                registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-HOST",
                "path escape status");
            Assert(!File.Exists(outside) && host.Trace.Count == 0, "path escape wrote outside scope");
        });

        await check("file write is blocked before effect when capability is missing", async () =>
        {
            using var host = new StorageTestHost(includeWriteCapability: false);
            var registry = Registry(host);
            var run = await new MacroRuntime().RunAsync(
                Compile("file_write \"a.txt\", \"bad\"\n", registry), registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing &&
                run.ErrorCode == "MM2-E-CAPABILITY", "missing storage capability");
            Assert(!File.Exists(Path.Combine(host.Root, "a.txt")), "capability denial wrote file");
        });

        await check("file read result budget fails closed", async () =>
        {
            using var host = new StorageTestHost { ReturnOversizedRead = true };
            var registry = Registry(host);
            var run = await new MacroRuntime().RunAsync(
                Compile("local x = file_read(\"large.txt\")\nlog \"bad\"\n", registry),
                registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded &&
                run.ErrorCode == "MM2-E-PROVIDER-STORAGE-BUDGET", "file result budget");
            Assert(host.Trace.Count == 0, "oversized read allowed later log");
        });

        await check("JSON parse and stringify preserve nested arrays dictionaries and Unicode", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var compiled = Compile("""
                local value = json_parse("{\"b\":[2,true],\"a\":\"Привет\"}")
                log value["a"]
                log text(value["b"][0])
                log json_stringify(value)
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "json roundtrip status");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:Привет", "LOG:2", "LOG:{\"a\":\"Привет\",\"b\":[2,true]}"
            }), "json roundtrip trace: " + string.Join(",", host.Trace));
        });

        await check("JSON invalid null duplicate keys and duration stringify are catchable", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var compiled = Compile("""
                try { local x = json_parse("null") } catch (code, message) { log code }
                try { local y = json_parse("{\"x\":1,\"x\":2}") } catch (code, message) { log code }
                try { local z = json_stringify(1s) } catch (code, message) { log code }
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "json error catch status");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:MM2-E-PROVIDER-STORAGE-JSON",
                "LOG:MM2-E-PROVIDER-STORAGE-JSON",
                "LOG:MM2-E-PROVIDER-STORAGE-JSON"
            }), "json error trace");
        });

        await check("JSON output expansion is bounded through public provider API", async () =>
        {
            var stringify = StorageProvider.CreateJsonDescriptors()
                .Single(x => x.SourceName == "json_stringify");
            var input = MacroValue.From(new string('\n', 600_000));
            try
            {
                await stringify.Invoke(new[] { input }, CancellationToken.None);
                throw new InvalidOperationException("oversized JSON output accepted");
            }
            catch (ProviderCommandException error)
            {
                Assert(error.Code == "MM2-E-PROVIDER-STORAGE-BUDGET",
                    "json output budget code");
            }
        });

        await check("persistent values survive runs preserve immutable aliases and use default", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            var first = await new MacroRuntime().RunAsync(Compile("""
                save_value "settings", {"rows":[1,2]}
                """, registry), registry, host);
            Assert(first.Status == MacroRunStatus.Completed, "persistent save");
            var second = await new MacroRuntime().RunAsync(Compile("""
                local copy = load_value("settings", {})
                copy["rows"][0] = 9
                log text(copy["rows"][0])
                log text(load_value("settings", {})["rows"][0])
                log text(load_value("missing", 42))
                """, registry), registry, host);
            Assert(second.Status == MacroRunStatus.Completed, "persistent load");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:9", "LOG:1", "LOG:42" }),
                "persistent trace: " + string.Join(",", host.Trace));
        });

        await check("storage argument types and arity reject known invalid calls", () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            foreach (string source in new[] {
                "log file_read(1)\n",
                "file_write \"x\", 1\n",
                "log json_parse(1)\n",
                "log json_parse()\n",
                "log file_exists(\"a\", \"b\")\n"
            })
            {
                var result = new MacroCompiler().Compile(source, registry);
                Assert(!result.Success && result.Program == null, "invalid storage call compiled");
                Assert(result.Diagnostics.Any(d =>
                    d.Code == "MM2-E-ARGTYPE" || d.Code == "MM2-E-ARGCOUNT"),
                    "invalid storage diagnostic");
            }
            return Task.CompletedTask;
        });

        await check("storage provider observes cancellation before file mutation", async () =>
        {
            using var host = new StorageTestHost();
            var registry = Registry(host);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var run = await new MacroRuntime().RunAsync(
                Compile("file_write \"cancel.txt\", \"bad\"\n", registry),
                registry, host, cancellationToken: stop.Token);
            Assert(run.Status == MacroRunStatus.Cancelled, "storage cancellation");
            Assert(!File.Exists(Path.Combine(host.Root, "cancel.txt")),
                "cancelled storage mutation");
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
        Assert(result.Success, "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class StorageTestHost : IExecutionHost, IAdvancedFileStorageActions,
    IPersistentValueActions, IDisposable
{
    private readonly Dictionary<string, MacroValue> _values =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _capabilities;

    internal StorageTestHost(bool includeWriteCapability = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "MiniMacro2StorageTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        _capabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "storage.files.read", "storage.values.read", "storage.values.write"
        };
        if (includeWriteCapability) _capabilities.Add("storage.files.write");
    }

    internal string Root { get; }
    internal List<string> Trace { get; } = new();
    internal bool ReturnOversizedRead { get; set; }
    internal bool ReturnOversizedList { get; set; }
    public IReadOnlyCollection<string> Capabilities => _capabilities;

    public Task WaitAsync(TimeSpan duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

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

    public async Task<string> ReadTextAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ReturnOversizedRead) return new string('x', 1_048_577);
        return await File.ReadAllTextAsync(Resolve(path), token);
    }

    public async Task WriteTextAsync(string path, string text, CancellationToken token)
    {
        string target = Resolve(path);
        string? directory = Path.GetDirectoryName(target);
        if (directory != null) Directory.CreateDirectory(directory);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, text, token);
        File.Move(temporary, target, true);
    }

    public async Task AppendTextAsync(string path, string text, CancellationToken token)
    {
        string target = Resolve(path);
        string? directory = Path.GetDirectoryName(target);
        if (directory != null) Directory.CreateDirectory(directory);
        await File.AppendAllTextAsync(target, text, token);
    }

    public Task<bool> DirectoryExistsAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Directory.Exists(Resolve(path)));
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ReturnOversizedList)
            return Task.FromResult<IReadOnlyList<string>>(
                Enumerable.Range(0, 4097).Select(i => "item" + i + ".txt").ToArray());
        string target = Resolve(path);
        IReadOnlyList<string> result = Directory.Exists(target)
            ? Directory.GetFiles(target).Select(Relative).Reverse().ToArray()
            : Array.Empty<string>();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string path,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = Resolve(path);
        IReadOnlyList<string> result = Directory.Exists(target)
            ? Directory.GetDirectories(target).Select(Relative).Reverse().ToArray()
            : Array.Empty<string>();
        return Task.FromResult(result);
    }

    public Task<string> CombinePathAsync(string left, string right, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Relative(Resolve(Path.Combine(left, right))));
    }

    public Task<string> GetNameAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = Resolve(path).TrimEnd(Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        return Task.FromResult(Path.GetFileName(target));
    }

    public Task<string> GetDirectoryAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? directory = Path.GetDirectoryName(Resolve(path));
        if (directory == null) throw new InvalidOperationException("Path has no directory");
        return Task.FromResult(Relative(directory));
    }

    public Task<string> GetExtensionAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Path.GetExtension(Resolve(path)));
    }

    public Task CreateDirectoryAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Resolve(path));
        return Task.CompletedTask;
    }

    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.Delete(Resolve(path), recursive);
        return Task.CompletedTask;
    }

    public Task CopyFileAsync(string source, string destination, bool overwrite,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = Resolve(destination);
        string? directory = Path.GetDirectoryName(target);
        if (directory != null) Directory.CreateDirectory(directory);
        File.Copy(Resolve(source), target, overwrite);
        return Task.CompletedTask;
    }

    public Task MoveFileAsync(string source, string destination, bool overwrite,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = Resolve(destination);
        string? directory = Path.GetDirectoryName(target);
        if (directory != null) Directory.CreateDirectory(directory);
        File.Move(Resolve(source), target, overwrite);
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        File.Delete(Resolve(path));
        return Task.CompletedTask;
    }

    public Task SaveValueAsync(string name, MacroValue value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _values[name] = value;
        return Task.CompletedTask;
    }

    public Task<MacroValue?> LoadValueAsync(string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _values.TryGetValue(name, out MacroValue? value);
        return Task.FromResult(value);
    }

    private string Relative(string fullPath)
    {
        string relative = Path.GetRelativePath(Root, fullPath)
            .Replace(Path.DirectorySeparatorChar, '/');
        return relative.Length == 0 ? "." : relative;
    }

    private string Resolve(string path)
    {
        string fullRoot = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(Root,
            path.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(fullRoot, StringComparison.Ordinal))
            throw new InvalidOperationException("Path escapes test storage root");
        return candidate;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
