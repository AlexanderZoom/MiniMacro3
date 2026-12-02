using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public plugin contract, preflight, runtime revocation and catalog metadata E2E.</summary>
internal static class MultiCapabilityContractTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Multiple capabilities deny before the first effect", async () =>
        {
            int calls = 0;
            var registry = Registry(() => calls++);
            var host = new RecordingHost();
            host.CapabilitySet.Add("audio");
            host.CapabilitySet.Add("hardware");
            var result = await Run("log 'before'\nsecure\n", registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-CAPABILITY" &&
                result.ErrorMessage.Contains("network") && result.ProviderId == "cap.plugin" &&
                result.CommandId == "secure" && calls == 0 && host.Trace.Count == 0,
                "all permissions required during preflight");
        });
        await check("All capabilities authorize a single action invocation", async () =>
        {
            int calls = 0;
            var registry = Registry(() => calls++);
            var host = AllowedHost();
            var result = await Run("secure\nlog 'after'\n", registry, host);
            Require(result.Status == MacroRunStatus.Completed && calls == 1 &&
                host.Trace.SequenceEqual(new[] { "LOG:after" }), "full authorization");
        });
        await check("Second capability revoked after first effect prevents next callback", async () =>
        {
            var host = AllowedHost();
            int calls = 0;
            var registry = Registry(() => { calls++; host.CapabilitySet.Remove("network"); });
            var result = await Run("secure\nsecure\n", registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && calls == 1 &&
                result.ProviderId == "cap.plugin" && host.Trace.Count == 0,
                "runtime rechecks every required capability");
        });
        await check("A missing secondary capability in expression is a preflight denial", async () =>
        {
            var registry = Registry(() => { });
            var host = AllowedHost();
            host.CapabilitySet.Remove("network");
            var result = await Run("log 'before'\nif secure_flag() { log 'after' }\n", registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && host.Trace.Count == 0,
                "expression capability gate");
        });
        await check("Unreachable protected action does not require its capabilities", async () =>
        {
            var registry = Registry(() => throw new InvalidOperationException("dead callback"));
            var result = await Run("if false { secure }\nlog 'ready'\n", registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed, "dead branch is excluded");
        });
        await check("Provider cancellation prevents subsequent multi-capability invocation", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            int invoked = 0;
            var registry = Registry(() => { invoked++; cancellation.Cancel(); });
            var host = AllowedHost();
            var result = await new MacroRuntime().RunAsync(Compile("secure\nsecure\n", registry),
                registry, host, cancellationToken: cancellation.Token);
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED"
                && invoked == 1 && host.Trace.Count == 0, "cancelled before second callback");
        });
        await check("Host-operation budget applies to fully-authorized providers", async () =>
        {
            int invoked = 0;
            var registry = Registry(() => invoked++);
            var host = AllowedHost();
            var result = await new MacroRuntime().RunAsync(Compile("secure\nsecure\n", registry),
                registry, host, maxHostOperations: 1, captureTrace: true);
            Require(result.Status == MacroRunStatus.BudgetExceeded &&
                result.ErrorCode == "MM2-E-HOST-BUDGET" && invoked == 1 &&
                result.Usage.HostOperations == 1 && result.Trace.All(x => x.Kind != "network"),
                "host operation budget and private telemetry");
        });
        await check("Secondary-only capability without primary is enforced", async () =>
        {
            int calls = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("secondary", "1", "guard", "guard", CommandKind.Action,
                0, 0, "", (args, token) => { calls++; return Task.FromResult(MacroValue.Unit); },
                additionalCapabilities: new[] { "network" }));
            var host = new RecordingHost();
            var program = Compile("guard\n", registry);
            var denied = await new MacroRuntime().RunAsync(program, registry, host);
            Require(denied.Status == MacroRunStatus.CapabilityMissing && calls == 0,
                "capability set is authoritative even without legacy primary");
            host.CapabilitySet.Add("network");
            var allowed = await new MacroRuntime().RunAsync(program, registry, host);
            Require(allowed.Status == MacroRunStatus.Completed && calls == 1, "secondary-only grant");
        });
        await check("Capability IDs retain case-sensitive host authorization", async () =>
        {
            int calls = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("sensitive", "1", "check", "check", CommandKind.Action,
                0, 0, "", (args, token) => { calls++; return Task.FromResult(MacroValue.Unit); },
                additionalCapabilities: new[] { "Network" }));
            var host = new RecordingHost();
            host.CapabilitySet.Add("network");
            var result = await new MacroRuntime().RunAsync(Compile("check\n", registry), registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && calls == 0,
                "case-sensitive capability set prevents confused deputy");
        });
        await check("All sixteen declared permissions can gate one action", async () =>
        {
            int calls = 0;
            var extra = Enumerable.Range(1, 15).Select(x => "cap" + x).ToArray();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("limits", "1", "all", "all", CommandKind.Action,
                0, 0, "cap0", (args, token) => { calls++; return Task.FromResult(MacroValue.Unit); },
                additionalCapabilities: extra));
            var host = new RecordingHost();
            var program = Compile("all\n", registry);
            foreach (string capability in extra) host.CapabilitySet.Add(capability);
            var denial = await new MacroRuntime().RunAsync(program, registry, host);
            Require(denial.Status == MacroRunStatus.CapabilityMissing && calls == 0, "missing primary");
            host.CapabilitySet.Add("cap0");
            var allowed = await new MacroRuntime().RunAsync(program, registry, host);
            Require(allowed.Status == MacroRunStatus.Completed && calls == 1, "all 16 granted");
            RejectCapabilities(Enumerable.Range(1, 16).Select(x => "cap" + x).ToArray());
        });
        await check("Fully authorized provider exception is redacted and located", async () =>
        {
            var registry = Registry(() => throw new InvalidOperationException("private-secret-detail"));
            var host = AllowedHost();
            var result = await Run("secure\nlog 'never'\n", registry, host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST" &&
                result.Span?.Line == 1 && result.ProviderId == "cap.plugin" &&
                result.CommandId == "secure" && !result.ErrorMessage.Contains("private-secret-detail") &&
                host.Trace.Count == 0, "provider fault remains safe after authorization");
        });
        await check("Multi-capability provider requiring cleanup is rejected without cleanup host", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.Register(new CommandDescriptor("safe", "1", "held", "held", CommandKind.Action,
                0, 0, "audio", (args, token) => { calls++; return Task.FromResult(MacroValue.Unit); },
                requiresCleanup: true, additionalCapabilities: new[] { "network" }));
            var program = Compile("held\n", registry);
            var host = new NoCleanupCapabilityHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-CLEANUP-REQUIRED" && calls == 0,
                "host must provide resource cleanup despite all grants");
        });
        await check("Catalog exposes immutable sorted complete capability metadata", () =>
        {
            var requested = new List<string> { "network", "hardware" };
            var descriptor = Descriptor(() => { }, requested);
            var registry = new CommandRegistry();
            registry.Register(descriptor);
            requested[0] = "spoofed";
            requested.Add("other");
            var catalog = registry.Snapshot();
            var expected = new[] { "audio", "hardware", "network" };
            Require(descriptor.Capability == "audio" && descriptor.Capabilities.SequenceEqual(expected) &&
                catalog.Providers.Single().Capabilities.SequenceEqual(expected) &&
                catalog.Providers.Single().Commands.Single().Capabilities.SequenceEqual(expected),
                "frozen provider contract and editor metadata");
            Require(descriptor.Capabilities is not string[], "public property must not expose mutable array");
            return Task.CompletedTask;
        });
        await check("Order-independent capability set has stable fingerprint", () =>
        {
            var first = new CommandRegistry();
            first.Register(Descriptor(() => { }, new[] { "network", "hardware" }));
            var second = new CommandRegistry();
            second.Register(Descriptor(() => { }, new[] { "hardware", "network" }));
            Require(first.Snapshot().Fingerprint == second.Snapshot().Fingerprint,
                "order does not alter compatible contracts");
            return Task.CompletedTask;
        });
        await check("Capability contract change invalidates compiled snapshot", async () =>
        {
            var registry = Registry(() => { });
            var compiled = Compile("secure\n", registry);
            var before = registry.Snapshot().Fingerprint;
            registry.ReplaceProviderIfVersion("cap.plugin", "1", new[] { Descriptor(() => { }, new[] { "hardware" }) });
            Require(registry.Snapshot().Fingerprint != before, "capability change changes fingerprint");
            var result = await new MacroRuntime().RunAsync(compiled, registry, AllowedHost());
            Require(result.Status == MacroRunStatus.CatalogMismatch, "recompile required");
        });
        await check("Legacy single capability contract remains compatible", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy", "1", "l", "legacy_action", CommandKind.Action,
                0, 0, "audio", (args, token) => Task.FromResult(MacroValue.Unit)));
            var host = new RecordingHost();
            Require(registry.Snapshot().Commands.Single().Capabilities.SequenceEqual(new[] { "audio" }),
                "legacy property preserved");
            var result = await Run("legacy_action\n", registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing, "legacy capability still checked");
        });
        await check("Multiple capability contract enforces count and duplicate validation", () =>
        {
            RejectCapabilities(new[] { "audio" });
            RejectCapabilities(new[] { "network", "network" });
            RejectCapabilities(new[] { "" });
            RejectCapabilities(new[] { "bad permission" });
            RejectCapabilities(new[] { "a\tbad" });
            RejectCapabilities(new[] { "\ud800" });
            RejectCapabilities(Enumerable.Range(0, 17).Select(i => "cap" + i).ToArray());
            return Task.CompletedTask;
        });
        await check("A provider with no capabilities remains unrestricted", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("open", "1", "open", "open_action", CommandKind.Action,
                0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            Require(registry.Snapshot().Commands.Single().Capabilities.Count == 0,
                "empty capability set");
            var result = await Run("open_action\n", registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed, "unrestricted callback");
        });
    }

    private static CommandDescriptor Descriptor(Action callback, IReadOnlyList<string> additional)
        => new CommandDescriptor("cap.plugin", "1", "secure", "secure", CommandKind.Action,
            0, 0, "audio", (args, token) =>
            {
                callback();
                return Task.FromResult(MacroValue.Unit);
            }, additionalCapabilities: additional);

    private static CommandRegistry Registry(Action action)
    {
        var registry = new CommandRegistry();
        registry.RegisterProvider(new[] {
            Descriptor(action, new[] { "network", "hardware" }),
            new CommandDescriptor("cap.plugin", "1", "flag", "secure_flag", CommandKind.Function,
                0, 0, "audio", (args, token) => Task.FromResult(MacroValue.From(true)),
                resultKind: MacroValueKind.Bool,
                additionalCapabilities: new[] { "network", "hardware" })
        });
        return registry;
    }

    private static RecordingHost AllowedHost()
    {
        var host = new RecordingHost();
        foreach (string capability in new[] { "audio", "hardware", "network" })
            host.CapabilitySet.Add(capability);
        return host;
    }

    private sealed class NoCleanupCapabilityHost : IExecutionHost
    {
        public IReadOnlyCollection<string> Capabilities { get; } = new[] { "audio", "network" };
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
    }

    private static void RejectCapabilities(IReadOnlyList<string> list)
    {
        try { Descriptor(() => { }, list); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid capability list accepted");
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success, string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    private static Task<MacroRunResult> Run(string source, CommandRegistry registry, RecordingHost host)
        => new MacroRuntime().RunAsync(Compile(source, registry), registry, host);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
