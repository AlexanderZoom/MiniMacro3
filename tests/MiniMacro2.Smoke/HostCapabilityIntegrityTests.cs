using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Reject inconsistent advertised host permissions before provider effects.</summary>
internal static class HostCapabilityIntegrityTests
{
    private static void Require(bool condition, string explanation)
    {
        if (!condition) throw new InvalidOperationException(explanation);
    }

    private static (CommandRegistry Registry, CompiledProgram Program, List<string> Effects)
        Fixture(string script, string capability = "audio")
    {
        var effects = new List<string>();
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("cap.integrity", "1", "use", "usecap",
            CommandKind.Action, 0, 0, capability, (_, _) =>
            {
                effects.Add("plugin");
                return Task.FromResult(MacroValue.Unit);
            }));
        var result = new MacroCompiler().Compile(script, registry);
        Require(result.Success, "fixture must compile");
        return (registry, result.Program!, effects);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Repeated host capability names cannot preflight plugin authorization", async () =>
        {
            var (registry, program, effects) = Fixture("log 'no-effect'\nusecap\n");
            var host = new Host { Advertised = new[] { "audio", "audio" } };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT" && result.Status == MacroRunStatus.Faulted
                && host.Logs.Count == 0 && effects.Count == 0, "duplicate inventory denied before effects");
        });
        await check("Late host capability duplication denies callback after earlier log", async () =>
        {
            var (registry, program, effects) = Fixture("log 'before'\nusecap\n");
            var host = new Host { Advertised = new[] { "audio" } };
            host.AfterLog = () => host.Advertised = new[] { "audio", "audio" };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-HOST-CAPABILITY" && result.Status == MacroRunStatus.Faulted
                && host.Logs.SequenceEqual(new[] { "before" }) && effects.Count == 0,
                "revoked integrity after preflight must deny provider invocation");
        });
        await check("Invalid host capability names reject whitespace, control and malformed Unicode", async () =>
        {
            foreach (string invalid in new[] { "audio bad", "bad\tname", "bad\u0000name", "broken\uD800" })
            {
                var (registry, program, effects) = Fixture("usecap\n");
                var host = new Host { Advertised = new[] { "audio", invalid } };
                var result = await new MacroRuntime().RunAsync(program, registry, host);
                Require(result.ErrorCode == "MM2-E-PREFLIGHT" && result.Status == MacroRunStatus.Faulted
                    && !result.ErrorMessage.Contains("broken") && effects.Count == 0,
                    "malformed inventory is neither trusted nor leaked");
            }
        });
        await check("Host and plugin agree on valid non-ASCII capability identifiers", async () =>
        {
            var (registry, program, effects) = Fixture("usecap\n", "сеть.разрешено");
            var host = new Host { Advertised = new[] { "сеть.разрешено", "other" } };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Completed && effects.SequenceEqual(new[] { "plugin" }),
                "valid Unicode capability remains interoperable");
        });
        await check("Host capability Current failure is safely redacted and has no side effects", async () =>
        {
            var (registry, program, effects) = Fixture("usecap\n");
            var host = new Host { Advertised = new BrokenCapabilities(BrokenPoint.Current) };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT" && effects.Count == 0
                && !result.ErrorMessage.Contains("private-host-secret"), "host iterator exception isolated");
        });
        await check("Host capability Dispose failure cannot bypass preflight", async () =>
        {
            var (registry, program, effects) = Fixture("usecap\n");
            var host = new Host { Advertised = new BrokenCapabilities(BrokenPoint.Dispose) };
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-PREFLIGHT" && effects.Count == 0
                && !result.ErrorMessage.Contains("private-host-secret"), "iterator cleanup exception isolated");
        });
        await check("Late host enumeration failure denies plugin after earlier safe action", async () =>
        {
            var (registry, program, effects) = Fixture("log 'before'\nusecap\n");
            var host = new Host { Advertised = new[] { "audio" } };
            host.AfterLog = () => host.Advertised = new BrokenCapabilities(BrokenPoint.MoveNext);
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-HOST-CAPABILITY" && effects.Count == 0
                && host.Logs.SequenceEqual(new[] { "before" })
                && !result.ErrorMessage.Contains("private-host-secret"), "late fault isolated");
        });
        await check("Open generic host interface is refused before registering plugin", () =>
        {
            try
            {
                _ = new CommandDescriptor("cap.integrity", "1", "bad", "badhost",
                    CommandKind.Action, 0, 0, "", (IExecutionHost _, IReadOnlyList<MacroValue> __,
                        CancellationToken ___) => Task.FromResult(MacroValue.Unit),
                    requiredHostInterface: typeof(IEnumerable<>));
                throw new InvalidOperationException("Open generic host requirement was accepted");
            }
            catch (ArgumentException ex) when (ex.ParamName == "requiredHostInterface") { }
            return Task.CompletedTask;
        });
        await check("Closed host interface contract is checked before plugin effects", async () =>
        {
            int invoked = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("cap.integrity", "1", "closed", "closedhost",
                CommandKind.Action, 0, 0, "", (IExecutionHost _, IReadOnlyList<MacroValue> __,
                    CancellationToken ___) =>
                {
                    invoked++;
                    return Task.FromResult(MacroValue.Unit);
                }, requiredHostInterface: typeof(IDisposable)));
            var compiled = new MacroCompiler().Compile("closedhost\n", registry);
            Require(compiled.Success, "compile closed interface");
            var denied = await new MacroRuntime().RunAsync(compiled.Program!, registry, new Host());
            Require(denied.ErrorCode == "MM2-E-HOST-CONTRACT" && invoked == 0,
                "missing closed interface must deny before callback");
        });
    }

    private sealed class Host : IExecutionHost
    {
        internal IReadOnlyCollection<string> Advertised { get; set; } = Array.Empty<string>();
        internal List<string> Logs { get; } = new List<string>();
        internal Action? AfterLog { get; set; }
        public IReadOnlyCollection<string> Capabilities => Advertised;
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Logs.Add(message);
            AfterLog?.Invoke();
            return Task.CompletedTask;
        }
    }

    private enum BrokenPoint { Current, Dispose, MoveNext }
    private sealed class BrokenCapabilities : IReadOnlyCollection<string>
    {
        private readonly BrokenPoint _where;
        internal BrokenCapabilities(BrokenPoint where) { _where = where; }
        public int Count => 1;
        public IEnumerator<string> GetEnumerator() => new BadEnumerator(_where);
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class BadEnumerator : IEnumerator<string>
        {
            private readonly BrokenPoint _where;
            private bool _advanced;
            internal BadEnumerator(BrokenPoint where) { _where = where; }
            public string Current => _where == BrokenPoint.Current
                ? throw new InvalidOperationException("private-host-secret") : "audio";
            object IEnumerator.Current => Current;
            public bool MoveNext()
            {
                if (_where == BrokenPoint.MoveNext)
                    throw new InvalidOperationException("private-host-secret");
                if (_advanced) return false;
                _advanced = true;
                return true;
            }
            public void Reset() { throw new NotSupportedException(); }
            public void Dispose()
            {
                if (_where == BrokenPoint.Dispose)
                    throw new InvalidOperationException("private-host-secret");
            }
        }
    }
}
