using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class HostBoundInvocationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Automation commands target execution host, not registration service", async () =>
        {
            var registration = new RecordingHost();
            var registry = Register(registration);
            var compiled = Compile("key \"F1\"\nclick 10, 20\n", registry);
            var runtime = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, runtime);
            Require(result.Status == MacroRunStatus.Completed, "run");
            Require(runtime.Trace.SequenceEqual(new[] { "KEY:F1", "CLICK:10,20" }), "runtime effects");
            Require(registration.Trace.Count == 0, "registration service must be inert");
        });
        await check("Compiled automation can run on independent concurrent hosts", async () =>
        {
            var registration = new RecordingHost();
            var registry = Register(registration);
            var compiled = Compile("key \"F1\"\nlog \"done\"\n", registry);
            var first = new RecordingHost();
            var second = new RecordingHost();
            var results = await Task.WhenAll(new MacroRuntime().RunAsync(compiled, registry, first),
                new MacroRuntime().RunAsync(compiled, registry, second));
            Require(results.All(r => r.Status == MacroRunStatus.Completed), "completed");
            Require(first.Trace.SequenceEqual(new[] { "KEY:F1", "LOG:done" }), "first host");
            Require(second.Trace.SequenceEqual(new[] { "KEY:F1", "LOG:done" }), "second host");
            Require(registration.Trace.Count == 0 && results[0].RunId != results[1].RunId,
                "no cross-run or registration-time effects");
        });
        await check("Runtime host missing automation interface is rejected before any log", async () =>
        {
            var registry = Register(new RecordingHost());
            var compiled = Compile("log \"before\"\nkey \"F1\"\n", registry);
            var host = new CapabilityOnlyHost("keyboard");
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-HOST-CONTRACT", "missing host interface");
            Require(result.ProviderId == "org.minimacro2.automation" &&
                result.CommandId == "key" && result.Span != null, "diagnostic identity");
            Require(host.Logs == 0, "preflight prevented earlier log");
        });
        await check("Optional extension contract is required even when capability is granted", async () =>
        {
            var registry = Register(new RecordingHost());
            var compiled = Compile("keydown \"Ctrl\"\n", registry);
            var host = new BasicAutomationHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-HOST-CONTRACT" && host.Keys == 0, "extension absent");
        });
        await check("Runtime host receives extended input and screen operations", async () =>
        {
            var registration = new RecordingHost();
            var registry = Register(registration);
            var source = "keydown \"Ctrl\"\nkeyup \"Ctrl\"\nmove 2, 3\nscroll 120\n" +
                "log pixel(1, 2)\nif window_active(\"Editor\") {\nlog \"active\"\n}\n" +
                "sr_execute(\"R\", \"start\")\nlog sr_result(\"R\", \"B\", \"read\")\n";
            var compiled = Compile(source, registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(result.Status == MacroRunStatus.Completed, "run: " + result.ErrorCode);
            Require(host.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl", "MOVE:2,3",
                "SCROLL:120", "LOG:#112233", "LOG:active", "SR:R:start", "LOG:ready" }),
                "runtime extensions");
            Require(registration.Trace.Count == 0, "registration extensions inert");
        });
        await check("Runtime host capability denial does not invoke registration service", async () =>
        {
            var registration = new RecordingHost();
            var registry = Register(registration);
            var compiled = Compile("log \"before\"\nkey \"F1\"\n", registry);
            var runtime = new RecordingHost();
            runtime.CapabilitySet.Remove("keyboard");
            var result = await new MacroRuntime().RunAsync(compiled, registry, runtime);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-CAPABILITY", "capability denial");
            Require(runtime.Trace.Count == 0 && registration.Trace.Count == 0, "no effects");
        });
        await check("Host-bound third-party plugin uses per-run host and cancellation", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("custom", "1", "audit", "audit", CommandKind.Action,
                1, 1, "audit", async (host, args, token) =>
                {
                    await host.LogAsync("AUDIT:" + args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, argumentTypes: new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IExecutionHost)));
            var compiled = Compile("audit \"safe\"\n", registry);
            var host = new RecordingHost();
            host.CapabilitySet.Add("audit");
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:AUDIT:safe" }), "plugin bound to host");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var denied = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cancelled.Token);
            Require(denied.Status == MacroRunStatus.Cancelled && host.Trace.Count == 1,
                "cancel before callback");
        });
        await check("Host-bound plugin fault is redacted and carries stable IDs", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("fault-provider", "1", "fail", "fail", CommandKind.Action,
                0, 0, "", (host, args, token) =>
                    throw new InvalidOperationException("secret-credentials"),
                requiredHostInterface: typeof(IExecutionHost)));
            var compiled = Compile("fail\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "fault");
            Require(result.ProviderId == "fault-provider" && result.CommandId == "fail", "identity");
            Require(!result.ErrorMessage.Contains("secret-credentials"), "redaction");
        });
        await check("Legacy host-independent provider remains callable", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.Register(new CommandDescriptor("legacy", "1", "ping", "ping", CommandKind.Action,
                0, 0, "", (args, token) => { calls++; return Task.FromResult(MacroValue.Unit); }));
            var compiled = Compile("ping\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed && calls == 1, "legacy API");
        });
        await check("Host contract changes catalog fingerprint", () =>
        {
            var legacy = new CommandRegistry();
            legacy.Register(new CommandDescriptor("p", "1", "ping", "ping", CommandKind.Action,
                0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            var bound = new CommandRegistry();
            bound.Register(new CommandDescriptor("p", "1", "ping", "ping", CommandKind.Action,
                0, 0, "", (host, args, token) => Task.FromResult(MacroValue.Unit),
                requiredHostInterface: typeof(IExecutionHost)));
            Require(legacy.Snapshot().Fingerprint != bound.Snapshot().Fingerprint,
                "host contract is part of compiled identity");
            return Task.CompletedTask;
        });
        await check("Invalid host contract rejected at descriptor construction", () =>
        {
            try
            {
                _ = new CommandDescriptor("p", "1", "ping", "ping", CommandKind.Action,
                    0, 0, "", (host, args, token) => Task.FromResult(MacroValue.Unit),
                    requiredHostInterface: typeof(string));
                throw new InvalidOperationException("invalid class contract accepted");
            }
            catch (ArgumentException ex) when (ex.ParamName == "requiredHostInterface") { }
            return Task.CompletedTask;
        });
    }

    private static CommandRegistry Register(RecordingHost registration)
    {
        var registry = new CommandRegistry();
        AutomationProvider.Register(registry, registration);
        return registry;
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private sealed class CapabilityOnlyHost : IExecutionHost
    {
        private readonly string[] _capabilities;
        internal CapabilityOnlyHost(params string[] capabilities) { _capabilities = capabilities; }
        internal int Logs { get; private set; }
        public IReadOnlyCollection<string> Capabilities => _capabilities;
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) { Logs++; return Task.CompletedTask; }
    }

    private sealed class BasicAutomationHost : IExecutionHost, IAutomationActions, IExecutionCleanup
    {
        internal int Keys { get; private set; }
        public IReadOnlyCollection<string> Capabilities { get; } = new[] { "keyboard", "mouse" };
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public Task KeyAsync(string name, CancellationToken token) { Keys++; return Task.CompletedTask; }
        public Task MouseClickAsync(int x, int y, CancellationToken token) => Task.CompletedTask;
        public Task<bool> RuleStateAsync(string name, CancellationToken token) => Task.FromResult(false);
        public Task<string> ReadOcrAsync(string area, CancellationToken token) => Task.FromResult("");
        public Task CleanupAsync(CancellationToken token) => Task.CompletedTask;
    }
}
