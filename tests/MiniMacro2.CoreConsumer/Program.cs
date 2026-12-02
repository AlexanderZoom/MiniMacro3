using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

if (args.Any(value => String.Equals(value, "--diagnostics-only",
    StringComparison.OrdinalIgnoreCase)))
{
    await CoreConsumerDiagnosticQualityChecks.RunAsync();
    return 0;
}

// Independent C# consumer: deliberately no reference to MiniMacro2.Automation.
await CoreConsumerRefactoringChecks.RunAsync();
CoreConsumerSyntaxChecks.Run();
CoreConsumerParserSnapshotChecks.Run();
await CoreConsumerCompiledDispatchChecks.RunAsync();
await CoreConsumerDescriptorSnapshotChecks.RunAsync();
await CoreConsumerAdversarialPluginMetadataChecks.RunAsync();
await CoreConsumerLexicalConformanceChecks.RunAsync();
await CoreConsumerParserMatrixChecks.RunAsync();
await CoreConsumerDiagnosticQualityChecks.RunAsync();
await CoreConsumerSemanticMatrixChecks.RunAsync();
await CoreConsumerExecutionMatrixChecks.RunAsync();
await CoreConsumerPlanLifecycleChecks.RunAsync();
await CoreConsumerEntrySnapshotChecks.RunAsync();
var events = new List<string>();
var registry = new CommandRegistry();
registry.RegisterProvider(new[] { new CommandDescriptor("example.audio", "1.0.0", "play", "audio_play",
    CommandKind.Action, 1, 1, "audio", (args, token) =>
    {
        token.ThrowIfCancellationRequested();
        events.Add("PLAY:" + args[0].AsString());
        return Task.FromResult(MacroValue.Unit);
    }, "Play a named audio sample", new[] { MacroValueKind.String }),
    new CommandDescriptor("example.audio", "1.0.0", "ready", "audio_ready",
    CommandKind.Function, 1, 1, "audio", (args, token) =>
    {
        token.ThrowIfCancellationRequested();
        events.Add("READY:" + args[0].AsString());
        return Task.FromResult(MacroValue.From(true));
    }, "Check audio device", new[] { MacroValueKind.String }, MacroValueKind.Bool, false) });
var host = new ConsumerHost(events);
byte[] sourceBytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "plugin_audio.mm2"));
var compilation = new MacroCompiler().CompileUtf8(sourceBytes, registry);
Require(compilation.Success, "compile: " + string.Join(";", compilation.Diagnostics));
Require(registry.Snapshot().Commands.Count == 2, "catalog metadata");
var editorItems = LanguageEditorCatalog.Create(registry.Snapshot());
Require(editorItems.Any(x => x.Trigger == "audio_play"
    && x.Kind == EditorCompletionKind.ProviderAction
    && x.InsertText == "audio_play \"value\""),
    "public editor catalog projects legacy plugin metadata without callbacks");
Require(LanguageEditorCatalog.Core.Any(x => x.Trigger == "try")
    && LanguageEditorCatalog.Core.Any(x => x.Trigger == "regex_match"),
    "public Core editor metadata exposes current language syntax and functions");
Require(events.Count == 0, "editor metadata lookup invoked provider callback");
var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
Require(result.Status == MacroRunStatus.Completed && result.RunId != Guid.Empty,
    "execution and run correlation: " + result.ErrorCode);
Require(events.SequenceEqual(new[] { "PLAY:alert.wav", "READY:Speakers", "LOG:available" }), "trace");

var invalid = new MacroCompiler().Compile("audio_play 123\n", registry);
Require(!invalid.Success && invalid.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "static type rejection");
Require(events.Count == 3, "invalid script must not execute");

var missing = new MacroCompiler().CompileUtf8(sourceBytes, new CommandRegistry());
Require(!missing.Success && missing.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"), "missing provider");

host.CapabilitySet.Clear();
var denied = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
Require(denied.Status == MacroRunStatus.CapabilityMissing && events.Count == 3
    && denied.RunId != Guid.Empty && denied.RunId != result.RunId, "preflight and distinct run correlation");
// Public Core-only runtime: compulsory loop return excludes unreachable plugin
// capability, but break still exposes the same plugin to admission checks.
var unreachablePlugin = new MacroCompiler().Compile(
    "repeat 1 { return }\naudio_play 'never.wav'\n", registry);
Require(unreachablePlugin.Success && unreachablePlugin.Program != null,
    "Core-only compulsory loop compilation");
var skipped = await new MacroRuntime().RunAsync(unreachablePlugin.Program!, registry, host);
Require(skipped.Status == MacroRunStatus.Completed && events.Count == 3,
    "Core-only compulsory loop prevents unreachable plugin invocation");
var breakPlugin = new MacroCompiler().Compile(
    "repeat 1 { break }\naudio_play 'blocked.wav'\n", registry);
Require(breakPlugin.Success && breakPlugin.Program != null,
    "Core-only break compilation");
var blockedAfterBreak = await new MacroRuntime().RunAsync(breakPlugin.Program!, registry, host);
Require(blockedAfterBreak.Status == MacroRunStatus.CapabilityMissing && events.Count == 3,
    "Core-only break still requires plugin capability before effects");
// Core-only consumer exercises atomic upgrade without loading Automation.
host.CapabilitySet.Add("audio");
var previousFingerprint = registry.Snapshot().Fingerprint;
try
{
    registry.ReplaceProvider("example.audio", new[] {
        new CommandDescriptor("example.audio", "2.0.0", "play", "audio_play",
            CommandKind.Action, 1, 1, "audio", (a, t) => Task.FromResult(MacroValue.Unit)),
        new CommandDescriptor("example.audio", "2.0.0", "duplicate", "audio_ready",
            CommandKind.Function, 1, 1, "audio", (a, t) => Task.FromResult(MacroValue.From(true)),
            resultKind: MacroValueKind.Bool),
        new CommandDescriptor("example.audio", "2.0.0", "duplicate", "audio_other",
            CommandKind.Function, 1, 1, "audio", (a, t) => Task.FromResult(MacroValue.From(true)),
            resultKind: MacroValueKind.Bool)
    });
    throw new InvalidOperationException("Invalid provider upgrade unexpectedly succeeded");
}
catch (InvalidOperationException ex) when (ex.Message.StartsWith("Duplicate stable command ID")) { }
Require(registry.Snapshot().Fingerprint == previousFingerprint, "invalid upgrade rollback");
Require((await new MacroRuntime().RunAsync(compilation.Program!, registry, host)).Status == MacroRunStatus.Completed,
    "old compiled catalog retained after failed upgrade");
var excessiveDepth = new MacroCompiler().Compile("local x = " + new string('(', 140) + "1"
    + new string(')', 140) + "\n", registry);
Require(!excessiveDepth.Success && excessiveDepth.Diagnostics.Any(d => d.Code == "MM2-E-SYNTAX-DEPTH"),
    "independent consumer rejects unsafe syntax depth");
Require(events.Count == 6, "resource-rejected script must not call host");
var semanticFlood = new MacroCompiler().Compile(
    string.Concat(Enumerable.Range(0, 320).Select(i => "log missing_" + i + "\n")), registry);
Require(!semanticFlood.Success && semanticFlood.Diagnostics.Count == 257
    && semanticFlood.Diagnostics.Last().Code == "MM2-E-DIAGNOSTIC-BUDGET",
    "independent consumer observes bounded semantic diagnostics");
Require(events.Count == 6, "invalid semantic program cannot invoke host");
Require(MacroValue.From((double)int.MinValue).AsInt32Exact() == int.MinValue, "exact integer lower bound");
Require(MacroValue.From((double)int.MaxValue).AsInt32Exact() == int.MaxValue, "exact integer upper bound");
try
{
    MacroValue.From(1.5).AsInt32Exact();
    throw new InvalidOperationException("Fractional conversion silently truncated");
}
catch (InvalidOperationException ex) when (ex.Message == "Expected an exact 32-bit integer") { }
Require(events.Count == 6, "numeric boundary checks cannot invoke host");
// Public Core-only entry arguments: no Automation, reflection, or private APIs.
var entrySource = "macro Notify(label, count = 2) {\nlog label\nlog text(count)\nreturn true\n}\n";
var entryCompiled = new MacroCompiler().Compile(entrySource, registry);
Require(entryCompiled.Success, "compile parameterized public entry");
var entryResult = await new MacroRuntime().RunAsync(entryCompiled.Program!, registry, host,
    entryName: "Notify", entryArguments: new[] { MacroValue.From("consumer") });
Require(entryResult.Status == MacroRunStatus.Completed && entryResult.Value.AsBool(), "public entry default");
Require(events.TakeLast(2).SequenceEqual(new[] { "LOG:consumer", "LOG:2" }), "entry trace");
int entryEventCount = events.Count;
var invalidEntry = await new MacroRuntime().RunAsync(entryCompiled.Program!, registry, host,
    entryName: "Notify", entryArguments: new[] { MacroValue.Unit });
Require(invalidEntry.Status == MacroRunStatus.Faulted && invalidEntry.ErrorCode == "MM2-E-ENTRY-ARGTYPE"
    && events.Count == entryEventCount, "public entry rejection has no effects");
// Independent consumer proves host-operation limits are enforced by Core itself.
var boundedSource = new MacroCompiler().Compile("log \"one\"\nlog \"two\"\n", registry);
Require(boundedSource.Success, "compile host-budget consumer");
int beforeBudget = events.Count;
var capped = await new MacroRuntime().RunAsync(boundedSource.Program!, registry, host,
    maxHostOperations: 1);
Require(capped.Status == MacroRunStatus.BudgetExceeded && capped.ErrorCode == "MM2-E-HOST-BUDGET"
    && capped.RunId != Guid.Empty && events.Count == beforeBudget + 1
    && events.Last() == "LOG:one", "Core consumer enforces exact host budget");
var waitSource = new MacroCompiler().Compile("wait 10ms\nlog \"bad\"\n", registry);
Require(waitSource.Success, "compile wait-budget consumer");
var waitCapped = await new MacroRuntime().RunAsync(waitSource.Program!, registry, host,
    maxRequestedWait: TimeSpan.FromMilliseconds(5));
Require(waitCapped.Status == MacroRunStatus.BudgetExceeded && waitCapped.ErrorCode == "MM2-E-WAIT-BUDGET"
    && events.Count == beforeBudget + 1, "Core consumer enforces requested wait budget");

var computedWait = new MacroCompiler().Compile(
    "local delay = random(7, 8)\nwait delay\nwait 0.5\n", registry);
Require(computedWait.Success, "Core consumer compiles Number milliseconds for wait");
int waitsBefore = host.Waits.Count;
var computedWaitResult = await new MacroRuntime().RunAsync(computedWait.Program!, registry, host);
Require(computedWaitResult.Status == MacroRunStatus.Completed &&
    host.Waits.Skip(waitsBefore).SequenceEqual(new[]
    {
        TimeSpan.FromMilliseconds(7), TimeSpan.FromMilliseconds(1)
    }), "Core consumer observes computed/random wait milliseconds and rounding");
var stringWait = new MacroCompiler().Compile("wait \"7ms\"\n", registry);
Require(stringWait.Success, "Core consumer compiles strict duration text for wait");
var invalidWaitType = new MacroCompiler().Compile("wait true\n", registry);
Require(!invalidWaitType.Success &&
    invalidWaitType.Diagnostics.Any(d => d.Code == "MM2-E-WAIT-TYPE"),
    "Core consumer rejects bool wait before execution");
var malformedStringWait = new MacroCompiler().Compile("wait \"7xs\"\n", registry);
Require(!malformedStringWait.Success &&
    malformedStringWait.Diagnostics.Any(d => d.Code == "MM2-E-WAIT"),
    "Core consumer rejects malformed literal duration text");
// Opt-in observability stays inside independent Core: no Automation or GUI dependency.
var observed = await new MacroRuntime().RunAsync(boundedSource.Program!, registry, host,
    maxHostOperations: 1, captureTrace: true);
Require(observed.Status == MacroRunStatus.BudgetExceeded && observed.Trace.Count == 5
    && observed.Trace[0].Kind == "RunStart" && observed.Trace.Last().Kind == "RunStopped",
    "independent trace and terminal state");
Require(observed.Usage.HostOperations == 1 && observed.Usage.Steps > 0
    && observed.Usage.RequestedWait == TimeSpan.Zero, "independent usage counters");
Require(observed.Usage.CompletedHostOperations == 1 && observed.Usage.LogAttempts == 1
    && observed.Usage.WaitAttempts == 0 && observed.Usage.ActionAttempts == 0
    && observed.Usage.FunctionAttempts == 0, "Core-only public usage breakdown");
Require(waitCapped.Usage.HostOperations == 0 && waitCapped.Usage.CompletedHostOperations == 0
    && waitCapped.Usage.WaitAttempts == 0, "Core-only denied wait has no phantom attempts");
Require(observed.TraceTruncated == false && observed.Trace.All(e => e.Kind != "one"),
    "trace excludes argument and message payloads");
Require(events.Last() == "LOG:one", "observability does not alter effects");
Require(CommandRegistry.MaxCatalogCommands == 4096, "public catalog capacity");
// A host-bound provider uses the actual runtime host even without Automation.
var hostBoundRegistry = new CommandRegistry();
hostBoundRegistry.Register(new CommandDescriptor("consumer.host", "1", "emit", "emit",
    CommandKind.Action, 1, 1, "audio", async (executionHost, arguments, token) =>
    {
        await executionHost.LogAsync("BOUND:" + arguments[0].AsString(), token).ConfigureAwait(false);
        return MacroValue.Unit;
    }, argumentTypes: new[] { MacroValueKind.String },
    requiredHostInterface: typeof(IExecutionHost)));
var hostBoundProgram = new MacroCompiler().Compile("emit \"runtime\"\n", hostBoundRegistry);
Require(hostBoundProgram.Success, "compile host-bound consumer");
var firstBoundEvents = new List<string>();
var secondBoundEvents = new List<string>();
var firstBound = await new MacroRuntime().RunAsync(hostBoundProgram.Program!, hostBoundRegistry,
    new ConsumerHost(firstBoundEvents));
var secondBound = await new MacroRuntime().RunAsync(hostBoundProgram.Program!, hostBoundRegistry,
    new ConsumerHost(secondBoundEvents));
Require(firstBound.Status == MacroRunStatus.Completed && secondBound.Status == MacroRunStatus.Completed,
    "independent host-bound consumer runs");
Require(firstBoundEvents.SequenceEqual(new[] { "LOG:BOUND:runtime" }) &&
    secondBoundEvents.SequenceEqual(new[] { "LOG:BOUND:runtime" }), "host identity is per-run");
Require(events.Last() == "LOG:one", "host-bound consumer did not leak into legacy callback host");
// A declared host interface cannot be bypassed by merely advertising the capability.
var strictRegistry = new CommandRegistry();
strictRegistry.Register(new CommandDescriptor("consumer.strict", "1", "restricted", "restricted",
    CommandKind.Action, 0, 0, "audio", (executionHost, arguments, token) =>
        Task.FromResult(MacroValue.Unit), requiredHostInterface: typeof(IConsumerHostExtension)));
var strictCompiled = new MacroCompiler().Compile("log \"must-not-log\"\nrestricted\n", strictRegistry);
Require(strictCompiled.Success, "compile strict host contract");
var strictEvents = new List<string>();
var strictResult = await new MacroRuntime().RunAsync(strictCompiled.Program!, strictRegistry,
    new ConsumerHost(strictEvents));
Require(strictResult.Status == MacroRunStatus.CapabilityMissing &&
    strictResult.ErrorCode == "MM2-E-HOST-CONTRACT" && strictEvents.Count == 0,
    "host interface denied before any script effect");
// Core-only host leasing prevents overlapping effects and releases after cleanup.
var leasedRegistry = new CommandRegistry();
var leasedProgram = new MacroCompiler().Compile("log \"first\"\n", leasedRegistry);
Require(leasedProgram.Success, "compile exclusive host consumer");
var leasedHost = new LeasedConsumerHost();
var running = new MacroRuntime().RunAsync(leasedProgram.Program!, leasedRegistry, leasedHost);
await leasedHost.LogStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
var busy = await new MacroRuntime().RunAsync(leasedProgram.Program!, leasedRegistry, leasedHost);
Require(busy.Status == MacroRunStatus.Faulted && busy.ErrorCode == "MM2-E-HOST-BUSY"
    && leasedHost.Messages.Count == 1, "Core-only exclusive host rejects overlapping effects");
leasedHost.ResumeLog.SetResult(true);
Require((await running).Status == MacroRunStatus.Completed && leasedHost.CleanupCount == 1,
    "Core-only cleanup before lease release");
var sequential = await new MacroRuntime().RunAsync(leasedProgram.Program!, leasedRegistry, leasedHost);
Require(sequential.Status == MacroRunStatus.Completed && leasedHost.Messages.Count == 2
    && leasedHost.CleanupCount == 2, "Core-only sequential reuse");
// Live lexical memory is budgeted by Core independently of Automation and plugins.
var memoryProgram = new MacroCompiler().Compile(
    "local first = \"abc\"\nlocal second = \"def\"\nlog \"not-reached\"\n", registry);
Require(memoryProgram.Success, "compile Core-only memory fixture");
int beforeMemory = events.Count;
var memoryDenied = await new MacroRuntime().RunAsync(memoryProgram.Program!, registry, host,
    maxLiveStringBytes: 5);
Require(memoryDenied.Status == MacroRunStatus.BudgetExceeded
    && memoryDenied.ErrorCode == "MM2-E-MEMORY-BUDGET"
    && memoryDenied.Usage.PeakLiveStringBytes == 3
    && memoryDenied.Usage.PeakLiveBindings == 1
    && events.Count == beforeMemory, "Core-only aggregate live memory cap");
var memoryAllowed = await new MacroRuntime().RunAsync(memoryProgram.Program!, registry, host,
    maxLiveStringBytes: 6);
Require(memoryAllowed.Status == MacroRunStatus.Completed
    && memoryAllowed.Usage.PeakLiveStringBytes == 6
    && memoryAllowed.Usage.PeakLiveBindings == 2
    && events.Count == beforeMemory + 1 && events.Last() == "LOG:not-reached",
    "Core-only memory limit can be lowered per run without leaking state");
// Core-only E2E: missing provider capability in provably unreachable code
// must not prevent independent host execution; reachable use still denies.
var unreachableRegistry = new CommandRegistry();
unreachableRegistry.Register(new CommandDescriptor("consumer.flow", "1", "restricted", "restricted",
    CommandKind.Action, 0, 0, "unavailable", (a, t) => Task.FromResult(MacroValue.Unit)));
var unreachableProgram = new MacroCompiler().Compile(
    "if false { restricted }\nlog \"reachable\"\n", unreachableRegistry);
Require(unreachableProgram.Success, "compile unreachable registered provider");
var unreachableEvents = new List<string>();
var unreachableHost = new ConsumerHost(unreachableEvents);
var unreachableResult = await new MacroRuntime().RunAsync(unreachableProgram.Program!,
    unreachableRegistry, unreachableHost);
Require(unreachableResult.Status == MacroRunStatus.Completed
    && unreachableEvents.SequenceEqual(new[] { "LOG:reachable" }),
    "Core-only capability preflight excludes provably dead action");
var reachableProgram = new MacroCompiler().Compile(
    "log \"must-not-log\"\nif true { restricted }\n", unreachableRegistry);
Require(reachableProgram.Success, "compile reachable registered provider");
var deniedReachable = await new MacroRuntime().RunAsync(reachableProgram.Program!,
    unreachableRegistry, unreachableHost);
Require(deniedReachable.Status == MacroRunStatus.CapabilityMissing
    && unreachableEvents.Count == 1, "Core-only preflight rejects reachable missing capability before effects");
await CoreConsumerUnicodeChecks.RunAsync();
await CoreConsumerFlowChecks.RunAsync();
await CoreConsumerCatalogChecks.RunAsync();
await CoreConsumerCatalogCacheChecks.RunAsync();
await CoreConsumerWaitUntilDeadlineChecks.RunAsync();
await CoreConsumerCapabilityChecks.RunAsync();
await CoreConsumerHostCapabilitySnapshotChecks.RunAsync();
await CoreConsumerCapabilityIntegrityChecks.RunAsync();
await CoreConsumerMaintenanceChecks.RunAsync();
await CoreConsumerCancellationDispatchChecks.RunAsync();
await CoreConsumerAdmissionOptionsChecks.RunAsync();
await CoreConsumerRegistryAdmissionCoordinatorChecks.RunAsync();
await CoreConsumerHostDrainObserverChecks.RunAsync();
await CoreConsumerAsyncAdmissionChecks.RunAsync();
await CoreConsumerHostShutdownChecks.RunAsync();
await CoreConsumerRegistryShutdownChecks.RunAsync();
await CoreConsumerDrainCancellationChecks.RunAsync();
await CoreConsumerTerminalQuarantineChecks.RunAsync();
await CoreConsumerHostMaintenanceChecks.RunAsync();
await CoreConsumerGateBoundaryChecks.RunAsync();
await CoreConsumerProviderIdentityChecks.RunAsync();
await CoreConsumerProviderInputAdmissionChecks.RunAsync();
await CoreConsumerProviderMutationEpochChecks.RunAsync();
await CoreConsumerLateAdmissionCancellationChecks.RunAsync();
Console.WriteLine("CoreConsumer PASS: atomic provider batch, UTF-8 compile, metadata, execution, types, rollback, host, live-memory quotas and atomic catalog reload/unload with maintenance quiescence");
return 0;

static void Require(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

sealed class ConsumerHost : IExecutionHost
{
    private readonly List<string> _events;
    public ConsumerHost(List<string> events) { _events = events; }
    public HashSet<string> CapabilitySet { get; } = new(StringComparer.Ordinal) { "audio" };
    public List<TimeSpan> Waits { get; } = new();
    public IReadOnlyCollection<string> Capabilities => CapabilitySet;
    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Waits.Add(duration);
        return Task.CompletedTask;
    }
    public Task LogAsync(string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _events.Add("LOG:" + message);
        return Task.CompletedTask;
    }
}

interface IConsumerHostExtension { }

sealed class LeasedConsumerHost : IExecutionHost, IExecutionCleanup, IExecutionSessionLease
{
    private int _active;
    public List<string> Messages { get; } = new();
    public TaskCompletionSource<bool> LogStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> ResumeLog { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int CleanupCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
    public IDisposable? TryAcquireSession() => Interlocked.CompareExchange(ref _active, 1, 0) == 0
        ? new Lease(this) : null;
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public async Task LogAsync(string message, CancellationToken token)
    {
        Messages.Add(message);
        LogStarted.TrySetResult(true);
        await ResumeLog.Task.WaitAsync(token);
    }
    public Task CleanupAsync(CancellationToken token)
    {
        CleanupCount++;
        return Task.CompletedTask;
    }
    private sealed class Lease : IDisposable
    {
        private LeasedConsumerHost? _host;
        internal Lease(LeasedConsumerHost host) { _host = host; }
        public void Dispose()
        {
            var host = Interlocked.Exchange(ref _host, null);
            if (host != null) Interlocked.Exchange(ref host._active, 0);
        }
    }
}
