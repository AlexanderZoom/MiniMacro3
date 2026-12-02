using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Automation;

int passed = 0;
int failed = 0;
async Task Check(string title, Func<Task> test)
{
    try
    {
        // A deadlocked mock-host test must fail quickly instead of consuming the
        // entire shared GitHub Actions quota and hiding later diagnostics.
        await test().WaitAsync(TimeSpan.FromSeconds(25));
        Console.WriteLine("PASS " + title);
        passed++;
    }
    catch (TimeoutException)
    {
        Console.Error.WriteLine("FAIL TIMEOUT " + title + " (25 seconds)");
        // Unknown host callbacks may still be active: do not run unrelated
        // cases in the same process after a stuck lifecycle test.
        Environment.Exit(124);
    }
    catch (Exception ex) { Console.Error.WriteLine("FAIL " + title + " " + ex); failed++; }
}
static void Assert(bool condition, string info)
{
    if (!condition) throw new InvalidOperationException(info);
}
static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
async Task<(CompilationResult, MacroRunResult?, RecordingHost)> Execute(string script,
    bool automation = false, Action<CommandRegistry, RecordingHost>? configure = null)
{
    var host = new RecordingHost();
    var registry = new CommandRegistry();
    if (automation) AutomationProvider.Register(registry, host);
    configure?.Invoke(registry, host);
    var compilation = new MacroCompiler().Compile(script, registry);
    if (!compilation.Success) return (compilation, null, host);
    var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
    return (compilation, result, host);
}
if (args.Any(value => String.Equals(value, "--diagnostics-only",
    StringComparison.OrdinalIgnoreCase)))
{
    await DiagnosticQualityTests.RunAsync(Check);
    Console.WriteLine($"DIAGNOSTIC RESULT: {passed} passed, {failed} failed");
    return failed == 0 ? 0 : 1;
}
await Check("Core script and arithmetic", async () =>
{
    var r = await Execute("local x = 2 + 3 * 4\nlog text(x)\n");
    Assert(r.Item2?.Status == MacroRunStatus.Completed, "run");
    Assert(r.Item3.Trace.SequenceEqual(new[] { "LOG:14" }), "arithmetic trace");
});
await Check("Proc params / return / bool", async () =>
{
    var script = "local x = Add(5, 7)\nif x == 12 {\nlog \"okay\"\n}\nproc Add(a,b) {\nreturn a+b\n}\n";
    var r = await Execute(script);
    Assert(r.Item2?.Status == MacroRunStatus.Completed, string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Trace.SequenceEqual(new[] { "LOG:okay" }), "proc trace");
});
await Check("While repeat for", async () =>
{
    var script = "local x = 0\nrepeat 2 {\nx = x + 1\n}\nwhile x < 3 {\nx = x + 1\n}\nfor i in 1..2 {\nlog text(i)\n}\nlog text(x)\n";
    var r = await Execute(script);
    Assert(r.Item2?.Status == MacroRunStatus.Completed, string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Trace.SequenceEqual(new[] { "LOG:1", "LOG:2", "LOG:3" }), "loop trace");
});
await Check("Automation capability & events", async () =>
{
    var r = await Execute("key \"F1\"\nclick 10, 20\n", true);
    Assert(r.Item2?.Status == MacroRunStatus.Completed, "automation run");
    Assert(r.Item3.Trace.SequenceEqual(new[] { "KEY:F1", "CLICK:10,20" }), "automation trace");
});
await Check("Standalone plugin action and predicate", async () =>
{
    var r = await Execute("beep \"ok\"\nif audio_ready(\"Speakers\") {\nlog \"yes\"\n}\n", false,
        (registry, host) =>
        {
            registry.Register(new CommandDescriptor("audio-test", "1.0", "beep", "beep",
                CommandKind.Action, 1, 1, "", (values, token) =>
                {
                    host.Trace.Add("BEEP:" + values[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }));
            registry.Register(new CommandDescriptor("audio-test", "1.0", "ready", "audio_ready",
                CommandKind.Function, 1, 1, "", (values, token) => Task.FromResult(MacroValue.From(true))));
        });
    Assert(r.Item2?.Status == MacroRunStatus.Completed, string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Trace.SequenceEqual(new[] { "BEEP:ok", "LOG:yes" }), "plugin trace");
});
await Check("Unknown action fails before execution", async () =>
{
    var r = await Execute(Fixture("unknown_command.mm2"));
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "compile-time blocking");
});
await Check("Provider collision rejected", () =>
{
    var registry = new CommandRegistry();
    var d = new CommandDescriptor("a", "1", "x", "test", CommandKind.Action, 0, 0, "", (v, t) => Task.FromResult(MacroValue.Unit));
    registry.Register(d);
    try { registry.Register(d); throw new InvalidOperationException("accepted duplicate"); }
    catch (InvalidOperationException ex) when (ex.Message.StartsWith("Command name collision")) { }
    return Task.CompletedTask;
});
await Check("Missing capability returned", async () =>
{
    var r = await Execute("key \"F1\"\n", true, (registry, host) => host.CapabilitySet.Remove("keyboard"));
    Assert(r.Item2?.Status == MacroRunStatus.CapabilityMissing && r.Item3.Trace.Count == 0, "no input after capability denial");
});
await Check("Catalog change invalidates compiled code", async () =>
{
    var reg = new CommandRegistry();
    var program = new MacroCompiler().Compile("log \"hello\"\n", reg).Program!;
    reg.Register(new CommandDescriptor("p", "1", "x", "echo", CommandKind.Action, 0, 0, "", (v, t) => Task.FromResult(MacroValue.Unit)));
    var res = await new MacroRuntime().RunAsync(program, reg, new RecordingHost());
    Assert(res.Status == MacroRunStatus.CatalogMismatch, "stale snapshot");
});
await Check("Cancellation during wait", async () =>
{
    var reg = new CommandRegistry();
    var program = new MacroCompiler().Compile("wait 5s\nlog \"bad\"\n", reg).Program!;
    var host = new RecordingHost { CancelDuringWait = true };
    using var cts = new CancellationTokenSource();
    host.CancelSource = cts;
    var result = await new MacroRuntime().RunAsync(program, reg, host, cancellationToken: cts.Token);
    Assert(result.Status == MacroRunStatus.Cancelled && host.Trace.Count == 0, "cancelled before log");
});

await Check("wait accepts computed milliseconds numbers", async () =>
{
    var r = await Execute("local delay = random(100, 101)\nwait delay\nwait 0.5\nlog \"done\"\n");
    Assert(r.Item1.Success && r.Item2?.Status == MacroRunStatus.Completed,
        string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Elapsed == TimeSpan.FromMilliseconds(101) &&
        r.Item3.WaitCount == 2 &&
        r.Item3.Trace.SequenceEqual(new[] { "LOG:done" }),
        "number milliseconds were not rounded/executed as wait duration");
});
await Check("wait accepts computed duration text", async () =>
{
    var r = await Execute("local delay = text(random(2, 3)) + \"ms\"\nwait delay\nwait \"1.5ms\"\nlog delay\n");
    Assert(r.Item1.Success && r.Item2?.Status == MacroRunStatus.Completed,
        string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Elapsed == TimeSpan.FromMilliseconds(4) &&
        r.Item3.WaitCount == 2 &&
        r.Item3.Trace.SequenceEqual(new[] { "LOG:2ms" }),
        "computed/literal duration text did not use canonical wait conversion");
});
await Check("wait text validation remains strict", async () =>
{
    var malformedLiteral = await Execute("wait \"10xs\"\nlog \"bad\"\n");
    Assert(!malformedLiteral.Item1.Success && malformedLiteral.Item2 == null &&
        malformedLiteral.Item1.Diagnostics.Any(d => d.Code == "MM2-E-WAIT") &&
        malformedLiteral.Item3.Trace.Count == 0,
        "known malformed duration text passed compile-time validation");

    var malformedComputed = await Execute(
        "local suffix = \"xs\"\nlocal delay = text(random(1, 2)) + suffix\nwait delay\nlog \"bad\"\n");
    Assert(malformedComputed.Item1.Success &&
        malformedComputed.Item2?.Status == MacroRunStatus.Faulted &&
        malformedComputed.Item2.ErrorCode == "MM2-E-WAIT" &&
        malformedComputed.Item3.Elapsed == TimeSpan.Zero &&
        malformedComputed.Item3.WaitCount == 0 &&
        malformedComputed.Item3.Trace.Count == 0,
        "computed malformed duration text reached host wait or later effects");

    var negative = await Execute("wait -1\nlog \"bad\"\n");
    Assert(negative.Item1.Success && negative.Item2?.Status == MacroRunStatus.Faulted &&
        negative.Item2.ErrorCode == "MM2-E-WAIT" &&
        negative.Item3.Elapsed == TimeSpan.Zero && negative.Item3.Trace.Count == 0,
        "negative numeric wait produced time/effects or wrong runtime fault");
});
await Check("waituntil polls mocked host", async () =>
{
    var reg = new CommandRegistry();
    int counter = 0;
    reg.Register(new CommandDescriptor("mock", "1", "ready", "ready", CommandKind.Function, 0, 0, "",
        (a, t) => Task.FromResult(MacroValue.From(++counter > 2))));
    var program = new MacroCompiler().Compile(Fixture("waituntil_plugin.mm2"), reg);
    Assert(program.Success, string.Join(";", program.Diagnostics));
    var host = new RecordingHost();
    var result = await new MacroRuntime().RunAsync(program.Program!, reg, host);
    Assert(result.Status == MacroRunStatus.Completed && host.Elapsed == TimeSpan.FromMilliseconds(200), "poll count / clock");
});
await Check("Typed command rejects literal before effects", async () =>
{
    var r = await Execute(Fixture("invalid_plugin_type.mm2"), true);
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "static type rejection");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "diagnostic code");
});
await Check("Built-in arity rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nlocal x = min(1)\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "compile-time builtin arity");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"), "diagnostic code");
});
await Check("Preflight rejects later missing capability before log", async () =>
{
    var r = await Execute("log \"before\"\nkey \"F1\"\n", true,
        (registry, host) => host.CapabilitySet.Remove("keyboard"));
    Assert(r.Item2?.Status == MacroRunStatus.CapabilityMissing && r.Item3.Trace.Count == 0, "preflight");
});
await Check("Provider versions cannot mix", () =>
{
    var registry = new CommandRegistry();
    registry.Register(new CommandDescriptor("test.provider", "1", "first", "alpha", CommandKind.Action,
        0, 0, "", (v, t) => Task.FromResult(MacroValue.Unit)));
    try
    {
        registry.Register(new CommandDescriptor("test.provider", "2", "second", "beta", CommandKind.Action,
            0, 0, "", (v, t) => Task.FromResult(MacroValue.Unit)));
        throw new InvalidOperationException("mixed versions accepted");
    }
    catch (InvalidOperationException ex) when (ex.Message.StartsWith("Conflicting versions")) { }
    return Task.CompletedTask;
});
await Check("Host failure includes safe identity, span and call stack", async () =>
{
    var r = await Execute("run Outer()\nproc Outer() {\nrun Inner()\n}\nproc Inner() {\nexplode \"secret\"\n}\n", false,
        (registry, host) => registry.Register(new CommandDescriptor("mock.provider", "1", "explode", "explode",
            CommandKind.Action, 1, 1, "", (v, t) => throw new InvalidOperationException("secret private data"),
            argumentTypes: new[] { MacroValueKind.String })));
    var result = r.Item2;
    Assert(result?.Status == MacroRunStatus.Faulted && result!.ErrorCode == "MM2-E-HOST", "host failure status");
    Assert(result!.ProviderId == "mock.provider" && result.CommandId == "explode", "stable identities");
    Assert(result!.Span != null && result.CallStack.SequenceEqual(new[] { "Inner", "Outer" }), "span and stack");
    Assert(!result!.ErrorMessage.Contains("secret"), "do not expose provider exception contents");
});
await Check("Provider result type checked", async () =>
{
    var r = await Execute("local x = bad_result()\n", false,
        (registry, host) => registry.Register(new CommandDescriptor("mock", "1", "bad", "bad_result",
            CommandKind.Function, 0, 0, "", (v, t) => Task.FromResult(MacroValue.From(42.0)),
            resultKind: MacroValueKind.Bool)));
    Assert(r.Item2?.Status == MacroRunStatus.Faulted && r.Item2!.ErrorCode == "MM2-E-RESULTTYPE", "result contract");
    Assert(r.Item2!.ProviderId == "mock", "provider attribution");
});
await Check("Active plugin unload deferred until cancellation", async () =>
{
    var registry = new CommandRegistry();
    var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    registry.Register(new CommandDescriptor("mock", "1", "slow", "slow",
        CommandKind.Action, 0, 0, "", async (v, t) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, t);
            return MacroValue.Unit;
        }));
    var program = new MacroCompiler().Compile("slow\n", registry);
    Assert(program.Success, "compile");
    using var cts = new CancellationTokenSource();
    var running = new MacroRuntime().RunAsync(program.Program!, registry, new RecordingHost(),
        cancellationToken: cts.Token);
    await started.Task;
    try { registry.RemoveProvider("mock"); throw new Exception("unloaded active provider"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("active sessions")) { }
    cts.Cancel();
    var result = await running;
    Assert(result.Status == MacroRunStatus.Cancelled, "cancelled");
    registry.RemoveProvider("mock");
    Assert(registry.Snapshot().Commands.Count == 0, "unloaded after lease released");
});
await Check("Independent concurrent sessions", async () =>
{
    var registry = new CommandRegistry();
    var compiled = new MacroCompiler().Compile("local x = 1\nx = x + 1\nlog text(x)\n", registry);
    Assert(compiled.Success, "compile");
    var first = new RecordingHost();
    var second = new RecordingHost();
    var results = await Task.WhenAll(new MacroRuntime().RunAsync(compiled.Program!, registry, first),
        new MacroRuntime().RunAsync(compiled.Program!, registry, second));
    Assert(results.All(r => r.Status == MacroRunStatus.Completed), "sessions");
    Assert(first.Trace.SequenceEqual(new[] { "LOG:2" }) && second.Trace.SequenceEqual(new[] { "LOG:2" }), "isolated scopes");
});
await Check("Extended Automation input and screen/rule command pack", async () =>
{
    var script = Fixture("automation_extended.mm2");
    var r = await Execute(script, true);
    Assert(r.Item2?.Status == MacroRunStatus.Completed, string.Join(";", r.Item1.Diagnostics));
    Assert(r.Item3.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl", "TYPE:hello",
        "MOVE:5,6", "SCROLL:-120", "LOG:#112233", "SR:Ready:start", "LOG:ready" }), "full pack trace");
});
await Check("Cancellation releases held key", async () =>
{
    var registry = new CommandRegistry();
    var host = new RecordingHost { CancelDuringWait = true };
    AutomationProvider.Register(registry, host);
    var compiled = new MacroCompiler().Compile(Fixture("held_key_cancel.mm2"), registry);
    Assert(compiled.Success, string.Join(";", compiled.Diagnostics));
    using var cts = new CancellationTokenSource();
    host.CancelSource = cts;
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
        cancellationToken: cts.Token);
    Assert(result.Status == MacroRunStatus.Cancelled, "cancel status");
    Assert(host.HeldKeys.Count == 0 && host.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl" }),
        "key released by cleanup");
});
await Check("Host without cleanup rejected for held input", async () =>
{
    var registry = new CommandRegistry();
    var service = new RecordingHost();
    AutomationProvider.Register(registry, service);
    var compiled = new MacroCompiler().Compile("keydown \"Ctrl\"\n", registry);
    Assert(compiled.Success, "compile");
    var host = new HostWithoutCleanup();
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.CapabilityMissing && result.ErrorCode == "MM2-E-CLEANUP-REQUIRED", "cleanup preflight");
    Assert(service.Trace.Count == 0, "no held keys");
});
await Check("Local and declaration names cannot shadow command bindings", async () =>
{
    var r = await Execute("local key = 1\n", true);
    Assert(!r.Item1.Success && r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-RESERVED"), "local shadow");
    var other = await Execute("macro log {\nreturn\n}\n");
    Assert(!other.Item1.Success && other.Item1.Diagnostics.Any(d => d.Code == "MM2-E-NAME-DUP"), "builtin shadow");
});
await Check("Incompatible provider upgrade invalidates compiled program", async () =>
{
    var registry = new CommandRegistry();
    registry.Register(new CommandDescriptor("test", "1", "say", "say", CommandKind.Action, 1, 1, "",
        (v, t) => Task.FromResult(MacroValue.Unit), argumentTypes: new[] { MacroValueKind.String }));
    var compiled = new MacroCompiler().Compile("say \"hi\"\n", registry);
    Assert(compiled.Success, "compile v1");
    registry.RemoveProvider("test");
    registry.Register(new CommandDescriptor("test", "2", "say", "say", CommandKind.Action, 1, 1, "",
        (v, t) => Task.FromResult(MacroValue.Unit), argumentTypes: new[] { MacroValueKind.Number }));
    var host = new RecordingHost();
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.CatalogMismatch && host.Trace.Count == 0, "upgrade before effects");
});
await Check("Descriptor metadata is immutable", () =>
{
    var mutableTypes = new List<MacroValueKind> { MacroValueKind.String };
    var descriptor = new CommandDescriptor("provider", "1", "test", "test", CommandKind.Action,
        1, 1, "", (v, t) => Task.FromResult(MacroValue.Unit), argumentTypes: mutableTypes);
    mutableTypes[0] = MacroValueKind.Number;
    Assert(descriptor.ArgumentTypes?[0] == MacroValueKind.String, "type metadata defensive copy");
    return Task.CompletedTask;
});
await Check("Compiled catalog rejects same-signature provider callback replacement", async () =>
{
    var registry = new CommandRegistry();
    int staleCalls = 0, newCalls = 0;
    registry.Register(new CommandDescriptor("mock", "1", "ping", "ping", CommandKind.Action, 0, 0, "",
        (v, t) => { staleCalls++; return Task.FromResult(MacroValue.Unit); }));
    var compiled = new MacroCompiler().Compile("ping\n", registry);
    Assert(compiled.Success, "compile before unload");
    registry.RemoveProvider("mock");
    registry.Register(new CommandDescriptor("mock", "1", "ping", "ping", CommandKind.Action, 0, 0, "",
        (v, t) => { newCalls++; return Task.FromResult(MacroValue.Unit); }));
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
    Assert(result.Status == MacroRunStatus.CatalogMismatch, "recompiled callback binding required");
    Assert(staleCalls == 0 && newCalls == 0, "neither callback was invoked");
    var updated = new MacroCompiler().Compile("ping\n", registry);
    Assert(updated.Success, "recompile");
    result = await new MacroRuntime().RunAsync(updated.Program!, registry, new RecordingHost());
    Assert(result.Status == MacroRunStatus.Completed && newCalls == 1, "new binding invoked");
});
await Check("Compiled catalog cannot migrate across equal-signature registries", async () =>
{
    var original = new CommandRegistry();
    var other = new CommandRegistry();
    CommandDescriptor Descriptor() => new CommandDescriptor("mock", "1", "ping", "ping",
        CommandKind.Action, 0, 0, "", (v, t) => Task.FromResult(MacroValue.Unit));
    original.Register(Descriptor());
    other.Register(Descriptor());
    var compiled = new MacroCompiler().Compile("ping\n", original);
    Assert(compiled.Success, "compile");
    var result = await new MacroRuntime().RunAsync(compiled.Program!, other, new RecordingHost());
    Assert(result.Status == MacroRunStatus.CatalogMismatch, "foreign registry rejected");
});
await Check("Local variable type errors rejected before first side effect", async () =>
{
    var r = await Execute("log \"before\"\nlocal filename = 42\nbeep filename\n", false,
        (registry, host) => registry.Register(new CommandDescriptor("audio", "1", "beep", "beep",
            CommandKind.Action, 1, 1, "", (v, t) => Task.FromResult(MacroValue.Unit),
            argumentTypes: new[] { MacroValueKind.String })));
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "compile gate");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "typed local rejected");
});
await Check("Local type tracks reassignment and nested expression", async () =>
{
    var r = await Execute("local filename = 42\nfilename = \"alert.wav\"\nbeep upper(filename)\n", false,
        (registry, host) => registry.Register(new CommandDescriptor("audio", "1", "beep", "beep",
            CommandKind.Action, 1, 1, "", (v, t) => { host.Trace.Add(v[0].AsString()); return Task.FromResult(MacroValue.Unit); },
            argumentTypes: new[] { MacroValueKind.String })));
    Assert(r.Item1.Success && r.Item2?.Status == MacroRunStatus.Completed, "reassigned type");
    Assert(r.Item3.Trace.SequenceEqual(new[] { "ALERT.WAV" }), "reassigned value");
});
await Check("Control-flow assignments invalidate static type assumptions", async () =>
{
    var r = await Execute("local value = 42\nif true {\nvalue = \"ready\"\n}\nbeep value\n", false,
        (registry, host) => registry.Register(new CommandDescriptor("audio", "1", "beep", "beep",
            CommandKind.Action, 1, 1, "", (v, t) => { host.Trace.Add(v[0].AsString()); return Task.FromResult(MacroValue.Unit); },
            argumentTypes: new[] { MacroValueKind.String })));
    Assert(r.Item1.Success && r.Item2?.Status == MacroRunStatus.Completed, "branch merge conservative");
    Assert(r.Item3.Trace.SequenceEqual(new[] { "ready" }), "branch assignment");
});
await Check("Duplicate procedure parameters yield diagnostics, not compiler exception", () =>
{
    var result = new MacroCompiler().Compile("proc P(x,x) {\nreturn x\n}\n", new CommandRegistry());
    Assert(!result.Success && result.Diagnostics.Any(d => d.Code == "MM2-E-PARAM-DUP"), "duplicate parameter");
    return Task.CompletedTask;
});
await Check("Known invalid boolean condition rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nif 1 {\nlog \"never\"\n}\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "no effects");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"), "condition type");
});
await Check("Known invalid wait value type rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nwait true\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "no effects");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-WAIT-TYPE"), "wait value type");
});
await Check("Known invalid waituntil predicate rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nlocal ready = 1\nlocal x = waituntil(ready, 100ms)\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "no effects");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-WAITUNTIL-TYPE"), "predicate type");
});
await Check("Known invalid boolean operator rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nlocal x = true and 1\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "no effects");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-BOOL-TYPE"), "boolean operand type");
});
await Check("Unused declaration does not demand unavailable capability", async () =>
{
    var registry = new CommandRegistry();
    var service = new RecordingHost();
    AutomationProvider.Register(registry, service);
    var source = "log \"plain\"\nmacro Dormant {\nkey \"F1\"\n}\n";
    var compiled = new MacroCompiler().Compile(source, registry);
    Assert(compiled.Success, "compile");
    var host = new RecordingHost();
    host.CapabilitySet.Remove("keyboard");
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.Completed, "unused macro must not block script");
    Assert(host.Trace.SequenceEqual(new[] { "LOG:plain" }), "script executed");
});
await Check("Selected entry requires its own capabilities before effects", async () =>
{
    var registry = new CommandRegistry();
    AutomationProvider.Register(registry, new RecordingHost());
    var source = "macro Start {\nlog \"before\"\nkey \"F1\"\n}\nmacro Unused {\nlog \"unused\"\n}\n";
    var compiled = new MacroCompiler().Compile(source, registry);
    Assert(compiled.Success, "compile");
    var host = new RecordingHost();
    host.CapabilitySet.Remove("keyboard");
    var denied = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, entryName: "Start");
    Assert(denied.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 0, "entry preflight");
    var allowed = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, entryName: "Unused");
    Assert(allowed.Status == MacroRunStatus.Completed, "other entry unaffected");
    Assert(host.Trace.SequenceEqual(new[] { "LOG:unused" }), "selected entry only");
});
await Check("Transitive procedure dependency checked before first effect", async () =>
{
    var registry = new CommandRegistry();
    AutomationProvider.Register(registry, new RecordingHost());
    var source = "log \"before\"\nrun Outer()\nproc Outer() {\nrun Inner()\n}\nproc Inner() {\nkey \"F1\"\n}\n";
    var compiled = new MacroCompiler().Compile(source, registry);
    Assert(compiled.Success, "compile");
    var host = new RecordingHost();
    host.CapabilitySet.Remove("keyboard");
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 0, "transitive preflight");
});
await Check("Recursive call graph preflight terminates without executing", async () =>
{
    var registry = new CommandRegistry();
    AutomationProvider.Register(registry, new RecordingHost());
    var source = "run A()\nproc A() {\nrun B()\n}\nproc B() {\nrun A()\nkey \"F1\"\n}\n";
    var compiled = new MacroCompiler().Compile(source, registry);
    Assert(compiled.Success, "recursive declarations allowed");
    var host = new RecordingHost();
    host.CapabilitySet.Remove("keyboard");
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 0, "cycle-safe preflight");
});
await Check("Unknown entry beats unrelated missing capability", async () =>
{
    var registry = new CommandRegistry();
    AutomationProvider.Register(registry, new RecordingHost());
    var compiled = new MacroCompiler().Compile("macro Other {\nkey \"F1\"\n}\n", registry);
    Assert(compiled.Success, "compile");
    var host = new RecordingHost();
    host.CapabilitySet.Remove("keyboard");
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, entryName: "Missing");
    Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY", "entry error first");
    Assert(host.Trace.Count == 0, "no effects");
});
await Check("Function call in nested expression contributes capability", async () =>
{
    var registry = new CommandRegistry();
    registry.Register(new CommandDescriptor("mock", "1", "probe", "probe", CommandKind.Function,
        0, 0, "probe-cap", (a, t) => Task.FromResult(MacroValue.From(true)),
        resultKind: MacroValueKind.Bool));
    var compiled = new MacroCompiler().Compile("log \"before\"\nif probe() {\nlog \"after\"\n}\n", registry);
    Assert(compiled.Success, "compile");
    var host = new RecordingHost();
    var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    Assert(result.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 0, "expression preflight");
});
await Check("For-loop index assignment rejected before effects", async () =>
{
    var r = await Execute("log \"before\"\nfor i in 1..2 {\ni = 3\n}\n");
    Assert(!r.Item1.Success && r.Item2 == null && r.Item3.Trace.Count == 0, "compile gate");
    Assert(r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-LOOP-READONLY"), "index immutable");
});
await Check("Nested branch cannot mutate for-loop index", async () =>
{
    var r = await Execute("for i in 1..2 {\nif true {\ni = 9\n}\n}\n");
    Assert(!r.Item1.Success && r.Item1.Diagnostics.Any(d => d.Code == "MM2-E-LOOP-READONLY"),
        "nested index immutable");
});
await Check("Nested local may shadow for-loop index safely", async () =>
{
    var r = await Execute("for i in 1..2 {\nlocal i = 9\ni = 10\nlog text(i)\n}\n");
    Assert(r.Item1.Success && r.Item2?.Status == MacroRunStatus.Completed, "shadowing allowed");
    Assert(r.Item3.Trace.SequenceEqual(new[] { "LOG:10", "LOG:10" }), "local scope independent");
});
await ExecutionAdmissionOptionsTests.RunAsync(Check);
await AdmissionQueueTests.RunAsync(Check);
await RegistryAdmissionCoordinatorTests.RunAsync(Check);
await HostCapabilitySnapshotTests.RunAsync(Check);
await HostCapabilityIntegrityTests.RunAsync(Check);
await LexicalConformanceBoundaryTests.RunAsync(Check);
await AstLexicalSpanConformanceTests.RunAsync(Check);
await CombinedPhysicalHostCapabilityAdmissionTests.RunAsync(Check);
await RuntimeSafetyTests.RunAsync(Check);
await RuntimeBudgetTests.RunAsync(Check);
await RuntimeMemoryBudgetTests.RunAsync(Check);
await RuntimeClockTests.RunAsync(Check);
await ProviderLifecycleTests.RunAsync(Check);
await ProviderCatalogReconciliationTests.RunAsync(Check);
await ProviderMutationAdmissionTests.RunAsync(Check);
await ProviderMutationEpochTests.RunAsync(Check);
await CatalogRevisionTransactionTests.RunAsync(Check);
await ProviderIdentityValidationTests.RunAsync(Check);
await ProviderCatalogPlanTests.RunAsync(Check);
await ProviderPlanLifecycleTests.RunAsync(Check);
await ProviderCatalogMaintenanceTests.RunAsync(Check);
await Utf8CompilerTests.RunAsync(Check);
await UnicodeEscapeLocationTests.RunAsync(Check);
await LanguageValidationTests.RunAsync(Check);
await ArrayLanguageTests.RunAsync(Check);
await DictionaryLanguageTests.RunAsync(Check);
await ExitLanguageTests.RunAsync(Check);
await TryLanguageTests.RunAsync(Check);
await SwitchLanguageTests.RunAsync(Check);
await ConstLanguageTests.RunAsync(Check);
await CompoundAssignmentTests.RunAsync(Check);
await MathFunctionTests.RunAsync(Check);
await StringFunctionTests.RunAsync(Check);
await RegexFunctionTests.RunAsync(Check);
await TimeFunctionTests.RunAsync(Check);
await NextStageLanguageTests.RunAsync(Check);
await AutomationExtensionTests.RunAsync(Check);
await SharedDataTests.RunAsync(Check);
await SharedDataNextStageTests.RunAsync(Check);
await CoordinationTests.RunAsync(Check);
await StorageProviderTests.RunAsync(Check);
await StorageNextStageTests.RunAsync(Check);
await VersionMetadataTests.RunAsync(Check);
await LanguageEditorMetadataTests.RunAsync(Check);
await BundledProviderEditorMetadataTests.RunAsync(Check);
await ParserRecoveryAndUnitTests.RunAsync(Check);
await DiagnosticQualityTests.RunAsync(Check);
await SourceRangeAcceptanceTests.RunAsync(Check);
await LanguageEdgeIntegrationTests.RunAsync(Check);
await SyntaxIntegrationAcceptanceTests.RunAsync(Check);
await ParserMatrixConformanceTests.RunAsync(Check);
await SemanticMatrixConformanceTests.RunAsync(Check);
await ExecutionMatrixConformanceTests.RunAsync(Check);
await HostMatrixConformanceTests.RunAsync(Check);
await CompatibilityMatrixTests.RunAsync(Check);
await LegacyTraceWitnessTests.RunAsync(Check);
await WindowsPhysicalDesktopTests.RunAsync(Check);
await WindowsPhysicalCursorTests.RunAsync(Check);
await PhysicalCursorCommandTests.RunAsync(Check);
await ProcedureReturnTypeTests.RunAsync(Check);
await KeywordCaseTests.RunAsync(Check);
await FlowSensitiveTypingTests.RunAsync(Check);
await PartialOperandValidationTests.RunAsync(Check);
await HostCapabilityBoundaryTests.RunAsync(Check);
await MultiCapabilityContractTests.RunAsync(Check);
await ProviderMetadataSnapshotTests.RunAsync(Check);
await ProviderAdversarialCollectionsTests.RunAsync(Check);
await MaintenanceCancellationTests.RunAsync(Check);
await MaintenanceAsyncDispatchTests.RunAsync(Check);
await RegistryRecoveryTests.RunAsync(Check);
await HostReachabilityTests.RunAsync(Check);
await GuaranteedLoopFlowTests.RunAsync(Check);
await StaticFlowTypingTests.RunAsync(Check);
await FlowTruthTableTests.RunAsync(Check);
await ControlFlowJoinTests.RunAsync(Check);
await ImmutableBoundaryTests.RunAsync(Check);
await HostIoBoundaryTests.RunAsync(Check);
await CompilerResourceLimitTests.RunAsync(Check);
await LexicalBudgetTests.RunAsync(Check);
await ParserInputSnapshotTests.RunAsync(Check);
await SemanticScaleAndPreflightTests.RunAsync(Check);
await ExactIntegerBoundaryTests.RunAsync(Check);
await RuntimeInterruptionTests.RunAsync(Check);
await RegistryScaleAndRunDiagnosticsTests.RunAsync(Check);
await CatalogSnapshotCacheTests.RunAsync(Check);
await WaitUntilClockSafetyTests.RunAsync(Check);
await WaitUntilDeadlineAdmissionTests.RunAsync(Check);
await EntryInvocationTests.RunAsync(Check);
await EntryArgumentSnapshotTests.RunAsync(Check);
await HostActionContractTests.RunAsync(Check);
await HostOperationBudgetTests.RunAsync(Check);
await ExecutionTelemetryTests.RunAsync(Check);
await HostOperationBreakdownTests.RunAsync(Check);
await HostBoundInvocationTests.RunAsync(Check);
await MacroExtEventAdapterTests.RunAsync(Check);
await MacroExtKeyboardSafetyTests.RunAsync(Check);
await MacroExtMouseRecoveryTests.RunAsync(Check);
await MacroExtMouseRecoveryIsolationTests.RunAsync(Check);
await MacroExtKeyboardRecoveryIsolationTests.RunAsync(Check);
await MacroExtTypedTextRecoveryTests.RunAsync(Check);
await MacroExtRecoveryCapabilityTests.RunAsync(Check);
await MacroExtReturnEventSafetyTests.RunAsync(Check);
await MacroExtAsyncAdmissionTests.RunAsync(Check);
await MacroExtProviderUpdateTests.RunAsync(Check);
await MacroExtQuiescenceObserverTests.RunAsync(Check);
await MacroExtCallbackDrainTests.RunAsync(Check);
await ProviderShutdownTests.RunAsync(Check);
await TerminalQuarantineTests.RunAsync(Check);
await TerminalShutdownInterlockTests.RunAsync(Check);
await CoordinatedMaintenanceRaceTests.RunAsync(Check);
await HostSessionLeaseTests.RunAsync(Check);
await HostAsyncAdmissionTests.RunAsync(Check);
await LateHostAdmissionCancellationTests.RunAsync(Check);
await HostAdmissionShutdownTests.RunAsync(Check);
await HostAdmissionRearmTests.RunAsync(Check);
await DrainCancellationConsistencyTests.RunAsync(Check);
await HostGateMaintenanceTests.RunAsync(Check);
await HostGateBoundaryRegressionTests.RunAsync(Check);
await CompiledProgramDispatchTests.RunAsync(Check);
await ExternalCommandRenameTests.RunAsync(Check);
await DocumentationAcceptanceTests.RunAsync(Check);
await GrammarCompletenessTests.RunAsync(Check);
await HeadlessPolicyAcceptanceTests.RunAsync(Check);
Console.WriteLine($"RESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
