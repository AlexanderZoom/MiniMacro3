using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Untrusted capability-catalog admission and invocation E2E.</summary>
internal static class HostCapabilitySnapshotTests
{
    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static (CommandRegistry Registry, CompiledProgram Program, List<string> Calls)
        Compile(string source)
    {
        var calls = new List<string>();
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("probe", "1", "signal", "signal",
            CommandKind.Action, 0, 0, "audio", (values, token) =>
            {
                calls.Add("SIGNAL");
                return Task.FromResult(MacroValue.Unit);
            }));
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success, "compile capability fixture");
        return (registry, compilation.Program!, calls);
    }

    private static IEnumerable<string> Flood(Action next)
    {
        while (true) { next(); yield return "audio"; }
    }

    private static IEnumerable<string> CancelDuringEnumeration(CancellationTokenSource source)
    {
        yield return "audio";
        source.Cancel();
        yield return "audio";
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host capability snapshot permits exact bounded catalog", async () =>
        {
            var (registry, program, calls) = Compile("signal\n");
            var names = Enumerable.Range(0, 511).Select(i => "extension_" + i)
                .Concat(new[] { "audio" }).ToArray();
            var host = new ProbeHost { Offered = names };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Completed && calls.SequenceEqual(new[] { "SIGNAL" }),
                "maximum valid inventory is supported");
        });

        await check("Host capability snapshot rejects oversized Count before iteration", async () =>
        {
            var (registry, program, calls) = Compile("log 'must-not-log'\nsignal\n");
            int enumerators = 0;
            var host = new ProbeHost
            {
                Offered = new Untrusted(513, () =>
            { enumerators++; return new[] { "audio" }; })
            };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT" && result.Status == MacroRunStatus.Faulted
                && enumerators == 0 && calls.Count == 0 && host.Messages.Count == 0,
                "oversized metadata denied before user enumeration and any host effect");
        });

        await check("Host capability snapshot bounds lying endless enumerator", async () =>
        {
            var (registry, program, calls) = Compile("signal\n");
            int yielded = 0;
            var host = new ProbeHost { Offered = new Untrusted(1, () => Flood(() => yielded++)) };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-PREFLIGHT"
                && yielded == 2 && calls.Count == 0, "enumeration stops at advertised count plus one");
        });

        await check("Host capability snapshot refuses truncated catalog", async () =>
        {
            var (registry, program, calls) = Compile("signal\n");
            var host = new ProbeHost { Offered = new Untrusted(2, () => new[] { "audio" }) };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-PREFLIGHT"
                && calls.Count == 0, "inconsistent declared count rejected before effects");
        });

        await check("Host capability snapshot redacts a failing Count", async () =>
        {
            var (registry, program, calls) = Compile("signal\n");
            var host = new ProbeHost
            {
                Offered = new Untrusted(() =>
                throw new InvalidOperationException("private-count-secret"),
                () => new[] { "audio" })
            };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT"
                && !result.ErrorMessage.Contains("private-count-secret") && calls.Count == 0,
                "host exception must not leak into public result");
        });

        await check("Host capability snapshot rejects and redacts failed iterator", async () =>
        {
            var (registry, program, calls) = Compile("signal\n");
            IEnumerable<string> Throws()
            {
                yield return "audio";
                throw new InvalidOperationException("private-iterator-secret");
            }
            var host = new ProbeHost { Offered = new Untrusted(2, Throws) };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT"
                && !result.ErrorMessage.Contains("private-iterator-secret") && calls.Count == 0,
                "broken host iterator cannot leak details or invoke command");
        });

        await check("Host capability snapshot observes post-preflight revocation", async () =>
        {
            var (registry, program, calls) = Compile("log 'first'\nsignal\n");
            var host = new ProbeHost { Offered = new[] { "audio" } };
            host.AfterLog = () => host.Offered = Array.Empty<string>();
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing
                && result.ErrorCode == "MM2-E-CAPABILITY"
                && host.Messages.SequenceEqual(new[] { "first" }) && calls.Count == 0,
                "revoked capability is rejected at invocation with no callback");
        });

        await check("Multi-capability authorization uses one coherent host inventory", async () =>
        {
            int effects = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("probe", "1", "multi", "multi",
                CommandKind.Action, 0, 0, "audio", (values, token) =>
                {
                    effects++;
                    return Task.FromResult(MacroValue.Unit);
                }, additionalCapabilities: new[] { "network" }));
            var compilation = new MacroCompiler().Compile("multi\n", registry);
            Require(compilation.Success, "compile two-capability action");
            int reads = 0;
            var host = new ProbeHost
            {
                OnCapabilities = () => ++reads % 2 == 1
                    ? new[] { "audio" } : new[] { "network" }
            };
            var denied = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
            Require(denied.ErrorCode == "MM2-E-CAPABILITY" && reads == 1 && effects == 0,
                "two separately advertised privileges must not combine into authorization");
        });

        await check("Host capability inventory corruption after preflight fails without callback", async () =>
        {
            var (registry, program, calls) = Compile("log 'before'\nsignal\n");
            var host = new ProbeHost { Offered = new[] { "audio" } };
            host.AfterLog = () => host.Offered = new Untrusted(2, () => new[] { "audio" });
            var denied = await new MacroRuntime().RunAsync(program, registry, host);
            Require(denied.Status == MacroRunStatus.Faulted
                && denied.ErrorCode == "MM2-E-HOST-CAPABILITY" && calls.Count == 0
                && host.Messages.SequenceEqual(new[] { "before" }),
                "late malformed metadata is a located host failure, not successful execution");
        });

        await check("Host capability enumeration cancellation stops without effects", async () =>
        {
            var (registry, program, calls) = Compile("log 'never'\nsignal\n");
            using var source = new CancellationTokenSource();
            var host = new ProbeHost { Offered = new Untrusted(2, () => CancelDuringEnumeration(source)) };
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: source.Token);
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED"
                && host.Messages.Count == 0 && calls.Count == 0,
                "enumeration cancellation has priority over preflight fault");
        });

        await check("Core-only log needs no host capability inventory", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log 'allowed'\n", registry);
            Require(compiled.Success, "compile pure logger");
            var host = new ProbeHost
            {
                Offered = new Untrusted(() =>
                throw new InvalidOperationException("capabilities-must-not-be-read"),
                () => Array.Empty<string>())
            };
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed
                && host.Messages.SequenceEqual(new[] { "allowed" }),
                "Core log does not query unrelated plugin capabilities");
        });
    }

    private sealed class ProbeHost : IExecutionHost
    {
        internal IReadOnlyCollection<string> Offered { get; set; } = Array.Empty<string>();
        internal readonly List<string> Messages = new List<string>();
        internal Action? AfterLog { get; set; }
        internal Func<IReadOnlyCollection<string>>? OnCapabilities { get; set; }
        public IReadOnlyCollection<string> Capabilities => OnCapabilities?.Invoke() ?? Offered;
        public Task WaitAsync(TimeSpan duration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Messages.Add(message);
            AfterLog?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class Untrusted : IReadOnlyCollection<string>
    {
        private readonly Func<int> _count;
        private readonly Func<IEnumerable<string>> _values;
        internal Untrusted(int count, Func<IEnumerable<string>> values)
            : this(() => count, values) { }
        internal Untrusted(Func<int> count, Func<IEnumerable<string>> values)
        {
            _count = count;
            _values = values;
        }
        public int Count => _count();
        public IEnumerator<string> GetEnumerator() => _values().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
