using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Black-box proof of bounded host capability inspection through public Core API.</summary>
internal static class CoreConsumerHostCapabilitySnapshotChecks
{
    internal static async Task RunAsync()
    {
        int effects = 0;
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("consumer.probe", "1", "notify", "notify",
            CommandKind.Action, 0, 0, "audio", (arguments, token) =>
            {
                effects++;
                return Task.FromResult(MacroValue.Unit);
            }));
        var compiled = new MacroCompiler().Compile("log 'begin'\nnotify\n", registry);
        Require(compiled.Success, "compile independent capability scenario");
        var host = new CapabilityHost { Advertised = new[] { "audio" } };
        var positive = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(positive.Status == MacroRunStatus.Completed && effects == 1
            && host.Messages.SequenceEqual(new[] { "begin" }), "bounded positive consumer");

        int enumerated = 0;
        IEnumerable<string> Unbounded()
        {
            while (true) { enumerated++; yield return "audio"; }
        }
        host.Messages.Clear();
        host.Advertised = new Untrusted(1, Unbounded);
        var denied = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(denied.Status == MacroRunStatus.Faulted && denied.ErrorCode == "MM2-E-PREFLIGHT"
            && enumerated == 2 && effects == 1 && host.Messages.Count == 0,
            "consumer rejects endless enumeration before any host effect");

        host.Advertised = new[] { "audio" };
        host.AfterLog = () => host.Advertised = Array.Empty<string>();
        var revoked = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(revoked.Status == MacroRunStatus.CapabilityMissing
            && revoked.ErrorCode == "MM2-E-CAPABILITY" && effects == 1
            && host.Messages.SequenceEqual(new[] { "begin" }),
            "consumer rechecks capability before plugin callback");

        var pure = new MacroCompiler().Compile("log 'pure'\n", registry);
        Require(pure.Success, "compile pure log");
        host.AfterLog = null;
        host.Messages.Clear();
        host.Advertised = new Untrusted(() => throw new InvalidOperationException("private"),
            () => Array.Empty<string>());
        var withoutPlugin = await new MacroRuntime().RunAsync(pure.Program!, registry, host);
        Require(withoutPlugin.Status == MacroRunStatus.Completed
            && host.Messages.SequenceEqual(new[] { "pure" }),
            "no capability access for independent built-in log");
        Console.WriteLine("CoreConsumer host capability snapshot PASS");
    }

    private static void Require(bool success, string why)
    {
        if (!success) throw new InvalidOperationException(why);
    }

    private sealed class CapabilityHost : IExecutionHost
    {
        internal IReadOnlyCollection<string> Advertised { get; set; } = Array.Empty<string>();
        internal Action? AfterLog { get; set; }
        internal List<string> Messages { get; } = new List<string>();
        public IReadOnlyCollection<string> Capabilities => Advertised;
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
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
        private readonly Func<IEnumerable<string>> _iterator;
        internal Untrusted(int count, Func<IEnumerable<string>> iterator) : this(() => count, iterator) { }
        internal Untrusted(Func<int> count, Func<IEnumerable<string>> iterator)
        {
            _count = count;
            _iterator = iterator;
        }
        public int Count => _count();
        public IEnumerator<string> GetEnumerator() => _iterator().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
