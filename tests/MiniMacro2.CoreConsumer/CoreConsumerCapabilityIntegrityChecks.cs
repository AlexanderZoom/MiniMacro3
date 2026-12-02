using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Consumer ABI test without the optional Automation assembly.</summary>
internal static class CoreConsumerCapabilityIntegrityChecks
{
    internal static async Task RunAsync()
    {
        int invoked = 0;
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("consumer.capability", "1", "emit", "emit",
            CommandKind.Action, 0, 0, "сеть.согласие", (_, _) =>
            {
                invoked++;
                return Task.FromResult(MacroValue.Unit);
            }));
        var compilation = new MacroCompiler().Compile("log 'before'\nemit\n", registry);
        Require(compilation.Success, "consumer compilation");
        var host = new IntegrityHost { Offered = new[] { "сеть.согласие" } };
        var success = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        Require(success.Status == MacroRunStatus.Completed && invoked == 1 &&
            host.Logs.SequenceEqual(new[] { "before" }), "valid Unicode inventory executes");

        host.Logs.Clear();
        host.Offered = new[] { "сеть.согласие", "сеть.согласие" };
        var duplicate = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        Require(duplicate.ErrorCode == "MM2-E-PREFLIGHT" && duplicate.Status == MacroRunStatus.Faulted
            && invoked == 1 && host.Logs.Count == 0, "duplicate fails before CoreConsumer effects");

        host.Offered = new[] { "сеть.согласие" };
        host.AfterLog = () => host.Offered = new[] { "сеть.согласие", "invalid\uD800" };
        var revoked = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        Require(revoked.ErrorCode == "MM2-E-HOST-CAPABILITY" && invoked == 1
            && host.Logs.SequenceEqual(new[] { "before" }),
            "late invalid host inventory cannot authorize plugin callback");

        try
        {
            _ = new CommandDescriptor("consumer.capability", "1", "host", "invalidhost",
                CommandKind.Action, 0, 0, "", (IExecutionHost _, IReadOnlyList<MacroValue> __,
                    CancellationToken ___) => Task.FromResult(MacroValue.Unit),
                requiredHostInterface: typeof(IReadOnlyList<>));
            throw new InvalidOperationException("Accepted open generic host interface");
        }
        catch (ArgumentException ex) when (ex.ParamName == "requiredHostInterface") { }
        Console.WriteLine("CoreConsumer capability identifier and host interface integrity PASS");
    }

    private static void Require(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException(why);
    }

    private sealed class IntegrityHost : IExecutionHost
    {
        internal IReadOnlyCollection<string> Offered { get; set; } = Array.Empty<string>();
        internal List<string> Logs { get; } = new List<string>();
        internal Action? AfterLog { get; set; }
        public IReadOnlyCollection<string> Capabilities => Offered;
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Logs.Add(message);
            AfterLog?.Invoke();
            return Task.CompletedTask;
        }
    }
}
