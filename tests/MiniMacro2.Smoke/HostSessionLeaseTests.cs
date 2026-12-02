using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Exclusive physical-host lifetime: admission, effects, cleanup and release.</summary>
internal static class HostSessionLeaseTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Exclusive host refuses overlap without effects and accepts sequential reuse", async () =>
        {
            var events = new List<string>();
            var host = EventHost(events);
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (_, token) => { entered.TrySetResult(true); return resume.Task; };
            var (registry, program) = Compile("keydown \"Ctrl\"\nwait 1ms\n");
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rejected = await new MacroRuntime().RunAsync(program, registry, host);
            Require(rejected.Status == MacroRunStatus.Faulted && rejected.ErrorCode == "MM2-E-HOST-BUSY",
                "second session denied");
            Require(events.SequenceEqual(new[] { "down:Ctrl" }), "rejected run did not release first key");
            resume.SetResult(true);
            Require((await first).Status == MacroRunStatus.Completed, "first completed");
            Require(events.SequenceEqual(new[] { "down:Ctrl", "up:Ctrl" }), "cleanup before release");
            var again = await new MacroRuntime().RunAsync(program, registry, host);
            Require(again.Status == MacroRunStatus.Completed && events.Count == 4,
                "host reusable after completed cleanup");
        });
        await check("Exclusive host releases lease on user cancellation and cleanup", async () =>
        {
            var events = new List<string>();
            var host = EventHost(events);
            using var cancellation = new CancellationTokenSource();
            host.OnWaitAsync += (_, _) => { cancellation.Cancel(); return Task.CompletedTask; };
            var (registry, program) = Compile("keydown \"Ctrl\"\nwait 1ms\n");
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: cancellation.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "cancelled");
            Require(events.SequenceEqual(new[] { "down:Ctrl", "up:Ctrl" }), "released held key");
            var (otherRegistry, otherProgram) = Compile("log \"after\"\n");
            host.OnTestOut += text => events.Add(text);
            Require((await new MacroRuntime().RunAsync(otherProgram, otherRegistry, host)).Status
                == MacroRunStatus.Completed, "lease released after cancellation");
        });
        await check("Exclusive host releases lease on action fault", async () =>
        {
            var events = new List<string>();
            var host = EventHost(events);
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "down") throw new InvalidOperationException("private handler detail");
            };
            var (registry, program) = Compile("keydown \"Ctrl\"\n");
            var fault = await new MacroRuntime().RunAsync(program, registry, host);
            Require(fault.Status == MacroRunStatus.Faulted &&
                !fault.ErrorMessage.Contains("private handler detail"), "redacted fault");
            Require(events.Contains("up:Ctrl"), "cleanup attempted");
            var (nextRegistry, nextProgram) = Compile("log \"ok\"\n");
            host.OnTestOut += text => events.Add(text);
            Require((await new MacroRuntime().RunAsync(nextProgram, nextRegistry, host)).Status
                == MacroRunStatus.Completed, "reusable after fault");
        });
        await check("Failed physical-key cleanup quarantines host until explicit recovery", async () =>
        {
            var events = new List<string>();
            var host = EventHost(events);
            Action<string[], string> failingRelease = (_, action) =>
            {
                if (action == "up") throw new InvalidOperationException("private release failure");
            };
            host.OnSendKeyboardKey += failingRelease;
            var (registry, program) = Compile("keydown \"Ctrl\"\n");
            var failed = await new MacroRuntime().RunAsync(program, registry, host);
            Require(failed.Status == MacroRunStatus.Faulted && failed.ErrorCode == "MM2-E-CLEANUP"
                && !failed.ErrorMessage.Contains("private"), "cleanup failure visible and redacted");
            int previousEvents = events.Count;
            var denied = await new MacroRuntime().RunAsync(program, registry, host);
            Require(denied.ErrorCode == "MM2-E-HOST-RECOVERY" && events.Count == previousEvents,
                "quarantined registry rejects before acquiring another physical host lease");
            Require(registry.ActivitySnapshot().UnsafeCleanup, "registry records unsafe cleanup");
            host.OnSendKeyboardKey -= failingRelease;
            await host.CleanupAsync(CancellationToken.None);
            registry.AcknowledgeCleanupRecovery();
            var recovered = await new MacroRuntime().RunAsync(program, registry, host);
            Require(recovered.Status == MacroRunStatus.Completed && events.Last() == "up:Ctrl",
                "explicit cleanup restores host availability");
        });
        await check("Preflight capability denial releases exclusive lease", async () =>
        {
            var host = new MacroExtEventHost();
            var (registry, program) = Compile("key \"F1\"\n");
            var first = await new MacroRuntime().RunAsync(program, registry, host);
            var second = await new MacroRuntime().RunAsync(program, registry, host);
            Require(first.Status == MacroRunStatus.CapabilityMissing &&
                second.Status == MacroRunStatus.CapabilityMissing, "not left busy after preflight");
        });
        await check("Host lease is acquired before any capability inspection", async () =>
        {
            var host = new ProbeHost { Refuse = true };
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("probe", "1", "ping", "ping", CommandKind.Action,
                0, 0, "probe", (args, token) => Task.FromResult(MacroValue.Unit)));
            var compiled = new MacroCompiler().Compile("ping\n", registry);
            Require(compiled.Success, "compile capability-requiring command");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.ErrorCode == "MM2-E-HOST-BUSY" && host.Events.SequenceEqual(new[] { "acquire" }),
                "no capability query or effects before lease");
        });
        await check("Host lease acquisition exceptions are redacted", async () =>
        {
            var host = new ProbeHost { ThrowOnAcquire = true };
            var (registry, program) = Compile("log \"secret\"\n");
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LEASE"
                && !result.ErrorMessage.Contains("private"), "safe lease fault");
            Require(host.Events.SequenceEqual(new[] { "acquire" }), "no effects");
            Require(registry.ActivitySnapshot().UnsafeCleanup,
                "throwing acquisition may have retained physical resources");
            var probe = new ProbeHost();
            var blocked = await new MacroRuntime().RunAsync(program, registry, probe);
            Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY" && probe.Events.Count == 0,
                "no host access after ambiguous acquisition");
            try
            {
                using var forbidden = await registry.BeginMaintenanceAsync();
                throw new InvalidOperationException("maintenance admitted during unsafe acquisition");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            registry.AcknowledgeCleanupRecovery();
            var recovered = await new MacroRuntime().RunAsync(program, registry, probe);
            Require(recovered.Status == MacroRunStatus.Completed &&
                probe.Events.SequenceEqual(new[] { "acquire", "log:secret",
                    "cleanup", "release" }), "host-owned recovery restores admission");
        });
        await check("Host lease disposal exceptions are redacted after cleanup", async () =>
        {
            var host = new ProbeHost { ThrowOnDispose = true };
            var (registry, program) = Compile("log \"hello\"\n");
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LEASE"
                && !result.ErrorMessage.Contains("private"), "safe release fault");
            Require(host.Events.SequenceEqual(new[] { "acquire", "log:hello",
                "cleanup", "release" }), "release follows cleanup");
            Require(registry.ActivitySnapshot().UnsafeCleanup, "failed host lease release quarantines catalog");
            try
            {
                registry.Register(new CommandDescriptor("test", "1", "ping", "ping", CommandKind.Action,
                    0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
                throw new InvalidOperationException("unsafe mutation admitted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            registry.AcknowledgeCleanupRecovery();
            registry.Register(new CommandDescriptor("test", "1", "ping", "ping", CommandKind.Action,
                0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
        });
        await check("Host lease release follows asynchronous cleanup", async () =>
        {
            var host = new ProbeHost();
            var cleanupEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanupExit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.CleanupHook = () => { cleanupEntered.TrySetResult(true); return cleanupExit.Task; };
            var (registry, program) = Compile("log \"first\"\n");
            var running = new MacroRuntime().RunAsync(program, registry, host);
            await cleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var blocked = await new MacroRuntime().RunAsync(program, registry, host);
            Require(blocked.ErrorCode == "MM2-E-HOST-BUSY" &&
                !host.Events.Contains("release"), "held through cleanup");
            cleanupExit.SetResult(true);
            Require((await running).Status == MacroRunStatus.Completed, "first finished");
            Require(host.Events.Last() == "release", "release is last");
        });
        await check("Distinct MacroExt hosts remain independently executable", async () =>
        {
            var firstEvents = new List<string>();
            var secondEvents = new List<string>();
            var (registry, program) = Compile("keydown \"Alt\"\n");
            var results = await Task.WhenAll(new MacroRuntime().RunAsync(program, registry,
                EventHost(firstEvents)), new MacroRuntime().RunAsync(program, registry,
                EventHost(secondEvents)));
            Require(results.All(x => x.Status == MacroRunStatus.Completed), "both completed");
            Require(firstEvents.SequenceEqual(new[] { "down:Alt", "up:Alt" }) &&
                secondEvents.SequenceEqual(firstEvents), "isolated effects");
        });
        await check("Nonexclusive legacy host remains compatible", async () =>
        {
            var (registry, program) = Compile("log \"legacy\"\n");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:legacy" }), "legacy host");
        });
        await check("Cancelled attempt does not acquire host lease", async () =>
        {
            var host = new ProbeHost();
            var (registry, program) = Compile("log \"cancelled\"\n");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: cancellation.Token);
            Require(result.Status == MacroRunStatus.Cancelled && host.Events.Count == 0,
                "cancelled before acquisition");
        });
        await check("Invalid entry arguments do not acquire host lease", async () =>
        {
            var host = new ProbeHost();
            var (registry, program) = Compile("macro Start(x) {\nlog x\n}\n");
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                entryName: "Start", entryArguments: new[] { MacroValue.Unit });
            Require(result.ErrorCode == "MM2-E-ENTRY-ARGTYPE" && host.Events.Count == 0,
                "entry gate before lease");
        });
    }

    private static (CommandRegistry, CompiledProgram) Compile(string source)
    {
        var registry = new CommandRegistry();
        AutomationProvider.RegisterAll(registry);
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success, "compile: " + string.Join(";", result.Diagnostics));
        return (registry, result.Program!);
    }

    private static MacroExtEventHost EventHost(List<string> events)
    {
        var host = new MacroExtEventHost();
        host.OnSendKeyboardKey += (keys, action) => events.Add(action + ":" + string.Join("+", keys));
        host.OnTypeText += _ => { };
        return host;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ProbeHost : IExecutionHost, IExecutionCleanup, IExecutionSessionLease
    {
        internal readonly List<string> Events = new List<string>();
        internal bool Refuse;
        internal bool ThrowOnAcquire;
        internal bool ThrowOnDispose;
        internal Func<Task>? CleanupHook;
        private int _active;
        public IDisposable? TryAcquireSession()
        {
            Events.Add("acquire");
            if (ThrowOnAcquire) throw new InvalidOperationException("private acquisition detail");
            if (Refuse || Interlocked.CompareExchange(ref _active, 1, 0) != 0) return null;
            return new ProbeLease(this);
        }
        public IReadOnlyCollection<string> Capabilities
        {
            get { Events.Add("capabilities"); return Array.Empty<string>(); }
        }
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            Events.Add("log:" + message);
            return Task.CompletedTask;
        }
        public async Task CleanupAsync(CancellationToken token)
        {
            Events.Add("cleanup");
            if (CleanupHook != null) await CleanupHook();
        }
        private sealed class ProbeLease : IDisposable
        {
            private ProbeHost? _owner;
            internal ProbeLease(ProbeHost owner) { _owner = owner; }
            public void Dispose()
            {
                var owner = Interlocked.Exchange(ref _owner, null);
                if (owner == null) return;
                owner.Events.Add("release");
                Interlocked.Exchange(ref owner._active, 0);
                if (owner.ThrowOnDispose) throw new InvalidOperationException("private release detail");
            }
        }
    }
}
