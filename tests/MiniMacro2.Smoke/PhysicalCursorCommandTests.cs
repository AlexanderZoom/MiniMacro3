using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Headless language-to-host regression: no physical mouse input is generated.</summary>
internal static class PhysicalCursorCommandTests
{
    private sealed class Desktop : IWindowsDesktopSource
    {
        public bool IsWindows => true;
        public int Awareness { get; set; } = 2;
        public int ThreadAwareness() => Awareness;
        public int ProcessAwareness() => Awareness;
        public readonly List<WindowsMonitorDpi> Monitors = new List<WindowsMonitorDpi>
        {
            new WindowsMonitorDpi(new PhysicalPixelBounds(-1680, 30, 1680, 1050), "LEFT", 96, 96),
            new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 144, 144)
        };
        public IReadOnlyList<WindowsMonitorDpi> EnumeratePhysicalMonitors() => Monitors.ToArray();
    }

    private sealed class Cursor : IWindowsPhysicalCursorSource
    {
        public bool IsWindows { get; set; } = true;
        public bool Success { get; set; } = true;
        public int X { get; set; } = 40;
        public int Y { get; set; } = 60;
        public int Calls { get; private set; }
        public Action? OnSample { get; set; }
        public bool TryGetPhysicalCursorPosition(out int x, out int y)
        {
            Calls++;
            x = X;
            y = Y;
            OnSample?.Invoke();
            return Success;
        }
    }

    private sealed class ForgedCapabilityHost : IExecutionHost
    {
        public int Logs { get; private set; }
        public IReadOnlyCollection<string> Capabilities { get; } = new[] { "physicalcursor.move" };
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            Logs++;
            return Task.CompletedTask;
        }
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static (CommandRegistry Registry, CompiledProgram Program) Compile(string script)
    {
        var registry = new CommandRegistry();
        PhysicalCursorCommands.Register(registry);
        CompilationResult result = new MacroCompiler().Compile(script, registry);
        Need(result.Success && result.Program != null,
            "Physical cursor script compilation failed: " + string.Join(";", result.Diagnostics));
        return (registry, result.Program!);
    }

    private static (MacroExtEventHost Host, List<string> Events) CreateHost(
        WindowsPhysicalDesktopSnapshot snap, Cursor source)
    {
        var host = MacroExtEventHost.CreateStrictCursorHost(snap, source);
        var events = new List<string>();
        host.OnMouseMove += (x, y) => events.Add($"move:{x},{y}");
        host.OnSendMouseKey += (_, action) => events.Add("mouse:" + action);
        host.OnMouseWheel += (delta, _) => events.Add("wheel:" + delta);
        host.OnGetPixel += (x, y) => { events.Add($"pixel:{x},{y}"); return "#abcdef"; };
        host.OnTestOut += message => events.Add("log:" + message);
        return (host, events);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 cursor commands script end-to-end with OS-source and zero input injection", async () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = -1600, Y = 120 };
            var (host, events) = CreateHost(snap, cursor);
            var (registry, compiled) = Compile(
                "cursormove\ncursorclick\ncursorscroll 120\nlocal c = cursorpixel()\nlog c\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Completed, "cursor script must run successfully");
            Need(cursor.Calls == 4, "every command must sample OS cursor afresh");
            Need(events.SequenceEqual(new[] { "move:-1600,120", "move:-1600,120",
                "mouse:click", "wheel:120", "pixel:-1600,120", "log:#abcdef" }),
                "expected OS-source coordinates without logical scaling or actual input");
        });

        await check("HOST-03 cursor registry is runtime-host-bound, not captured at installation", async () =>
        {
            var desktop = new Desktop();
            var a = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = 10, Y = 11 });
            var b = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = -100, Y = 90 });
            var (registry, compiled) = Compile("cursormove\n");
            Need((await new MacroRuntime().RunAsync(compiled, registry, a.Host)).Status ==
                MacroRunStatus.Completed, "first runtime host");
            Need((await new MacroRuntime().RunAsync(compiled, registry, b.Host)).Status ==
                MacroRunStatus.Completed, "second runtime host");
            Need(a.Events.SequenceEqual(new[] { "move:10,11" }) &&
                b.Events.SequenceEqual(new[] { "move:-100,90" }),
                "no provider registration-time host capture");
        });

        await check("HOST-03 strict cursor runtime fails before effects while recovery is pending", async () =>
        {
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(new Desktop());
            var cursor = new Cursor { X = -1600, Y = 90 };
            var (host, events) = CreateHost(snap, cursor);
            bool fail = true;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click" && fail)
                    throw new InvalidOperationException("partial click");
            };
            try { await host.ClickAtCursorAsync(CancellationToken.None); }
            catch (InvalidOperationException ex) when (ex.Message == "partial click") { }
            Need(host.InputRecoverySnapshot.MouseReleasePending &&
                !host.Capabilities.Contains("physicalcursor.move") &&
                !host.Capabilities.Contains("physicalcursor.click") &&
                host.Capabilities.Contains("physicalcursor.pixel"),
                "strict host suppresses input exports while click is uncertain");
            int before = events.Count;
            int calls = cursor.Calls;
            var (registry, compiled) = Compile("log 'NEVER'\ncursormove\n");
            var blocked = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(blocked.Status == MacroRunStatus.Faulted &&
                blocked.ErrorCode == "MM2-E-HOST-BUSY" &&
                events.Count == before && cursor.Calls == calls,
                "host lease rejects whole script, before log or native cursor sampling");
            await host.CleanupAsync(CancellationToken.None);
            fail = false;
            Need(host.Capabilities.Contains("physicalcursor.move") &&
                host.Capabilities.Contains("physicalcursor.click"),
                "strict cursor input exports restored after release callback succeeds");
            var resumed = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(resumed.Status == MacroRunStatus.Completed && cursor.Calls == calls + 1 &&
                events.Skip(before).SequenceEqual(new[] { "mouse:up", "log:NEVER", "move:-1600,90" }),
                "same command registry and host resume after successful recovery");
        });

        await check("HOST-03 cursor script cannot use untrusted numeric coordinate commands", async () =>
        {
            var desktop = new Desktop();
            var (host, events) = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop), new Cursor());
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, host);
            PhysicalCursorCommands.Register(registry);
            var result = new MacroCompiler().Compile("log 'never'\nclick 40,60\n", registry);
            Need(result.Success, "valid raw command must still parse");
            var outcome = await new MacroRuntime().RunAsync(result.Program!, registry, host);
            Need(outcome.Status == MacroRunStatus.CapabilityMissing && events.Count == 0,
                "raw coordinate must fail preflight before first log or mouse callback");
        });

        await check("HOST-03 missing physical click callback denied in preflight", async () =>
        {
            var desktop = new Desktop();
            var cursor = new Cursor();
            var host = MacroExtEventHost.CreateStrictCursorHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop), cursor);
            int callbacks = 0;
            host.OnTestOut += _ => callbacks++;
            host.OnMouseMove += (_, _) => callbacks++;
            var (registry, compiled) = Compile("log 'before'\ncursorclick\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.CapabilityMissing && callbacks == 0 && cursor.Calls == 0,
                "callback capability must deny whole script without sampling or logging");
        });

        await check("HOST-03 cursor script refuses unsafe cursor coordinates and stale DPI", async () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = -1, Y = 20 }; // Gap above the raised secondary monitor.
            var (host, events) = CreateHost(snap, cursor);
            var (registry, compiled) = Compile("cursormove\n");
            var invalid = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(invalid.Status == MacroRunStatus.Faulted && events.Count == 0,
                "non-monitor coordinates must never reach callbacks");
            cursor.X = 100;
            cursor.OnSample = () => desktop.Monitors[1] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
            var changed = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(changed.Status == MacroRunStatus.Faulted && events.Count == 0,
                "DPI changed during OS sampling must deny input");
        });

        await check("HOST-03 callback-induced DPI drift faults after cursor move", async () =>
        {
            var desktop = new Desktop();
            var (host, events) = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = 50, Y = 70 });
            host.OnMouseMove += (_, _) => desktop.Monitors[1] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
            var (registry, compiled) = Compile("cursormove\nlog 'not reached'\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Faulted &&
                events.SequenceEqual(new[] { "move:50,70" }),
                "completed cursor move must not conceal DPI change during callback");
        });

        await check("HOST-03 callback-induced DPI drift faults after cursor click", async () =>
        {
            var desktop = new Desktop();
            var (host, events) = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = 50, Y = 70 });
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") desktop.Monitors[1] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
            };
            var (registry, compiled) = Compile("cursorclick\nlog 'not reached'\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Faulted && !host.HasPotentiallyHeldInput &&
                events.SequenceEqual(new[] { "move:50,70", "mouse:click" }),
                "callback-induced DPI drift must fault, but not invent a held mouse button");
        });

        await check("HOST-03 callback-induced DPI drift faults after cursor wheel", async () =>
        {
            var desktop = new Desktop();
            var (host, events) = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = 50, Y = 70 });
            host.OnMouseWheel += (_, _) => desktop.Monitors[1] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
            var (registry, compiled) = Compile("cursorscroll 120\nlog 'not reached'\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Faulted &&
                events.SequenceEqual(new[] { "wheel:120" }),
                "wheel action must not report success after callback changed native DPI map");
        });

        await check("HOST-03 callback-induced DPI drift discards cursor pixel value", async () =>
        {
            var desktop = new Desktop();
            var host = MacroExtEventHost.CreateStrictCursorHost(
                WindowsPhysicalDesktop.CaptureSnapshot(desktop), new Cursor { X = 50, Y = 70 });
            int logs = 0;
            host.OnTestOut += _ => logs++;
            host.OnGetPixel += (_, _) =>
            {
                desktop.Monitors[1] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
                return "#123456";
            };
            var (registry, compiled) = Compile("local value = cursorpixel()\nlog value\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Faulted && logs == 0,
                "native DPI change during pixel callback must invalidate its result");
        });

        await check("HOST-03 cancellation beats callback-induced DPI drift", async () =>
        {
            var desktop = new Desktop();
            using var cts = new CancellationTokenSource();
            var (host, events) = CreateHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop),
                new Cursor { X = 50, Y = 70 });
            host.OnMouseMove += (_, _) =>
            {
                desktop.Monitors[1] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(0, 0, 1920, 1080), "RIGHT", 168, 168);
                cts.Cancel();
            };
            var (registry, compiled) = Compile("cursormove\nlog 'not reached'\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Need(outcome.Status == MacroRunStatus.Cancelled &&
                events.SequenceEqual(new[] { "move:50,70" }),
                "cancelled callback must not be masked by a concurrent monitor change");
        });

        await check("HOST-03 cursor script cancellation during sample prevents all callbacks", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            using var cts = new CancellationTokenSource();
            var cursor = new Cursor { X = 40, Y = 60, OnSample = cts.Cancel };
            var (host, events) = CreateHost(snapshot, cursor);
            var (registry, compiled) = Compile("cursormove\nlog 'never'\n");
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Need(result.Status == MacroRunStatus.Cancelled && events.Count == 0 && cursor.Calls == 1,
                "cancelled OS sampling must not publish a sample, input, or log");
        });

        await check("HOST-03 cursor script partial native failure denied without callback", async () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { Success = false };
            var (host, events) = CreateHost(snap, cursor);
            var (registry, compiled) = Compile("cursorclick\n");
            var outcome = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(outcome.Status == MacroRunStatus.Faulted && cursor.Calls == 1 &&
                events.Count == 0 && !host.HasPotentiallyHeldInput,
                "Win32 sampling failure cannot create an unearned input-recovery journal");
        });

        await check("HOST-03 cursor click partial callback must release during runtime cleanup", async () =>
        {
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(new Desktop());
            var host = MacroExtEventHost.CreateStrictCursorHost(snap, new Cursor());
            var events = new List<string>();
            host.OnMouseMove += (_, _) => events.Add("move");
            host.OnSendMouseKey += (_, action) =>
            {
                events.Add(action);
                if (action == "click") throw new InvalidOperationException("injected button state uncertain");
            };
            var (registry, compiled) = Compile("cursorclick\n");
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Need(result.Status == MacroRunStatus.Faulted && !host.HasPotentiallyHeldInput &&
                events.SequenceEqual(new[] { "move", "click", "up" }),
                "runtime must recover uncertain click without second click");
        });

        await check("HOST-03 physical cursor plugin rejects non-strict host before external effects", async () =>
        {
            var ordinary = new MacroExtEventHost();
            int events = 0;
            ordinary.OnTestOut += _ => events++;
            var (registry, compiled) = Compile("log 'before'\ncursormove\n");
            var result = await new MacroRuntime().RunAsync(compiled, registry, ordinary);
            Need(result.Status == MacroRunStatus.CapabilityMissing && events == 0,
                "ordinary host must not obtain physicalcursor capability");
        });

        await check("HOST-03 forged capability cannot bypass runtime host contract", async () =>
        {
            var fake = new ForgedCapabilityHost();
            var (registry, compiled) = Compile("log 'should not run'\ncursormove\n");
            var result = await new MacroRuntime().RunAsync(compiled, registry, fake);
            Need(result.Status == MacroRunStatus.CapabilityMissing && fake.Logs == 0,
                "required IPhysicalCursorActions host contract denies fake capability before log");
        });

        await check("HOST-03 cursor provider registration is atomic across duplicate batches", () =>
        {
            var registry = new CommandRegistry();
            PhysicalCursorCommands.Register(registry);
            var previous = registry.Snapshot();
            bool denied = false;
            try { PhysicalCursorCommands.Register(registry); }
            catch (InvalidOperationException) { denied = true; }
            Need(denied && registry.Snapshot().Fingerprint == previous.Fingerprint &&
                registry.Snapshot().Commands.Count == previous.Commands.Count,
                "duplicate export batch must not partially mutate catalog");
            return Task.CompletedTask;
        });

        await check("HOST-03 physical cursor plugin null registry rejected", () =>
        {
            try { PhysicalCursorCommands.Register(null!); }
            catch (ArgumentNullException) { return Task.CompletedTask; }
            throw new InvalidOperationException("null command registry accepted");
        });
    }
}
