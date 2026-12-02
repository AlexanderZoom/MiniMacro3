using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class AutomationExtensionTests
{
    private static readonly string[] ExtensionCapabilities = {
        "keyboard.state", "mouse.state", "mouse.relative", "mouse.doubleclick",
        "clipboard.read", "screen.width", "screen.height",
        "windows.exists", "windows.activate", "windows.title"
    };

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("legacy AutomationProvider descriptor set remains unchanged", () =>
        {
            string[] expected = {
                "key", "click", "rule", "ocr", "keydown", "keyup", "type", "move",
                "scroll", "pixel", "window_active", "sr_execute", "sr_result"
            };
            var actual = AutomationProvider.CreateDescriptors()
                .Select(x => x.SourceName).ToArray();
            Assert(actual.SequenceEqual(expected),
                "legacy automation descriptor names changed");
            return Task.CompletedTask;
        });

        await check("extension provider exposes exact opt-in command surface", () =>
        {
            string[] expected = {
                "keystate", "mousestate", "moverel", "doubleclick", "clickat",
                "clipboard", "screenwidth", "screenheight",
                "window_exists", "window_activate", "window_title"
            };
            var descriptors = AutomationExtensionProvider.CreateDescriptors();
            Assert(descriptors.Select(x => x.SourceName).SequenceEqual(expected),
                "extension descriptor names");
            Assert(descriptors.All(x =>
                x.ProviderId == "org.minimacro2.automation.extensions"
                && x.ProviderVersion == "1"), "extension provider identity");
            Assert(descriptors.Single(x => x.SourceName == "doubleclick").MinArgs == 0
                && descriptors.Single(x => x.SourceName == "doubleclick").MaxArgs == 1,
                "doubleclick optional button metadata");
            Assert(descriptors.Single(x => x.SourceName == "clickat").MinArgs == 2
                && descriptors.Single(x => x.SourceName == "clickat").MaxArgs == 3,
                "clickat button metadata");
            return Task.CompletedTask;
        });

        await check("service-aware extension registration includes only supported groups", () =>
        {
            var descriptors = AutomationExtensionProvider.CreateDescriptors(
                new BaseOnlyAutomationActions());
            Assert(descriptors.Count == 1 && descriptors[0].SourceName == "clickat",
                "unsupported optional groups were advertised");
            return Task.CompletedTask;
        });

        await check("automation extensions execute through explicit capabilities", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new RecordingHost();
            host.CapabilitySet.UnionWith(ExtensionCapabilities);
            host.PressedMouseButtons.Add("left");

            var compiled = Compile("""
                keydown "Ctrl"
                log text(keystate("Ctrl"))
                keyup "Ctrl"
                log text(keystate("Ctrl"))
                log text(mousestate("left"))
                moverel 5, -2
                clickat 10, 20
                clickat 30, 40, "right"
                doubleclick
                doubleclick "right"
                log clipboard()
                log text(screenwidth())
                log text(screenheight())
                log text(window_active("Editor"))
                log text(window_exists("Editor"))
                window_activate "Editor"
                log window_title()
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "extension execution status");
            Assert(host.Trace.SequenceEqual(new[] {
                "KEYDOWN:Ctrl", "LOG:true", "KEYUP:Ctrl", "LOG:false", "LOG:true",
                "MOVEREL:5,-2", "CLICK:10,20", "CLICKBTN:right:30,40",
                "DOUBLECLICK:left", "DOUBLECLICK:right",
                "LOG:clipboard-text", "LOG:1920", "LOG:1080", "LOG:true", "LOG:true",
                "ACTIVATE:Editor", "LOG:Editor"
            }), "extension execution trace: " + string.Join(",", host.Trace));
        });

        await check("missing extension capability blocks all earlier effects", async () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new RecordingHost();
            var compiled = Compile("log \"before\"\nlog clipboard()\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing
                && run.ErrorCode == "MM2-E-CAPABILITY", "extension preflight status");
            Assert(host.Trace.Count == 0, "missing extension capability allowed effect");
        });

        await check("extension host interface mismatch fails before effects", async () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new CapabilityOnlyExtensionHost("keyboard.state");
            var compiled = Compile("log \"before\"\nlog text(keystate(\"A\"))\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing
                && run.ErrorCode == "MM2-E-HOST-CONTRACT", "extension host contract");
            Assert(host.Trace.Count == 0, "host contract mismatch allowed effect");
        });

        await check("doubleclick requires cleanup-capable host", async () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new NoCleanupMouseExtensionHost();
            var compiled = Compile("doubleclick\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing
                && run.ErrorCode == "MM2-E-CLEANUP-REQUIRED", "doubleclick cleanup gate");
            Assert(host.Calls == 0, "doubleclick callback ran without cleanup contract");
        });

        await check("automation extension argument types and arity are static", () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            foreach (string source in new[] {
                "log text(keystate())\n",
                "log text(keystate(1))\n",
                "moverel 1\n",
                "clickat 1\n",
                "clickat 1, 2, 3\n",
                "doubleclick \"left\", \"right\"\n",
                "log text(screenwidth(1))\n",
                "window_activate\n",
                "log text(window_exists(1))\n"
            })
            {
                var result = new MacroCompiler().Compile(source, registry);
                Assert(!result.Success && result.Program == null,
                    "invalid extension command compiled: " + source);
                Assert(result.Diagnostics.Any(d =>
                    d.Code == "MM2-E-ARGCOUNT" || d.Code == "MM2-E-ARGTYPE"),
                    "invalid extension command diagnostic");
            }
            return Task.CompletedTask;
        });

        await check("clickat non-left button fails closed when host lacks optional button interface", async () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new LeftOnlyClickHost();
            var compiled = Compile("clickat 1, 2, \"right\"\nlog \"bad\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-HOST",
                "unsupported clickat button status");
            Assert(host.Clicks == 0 && host.Logs == 0,
                "unsupported clickat button produced effects");
            Assert(host.CleanupCalls == 1, "unsupported clickat button skipped cleanup");
        });

        await check("automation extension execution observes pre-cancellation", async () =>
        {
            var registry = new CommandRegistry();
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new RecordingHost();
            host.CapabilitySet.Add("mouse.relative");
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var compiled = Compile("moverel 1, 2\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: stop.Token);
            Assert(run.Status == MacroRunStatus.Cancelled
                && run.ErrorCode == "MM2-E-CANCELLED", "extension cancellation");
            Assert(host.Trace.Count == 0, "cancelled extension produced effect");
        });
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class BaseOnlyAutomationActions : IAutomationActions
{
    public Task KeyAsync(string name, CancellationToken token) => Task.CompletedTask;
    public Task MouseClickAsync(int x, int y, CancellationToken token) => Task.CompletedTask;
    public Task<bool> RuleStateAsync(string name, CancellationToken token) => Task.FromResult(false);
    public Task<string> ReadOcrAsync(string area, CancellationToken token) => Task.FromResult("");
}

internal sealed class CapabilityOnlyExtensionHost : IExecutionHost
{
    private readonly string[] _capabilities;
    internal CapabilityOnlyExtensionHost(params string[] capabilities) { _capabilities = capabilities; }
    internal List<string> Trace { get; } = new List<string>();
    public IReadOnlyCollection<string> Capabilities => _capabilities;
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        Trace.Add("LOG:" + message);
        return Task.CompletedTask;
    }
}

internal sealed class NoCleanupMouseExtensionHost : IExecutionHost, IMouseExtensionActions
{
    internal int Calls { get; private set; }
    public IReadOnlyCollection<string> Capabilities => new[] { "mouse.doubleclick" };
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
    public Task MoveRelativeAsync(int dx, int dy, CancellationToken token)
    {
        Calls++;
        return Task.CompletedTask;
    }
    public Task DoubleClickAsync(string button, CancellationToken token)
    {
        Calls++;
        return Task.CompletedTask;
    }
}

internal sealed class LeftOnlyClickHost : IExecutionHost, IExecutionCleanup, IAutomationActions
{
    internal int Clicks { get; private set; }
    internal int Logs { get; private set; }
    internal int CleanupCalls { get; private set; }
    public IReadOnlyCollection<string> Capabilities => new[] { "mouse" };
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        Logs++;
        return Task.CompletedTask;
    }
    public Task KeyAsync(string name, CancellationToken token) => Task.CompletedTask;
    public Task MouseClickAsync(int x, int y, CancellationToken token)
    {
        Clicks++;
        return Task.CompletedTask;
    }
    public Task<bool> RuleStateAsync(string name, CancellationToken token) => Task.FromResult(false);
    public Task<string> ReadOcrAsync(string area, CancellationToken token) => Task.FromResult("");
    public Task CleanupAsync(CancellationToken token)
    {
        CleanupCalls++;
        return Task.CompletedTask;
    }
}
