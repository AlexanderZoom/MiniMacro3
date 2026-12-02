using System.Text;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// Compiled-program declaration indexing and entry-scoped, concurrency-safe
/// preflight caching. A cache hit must never skip live host or catalog checks.
/// </summary>
internal static class CompiledProgramDispatchTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Forward declaration chain dispatches without repeated name scans", async () =>
        {
            var source = new StringBuilder("run Step0()\n");
            for (int i = 0; i < 39; i++)
                source.Append("proc Step").Append(i).Append("() { run Step")
                    .Append(i + 1).Append("() }\n");
            source.Append("proc Step39() { log 'indexed' }\n");
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(source.ToString(), registry);
            Require(compiled.Success, "forward declarations compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:indexed" }), "exactly one terminal effect");
        });

        await check("Entry-specific preflight never uses another entry's cached capabilities", async () =>
        {
            var registry = CreateRegistry();
            var program = CompileEntries(registry);
            var alpha = WithCapability("cap-alpha");
            var beta = WithCapability("cap-beta");
            var runtime = new MacroRuntime();
            for (int i = 0; i < 6; i++)
            {
                var first = await runtime.RunAsync(program, registry, alpha, entryName: "Alpha");
                var second = await runtime.RunAsync(program, registry, beta, entryName: "Beta");
                Require(first.Status == MacroRunStatus.Completed &&
                    second.Status == MacroRunStatus.Completed, "selected entry permits its own capability");
            }
            Require(alpha.Trace.SequenceEqual(Enumerable.Repeat("LOG:alpha", 6)) &&
                beta.Trace.SequenceEqual(Enumerable.Repeat("LOG:beta", 6)), "no cross-entry effects");
            var denied = await runtime.RunAsync(program, registry, alpha, entryName: "Beta");
            Require(denied.Status == MacroRunStatus.CapabilityMissing &&
                alpha.Trace.Count == 6, "cached beta preflight still rejects wrong host");
        });

        await check("Implicit script preflight remains separate from selectable macros", async () =>
        {
            var registry = CreateRegistry();
            var compiled = new MacroCompiler().Compile(
                "log 'root'\nmacro Alpha() { alpha_action\nlog 'alpha' }\n" +
                "macro Beta() { beta_action\nlog 'beta' }\n", registry);
            Require(compiled.Success, "independent implicit script");
            var runtime = new MacroRuntime();
            var host = new RecordingHost();
            for (int i = 0; i < 3; i++)
            {
                var result = await runtime.RunAsync(compiled.Program!, registry, host);
                Require(result.Status == MacroRunStatus.Completed, "script does not require macro capabilities");
            }
            Require(host.Trace.SequenceEqual(Enumerable.Repeat("LOG:root", 3)), "script only");
            var denied = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Alpha");
            Require(denied.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 3,
                "macro preflight still rejects missing alpha capability");
        });

        await check("Shared compiled program admits overlapping isolated entries and hosts", async () =>
        {
            var registry = CreateRegistry();
            var program = CompileEntries(registry);
            var runtime = new MacroRuntime();
            var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered = 0;
            var tasks = Enumerable.Range(0, 48).Select(async i =>
            {
                bool alpha = i % 2 == 0;
                var host = new PausingCapabilityHost(alpha ? "cap-alpha" : "cap-beta",
                    resume.Task, () => Interlocked.Increment(ref entered));
                var result = await runtime.RunAsync(program, registry, host,
                    entryName: alpha ? "Alpha" : "Beta");
                Require(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(
                    new[] { alpha ? "alpha" : "beta" }), "isolated overlapping entry");
                return result.RunId;
            }).ToArray();
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(6);
                while (Volatile.Read(ref entered) != tasks.Length && DateTime.UtcNow < deadline)
                    await Task.Delay(5);
                Require(Volatile.Read(ref entered) == tasks.Length &&
                    registry.ActivitySnapshot().ActiveSessions == tasks.Length,
                    "all runs overlap at distinct host callbacks before release");
            }
            finally { resume.TrySetResult(true); }
            var ids = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
            Require(ids.Distinct().Count() == ids.Length, "each run receives a unique ID");
            Require(registry.ActivitySnapshot().ActiveSessions == 0, "all registry leases drained");
        });

        await check("Cached preflight cannot bypass catalog revision checks", async () =>
        {
            var registry = CreateRegistry();
            var program = CompileEntries(registry);
            var runtime = new MacroRuntime();
            var firstHost = WithCapability("cap-alpha");
            var first = await runtime.RunAsync(program, registry, firstHost, entryName: "Alpha");
            Require(first.Status == MacroRunStatus.Completed, "seed preflight cache");
            registry.ReplaceProvider("cap-alpha-provider", new[] { NewAction("alpha_action",
                "cap-alpha", "cap-alpha-provider", "2") });
            var staleHost = WithCapability("cap-alpha");
            var stale = await runtime.RunAsync(program, registry, staleHost, entryName: "Alpha");
            Require(stale.Status == MacroRunStatus.CatalogMismatch && staleHost.Trace.Count == 0,
                "stale compiled snapshot refused before any effect");
            var updated = CompileEntries(registry);
            var renewed = await runtime.RunAsync(updated, registry, staleHost, entryName: "Alpha");
            Require(renewed.Status == MacroRunStatus.Completed &&
                staleHost.Trace.SequenceEqual(new[] { "LOG:alpha" }), "new catalog compiles normally");
        });

        await check("Invalid and case-mismatched entry names cannot populate a preflight bypass", async () =>
        {
            var registry = CreateRegistry();
            var program = CompileEntries(registry);
            var host = WithCapability("cap-alpha");
            var runtime = new MacroRuntime();
            foreach (var name in new[] { "alpha", "ALPHA", "Missing", "", "Beta " })
            {
                var result = await runtime.RunAsync(program, registry, host, entryName: name);
                Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY",
                    "unknown macro rejected before preflight");
            }
            Require(host.Trace.Count == 0, "invalid selection never executes a host operation");
            var correct = await runtime.RunAsync(program, registry, host, entryName: "Alpha");
            Require(correct.Status == MacroRunStatus.Completed && host.Trace.Count == 1,
                "invalid requests do not poison a valid entry");
        });

        await check("Large uncalled procedure catalog causes no extra host requirements", async () =>
        {
            var registry = CreateRegistry();
            var source = new StringBuilder("log 'allowed'\n");
            for (int i = 0; i < 160; i++)
                source.Append("proc Unused").Append(i).Append("() { beta_action }\n");
            var compiled = new MacroCompiler().Compile(source.ToString(), registry);
            Require(compiled.Success, "uncalled catalog compiles");
            var host = WithCapability("cap-alpha");
            var runtime = new MacroRuntime();
            for (int i = 0; i < 3; i++)
            {
                var run = await runtime.RunAsync(compiled.Program!, registry, host);
                Require(run.Status == MacroRunStatus.Completed, "uncalled declarations excluded");
            }
            Require(host.Trace.SequenceEqual(Enumerable.Repeat("LOG:allowed", 3)),
                "unused plugin side effects never executed");
        });
    }

    private static CommandRegistry CreateRegistry()
    {
        var registry = new CommandRegistry();
        registry.RegisterProviders(new[]
        {
            new[] { NewAction("alpha_action", "cap-alpha", "cap-alpha-provider", "1") },
            new[] { NewAction("beta_action", "cap-beta", "cap-beta-provider", "1") }
        });
        return registry;
    }

    private static CommandDescriptor NewAction(string sourceName, string capability,
        string providerId, string version) => new CommandDescriptor(providerId, version,
            sourceName, sourceName, CommandKind.Action, 0, 0, capability,
            (args, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(MacroValue.Unit);
            });

    private static CompiledProgram CompileEntries(CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(
            "macro Alpha() { alpha_action\nlog 'alpha' }\n" +
            "macro Beta() { beta_action\nlog 'beta' }\n", registry);
        Require(compiled.Success, "entries compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static RecordingHost WithCapability(string capability)
    {
        var host = new RecordingHost();
        host.CapabilitySet.Clear();
        host.CapabilitySet.Add(capability);
        return host;
    }

    private sealed class PausingCapabilityHost : IExecutionHost
    {
        private readonly Task _resume;
        private readonly Action _onLogStart;
        internal PausingCapabilityHost(string capability, Task resume, Action onLogStart)
        {
            Capabilities = new[] { capability };
            _resume = resume;
            _onLogStart = onLogStart;
        }
        public IReadOnlyCollection<string> Capabilities { get; }
        internal List<string> Trace { get; } = new List<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public async Task LogAsync(string message, CancellationToken token)
        {
            _onLogStart();
            await _resume.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            Trace.Add(message);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
