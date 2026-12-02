using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Untrusted public entry collections never control enumeration or host effects.</summary>
internal static class EntryArgumentSnapshotTests
{
    private const string Source = "macro Start(value) {\nlog value\n}\n";
    private const string PausedSource = "macro Start(value) {\nwait 1ms\nlog value\n}\n";

    private static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    private static (CommandRegistry Registry, CompiledProgram Program) Compile(string source = Source)
    {
        var registry = new CommandRegistry();
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success && result.Program != null, "test fixture must compile");
        return (registry, result.Program!);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Entry arguments use indexed snapshot, not divergent enumeration", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(1, _ => MacroValue.From("indexed"));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:indexed" }), "indexed value must execute");
            Require(list.CountReads == 1 && list.IndexReads == 1 && list.Enumerations == 0,
                "one bounded indexed read without third-party enumeration");
        });

        await check("Entry argument list exceeding 16 cannot reach its indexer or enumerator", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(17, _ => throw new Exception("index-leak"));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS",
                "bounded count rejection");
            Require(result.RunId != Guid.Empty && result.Usage.HostOperations == 0 &&
                list.IndexReads == 0 && list.Enumerations == 0 && host.Trace.Count == 0,
                "no allocation by reported count and no host effects");
        });

        await check("Maximum of sixteen indexed entry arguments remains supported", async () =>
        {
            string parameters = string.Join(", ", Enumerable.Range(0, 16).Select(i => "value" + i));
            var (registry, program) = Compile("macro Start(" + parameters + ") {\nlog text(value15)\n}\n");
            var list = new UntrustedList(16, i => MacroValue.From((double)i));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:15" }) && list.IndexReads == 16
                && list.CountReads == 1 && list.Enumerations == 0,
                "upper bound must be inclusive and every index read exactly once");
        });

        await check("Rejected public input never requests a physical host lease", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(17, _ => MacroValue.From("bad"));
            var host = new AdmissionCountingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.ErrorCode == "MM2-E-ENTRY-ARGS" && host.Admissions == 0 &&
                host.CapabilityReads == 0 && host.Logs == 0 &&
                registry.ActivitySnapshot().ActiveSessions == 0,
                "bad public input must not enter host admission or preflight");
        });

        await check("Negative public entry count cannot allocate or invoke host", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(-1, _ => MacroValue.From("never"));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS"
                && list.IndexReads == 0 && list.Enumerations == 0 && host.Trace.Count == 0,
                "negative count is a diagnostic, never a negative array length");
        });

        await check("Throwing entry Count produces redacted run diagnostic", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(1, _ => MacroValue.From("unused")) { FailCount = true };
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS"
                && !result.ErrorMessage.Contains("private-payload", StringComparison.Ordinal)
                && result.Usage.HostOperations == 0 && host.Trace.Count == 0,
                "Count exceptions cannot escape or leak details");
        });

        await check("Throwing entry indexer produces redacted run diagnostic", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(2, index => index == 0
                ? MacroValue.From("safe") : throw new InvalidOperationException("private-payload"));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS"
                && list.IndexReads == 2 && list.Enumerations == 0
                && !result.ErrorMessage.Contains("private-payload", StringComparison.Ordinal)
                && host.Trace.Count == 0, "inconsistent indexer cannot partially execute");
        });

        await check("Indexed null and Unit preserve typed entry diagnostics", async () =>
        {
            var (registry, program) = Compile();
            foreach (var value in new MacroValue[] { null!, MacroValue.Unit })
            {
                var list = new UntrustedList(1, _ => value);
                var host = new RecordingHost();
                var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                    entryArguments: list);
                Require(result.ErrorCode == "MM2-E-ENTRY-ARGTYPE" && host.Trace.Count == 0,
                    "snapshot must not bypass existing null/unit validation");
            }
        });

        await check("Public options and entry values are snapshotted before asynchronous wait", async () =>
        {
            var (registry, program) = Compile(PausedSource);
            var input = new List<MacroValue> { MacroValue.From("original") };
            var host = new PausingHost();
            var options = new MacroExecutionOptions
            {
                EntryName = "Start",
                EntryArguments = input,
                CaptureTrace = true
            };
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host, options);
            await host.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            input[0] = MacroValue.From("mutated");
            options.EntryArguments = new[] { MacroValue.From("replaced") };
            options.EntryName = "missing";
            host.ResumeWait.TrySetResult(true);
            var result = await pending;
            Require(result.Status == MacroRunStatus.Completed &&
                host.Logged.SequenceEqual(new[] { "original" }) && result.RunId != Guid.Empty,
                "asynchronous work must use original option and value snapshots");
        });

        await check("Legacy RunAsync freezes indexed arguments before asynchronous wait", async () =>
        {
            var (registry, program) = Compile(PausedSource);
            MacroValue indexed = MacroValue.From("first");
            var list = new UntrustedList(1, _ => indexed);
            var host = new PausingHost();
            var pending = new MacroRuntime().RunAsync(program, registry, host, "Start",
                entryArguments: list);
            await host.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            indexed = MacroValue.From("second");
            host.ResumeWait.TrySetResult(true);
            var result = await pending;
            Require(result.Status == MacroRunStatus.Completed &&
                host.Logged.SequenceEqual(new[] { "first" }) && list.IndexReads == 1 &&
                list.Enumerations == 0, "legacy API must snapshot before its first await");
        });

        await check("Already cancelled attempt never touches hostile entry list", async () =>
        {
            var (registry, program) = Compile();
            var list = new UntrustedList(1, _ => throw new Exception("must-not-read")) { FailCount = true };
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host, "Start",
                cancellationToken: cancellation.Token, entryArguments: list);
            Require(result.Status == MacroRunStatus.Cancelled && list.CountReads == 0 &&
                list.IndexReads == 0 && list.Enumerations == 0 && host.Trace.Count == 0,
                "cancellation precedence at public boundary");
        });
    }

    private sealed class UntrustedList : IReadOnlyList<MacroValue>
    {
        private readonly int _count;
        private readonly Func<int, MacroValue> _indexed;
        internal UntrustedList(int count, Func<int, MacroValue> indexed)
        {
            _count = count;
            _indexed = indexed;
        }
        internal bool FailCount { get; set; }
        internal int CountReads { get; private set; }
        internal int IndexReads { get; private set; }
        internal int Enumerations { get; private set; }
        public int Count
        {
            get
            {
                CountReads++;
                if (FailCount) throw new InvalidOperationException("private-payload");
                return _count;
            }
        }
        public MacroValue this[int index]
        {
            get { IndexReads++; return _indexed(index); }
        }
        public IEnumerator<MacroValue> GetEnumerator()
        {
            Enumerations++;
            throw new InvalidOperationException("untrusted enumerator must never be used");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class AdmissionCountingHost : IExecutionHost, IExecutionSessionLease
    {
        internal int Admissions { get; private set; }
        internal int CapabilityReads { get; private set; }
        internal int Logs { get; private set; }
        public IReadOnlyCollection<string> Capabilities
        {
            get { CapabilityReads++; return Array.Empty<string>(); }
        }
        public IDisposable? TryAcquireSession()
        {
            Admissions++;
            throw new InvalidOperationException("Physical admission must not be called");
        }
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Physical wait must not be called");
        public Task LogAsync(string message, CancellationToken cancellationToken)
        {
            Logs++;
            throw new InvalidOperationException("Physical log must not be called");
        }
    }

    private sealed class PausingHost : IExecutionHost
    {
        internal TaskCompletionSource<bool> WaitStarted { get; } =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> ResumeWait { get; } =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> Logged { get; } = new List<string>();
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public async Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            WaitStarted.TrySetResult(true);
            await ResumeWait.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        public Task LogAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Logged.Add(message);
            return Task.CompletedTask;
        }
    }
}
