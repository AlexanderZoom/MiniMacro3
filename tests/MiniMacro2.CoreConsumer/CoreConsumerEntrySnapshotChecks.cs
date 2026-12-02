using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent public API acceptance: entry arguments are never enumerated.</summary>
internal static class CoreConsumerEntrySnapshotChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compilation = new MacroCompiler().Compile("macro Invoke(value) {\nlog value\n}\n", registry);
        Require(compilation.Success && compilation.Program != null, "entry fixture compiles");
        var output = new List<string>();
        var host = new SnapshotConsumerHost(output);
        var input = new PublicList(1, index => MacroValue.From("safe"));
        var options = new MacroExecutionOptions { EntryName = "Invoke", EntryArguments = input };
        var accepted = await new MacroRuntime().RunWithOptionsAsync(compilation.Program!, registry, host, options);
        Require(accepted.Status == MacroRunStatus.Completed && output.SequenceEqual(new[] { "safe" }) &&
            input.Enumerations == 0 && input.IndexReads == 1 && input.CountReads == 1,
            "Core-only public API must accept indexed values without enumeration");

        int before = output.Count;
        var oversized = new PublicList(17, _ => throw new InvalidOperationException("must not access"));
        var denied = await new MacroRuntime().RunAsync(compilation.Program!, registry, host, "Invoke",
            entryArguments: oversized);
        Require(denied.Status == MacroRunStatus.Faulted && denied.ErrorCode == "MM2-E-ENTRY-ARGS"
            && denied.RunId != Guid.Empty && denied.Usage.HostOperations == 0
            && oversized.IndexReads == 0 && oversized.Enumerations == 0 && output.Count == before,
            "Core-only oversized list cannot execute or invoke hostile iterator");

        var broken = new PublicList(1, _ => throw new InvalidOperationException("private error"));
        var rejected = await new MacroRuntime().RunWithOptionsAsync(compilation.Program!, registry, host,
            new MacroExecutionOptions { EntryName = "Invoke", EntryArguments = broken });
        Require(rejected.Status == MacroRunStatus.Faulted && rejected.ErrorCode == "MM2-E-ENTRY-ARGS"
            && !rejected.ErrorMessage.Contains("private error", StringComparison.Ordinal)
            && broken.Enumerations == 0 && output.Count == before,
            "bad indexed list is a redacted failure without side effects");
        Require(registry.ActivitySnapshot().ActiveSessions == 0,
            "invalid entry input cannot retain a registry lease");
    }

    private static void Require(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
    }

    private sealed class PublicList : IReadOnlyList<MacroValue>
    {
        private readonly int _count;
        private readonly Func<int, MacroValue> _at;
        internal PublicList(int count, Func<int, MacroValue> at) { _count = count; _at = at; }
        internal int CountReads { get; private set; }
        internal int IndexReads { get; private set; }
        internal int Enumerations { get; private set; }
        public int Count { get { CountReads++; return _count; } }
        public MacroValue this[int index] { get { IndexReads++; return _at(index); } }
        public IEnumerator<MacroValue> GetEnumerator()
        {
            Enumerations++;
            throw new InvalidOperationException("enumeration forbidden");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class SnapshotConsumerHost : IExecutionHost
    {
        private readonly List<string> _output;
        internal SnapshotConsumerHost(List<string> output) { _output = output; }
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _output.Add(message);
            return Task.CompletedTask;
        }
    }
}
