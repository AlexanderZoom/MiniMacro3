using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Real headless Automation bridge conformance, including negative host boundaries.</summary>
internal static class HostMatrixConformanceTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-02 modifier chord, held-key order and unknown-key refusal", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var run = await Execute("key 'Ctrl+S'\nkeydown 'Alt'\nkeyup 'Alt'\n", host);
            Require(run.Status == MacroRunStatus.Completed, "keyboard run");
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl+S:press", "KEY:Alt:down", "KEY:Alt:up" }),
                "keyboard callback order");
            trace.Clear();
            var wrong = await Execute("key 'Ctrl+UnknownKey'\nlog 'bad'\n", host);
            Require(wrong.Status == MacroRunStatus.Faulted && wrong.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0, "unknown key is rejected without effects");
        });
        await check("HOST-03 negative-origin physical monitors and immutable boundary validation", async () =>
        {
            var bounds = new PhysicalPixelBounds(-1920, -120, 3840, 1200);
            Require(bounds.Contains(-1920, -120) && bounds.Contains(1919, 1079) &&
                !bounds.Contains(1920, 0) && !bounds.Contains(-1921, 0), "exclusive virtual desktop");
            var trace = new List<string>();
            var host = Connected(trace, bounds);
            var run = await Execute("move -1900, 44\nclick -1919, -100\nlog pixel(-1920, -120)\n", host);
            Require(run.Status == MacroRunStatus.Completed, "physical multi-monitor run");
            Require(trace.SequenceEqual(new[] { "MOVE:-1900,44", "MOVE:-1919,-100", "MOUSE:left:click",
                "PIXEL:-1920,-120", "LOG:#AaBbCc" }), "unscaled negative physical pixels");
            trace.Clear();
            var outside = await Execute("click 1920, 0\n", host);
            Require(outside.Status == MacroRunStatus.Faulted && outside.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0, "outside click denied before moving or pressing");
            var invalidPixel = await Execute("log pixel(-1921, 50)\n", host);
            Require(invalidPixel.Status == MacroRunStatus.Faulted && trace.Count == 0,
                "outside pixel denied before screen callback");
            foreach (var invalid in new[] { (0, 1), (-1, 4), (1, 0) })
            {
                try { _ = new PhysicalPixelBounds(0, 0, invalid.Item1, invalid.Item2); throw new Exception("accepted bounds"); }
                catch (ArgumentOutOfRangeException) { }
            }
            try { _ = new PhysicalPixelBounds(int.MaxValue, 0, 2, 1); throw new Exception("overflow"); }
            catch (ArgumentOutOfRangeException) { }
        });
        await check("HOST-03 split monitor layout rejects gaps despite bounding desktop rectangle", async () =>
        {
            var left = new PhysicalPixelBounds(-1920, -150, 1280, 1080);
            var right = new PhysicalPixelBounds(0, 0, 1920, 1080);
            var layout = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels, left, right);
            Require(layout.Contains(-1920, -150) && layout.Contains(-641, 929) &&
                layout.Contains(0, 0) && layout.Contains(1919, 1079), "physical monitor edges");
            Require(!layout.Contains(-640, 150) && !layout.Contains(-1, 150) &&
                !layout.Contains(1920, 100), "empty monitor gap is excluded");
            var trace = new List<string>();
            var host = ConnectedLayout(trace, layout);
            var good = await Execute("move -1919, -149\nclick 1919, 1079\nlog pixel(0, 0)\n", host);
            Require(good.Status == MacroRunStatus.Completed && trace.SequenceEqual(new[]
            {
                "MOVE:-1919,-149", "MOVE:1919,1079", "MOUSE:left:click", "PIXEL:0,0", "LOG:#AaBbCc"
            }), "unscaled physical input and screenshot events");
            trace.Clear();
            var rejected = await Execute("move -1, 150\n", host);
            Require(rejected.Status == MacroRunStatus.Faulted && rejected.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0, "mouse gap rejected without callback");
            var rejectedPixel = await Execute("log pixel(-640, 150)\n", host);
            Require(rejectedPixel.Status == MacroRunStatus.Faulted && trace.Count == 0,
                "pixel gap rejected without callback");
        });
        await check("HOST-03 DPI logical source denies in-range values before ANY script effects", async () =>
        {
            var physical = new PhysicalPixelBounds(0, 0, 3840, 2160);
            var layout = new PhysicalMonitorLayout(ScreenCoordinateUnits.DpiLogicalPixels, physical);
            Require(!layout.AcceptsPhysicalPixels && !layout.Contains(100, 100),
                "logical coordinates are not physical despite matching numeric bounds");
            var trace = new List<string>();
            var host = ConnectedLayout(trace, layout);
            Require(!host.Capabilities.Contains("mouse") && !host.Capabilities.Contains("screen"),
                "no physical coordinate capabilities may be advertised");
            foreach (string script in new[]
            {
                "log 'must-not-log'\nmove 100, 100\n",
                "log 'must-not-log'\nclick 100, 100\n",
                "log 'must-not-log'\nlog pixel(100, 100)\n"
            })
            {
                var denied = await Execute(script, host);
                Require(denied.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                    "logical source must fail full-run preflight before any host effect");
            }
            try { await host.MoveAsync(100, 100, default); throw new Exception("logical direct move accepted"); }
            catch (InvalidOperationException) { }
            try { await host.PixelAsync(100, 100, default); throw new Exception("logical direct pixel accepted"); }
            catch (InvalidOperationException) { }
            Require(trace.Count == 0, "direct logical operations cannot bypass validation");
        });
        await check("HOST-03 monitor layout immutable and invalid or overlapping geometry denied", () =>
        {
            var areas = new[]
            {
                new PhysicalPixelBounds(-200, 0, 200, 100),
                new PhysicalPixelBounds(0, 0, 200, 100)
            };
            var layout = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels, areas);
            areas[0] = new PhysicalPixelBounds(900, 900, 10, 10);
            Require(layout.Contains(-199, 4) && !layout.Contains(902, 902),
                "mutating caller array cannot retarget physical callbacks");
            try
            {
                _ = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels, areas[1], areas[1]);
                throw new Exception("overlapping monitors accepted");
            }
            catch (ArgumentException) { }
            try
            {
                _ = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels);
                throw new Exception("empty layout accepted");
            }
            catch (ArgumentOutOfRangeException) { }
            try
            {
                _ = new PhysicalMonitorLayout((ScreenCoordinateUnits)42, areas);
                throw new Exception("unknown units accepted");
            }
            catch (ArgumentOutOfRangeException) { }
            try
            {
                _ = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels, new PhysicalPixelBounds[1]);
                throw new Exception("default rectangle accepted");
            }
            catch (ArgumentException) { }
            return Task.CompletedTask;
        });
        await check("HOST-04 rule predicate is boolean and missing service fails preflight", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var result = await Execute("if rule('Ready') { log 'ready' }\n", host);
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "RULE:Ready", "LOG:ready" }), "named rule true");
            var missing = new MacroExtEventHost();
            missing.OnTestOut += s => trace.Add("UNEXPECTED:" + s);
            trace.Clear();
            var denied = await Execute("log 'before'\nif rule('Ready') { log 'bad' }\n", missing);
            Require(denied.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "no false ReadyIndicator without capability");
        });
        await check("HOST-05 legacy screen-rule execute and result keep exact callback arguments", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var done = await Execute("sr_execute 'Rule A', 'start'\nlog sr_result('Rule A','Box B','query')\n", host);
            Require(done.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "SR:Rule A:start", "SRRESULT:Rule A:Box B:query", "LOG:ready" }),
                "MacroExt three-field callback bridge");
            trace.Clear();
            host.OnScreenRuleResult += (a, b, c) => "ambiguous";
            var denied = await Execute("log sr_result('R','B','Q')\n", host);
            Require(denied.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "ambiguous return subscriber not advertised as service");
        });
        await check("HOST-06 OCR named area returns text and callback failure is redacted", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var done = await Execute("log ocr('Status Region')\n", host);
            Require(done.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "OCR:Status Region", "LOG:detected" }), "named area query");
            var missing = new MacroExtEventHost();
            missing.OnTestOut += s => trace.Add("UNEXPECTED:" + s);
            trace.Clear();
            Require((await Execute("log 'before'\nlog ocr('Absent')\n", missing)).Status ==
                MacroRunStatus.CapabilityMissing && trace.Count == 0, "missing OCR is explicit");
            // Runtime-admitted callback exceptions must never return private OCR text.
            var broken = new MacroExtEventHost();
            broken.OnReadOcr += area => throw new InvalidOperationException("OCR_PRIVATE_FRAME");
            broken.OnTestOut += s => trace.Add("UNEXPECTED:" + s);
            var failed = await Execute("log ocr('Status Region')\n", broken);
            Require(failed.Status == MacroRunStatus.Faulted && failed.ErrorCode == "MM2-E-HOST" &&
                !failed.ErrorMessage.Contains("OCR_PRIVATE_FRAME") && trace.Count == 0, "OCR exception redaction");
        });
        await check("HOST-07 pixel preserves RGB hex and rejects invalid colors before logging", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var good = await Execute("log pixel(5, 6)\n", host);
            Require(good.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "PIXEL:5,6", "LOG:#AaBbCc" }), "exact color contract");
            trace.Clear();
            var bad = new MacroExtEventHost();
            bad.OnGetPixel += (x, y) => "PRIVATE-PIXEL";
            bad.OnTestOut += text => trace.Add(text);
            var result = await Execute("log pixel(1,2)\n", bad);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0 && !result.ErrorMessage.Contains("PRIVATE"), "invalid color rejected safely");
        });
        await check("HOST-08 window predicate passes exact title under explicit host matching policy", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var result = await Execute("if window_active('Editor') { log 'yes' }\n" +
                "if window_active('editor') { log 'bad' }\n", host);
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "WINDOW:Editor", "LOG:yes", "WINDOW:editor" }),
                "host-supplied case-sensitive exact-match strategy");
            trace.Clear();
            var missing = new MacroExtEventHost();
            missing.OnTestOut += s => trace.Add(s);
            Require((await Execute("log 'prior'\nif window_active('Editor') { log 'bad' }\n", missing)).Status ==
                MacroRunStatus.CapabilityMissing && trace.Count == 0, "window capability preflight");
        });
        await check("HOST-09 absent adapter capability blocks earlier effects before any callback", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var source = "log 'prior'\nkey 'F1'\nlog ocr('Area')\n";
            var program = new MacroCompiler().Compile(source, registry);
            Require(program.Success, "pack compile");
            var trace = new List<string>();
            var host = Connected(trace);
            // Alternate fresh runtime host has no OCR, despite full pack at compile time.
            var restricted = new MacroExtEventHost();
            restricted.OnTestOut += s => trace.Add("LOG:" + s);
            restricted.OnSendKeyboardKey += (keys, action) => trace.Add("KEY:" + action);
            restricted.OnTypeText += s => trace.Add("TYPE:" + s);
            var run = await new MacroRuntime().RunAsync(program.Program!, registry, restricted);
            Require(run.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "runtime host capabilities not inferred from descriptor registration");
        });
        await check("HOST-10 Core assembly remains free of Automation and Windows GUI references", () =>
        {
            var names = typeof(MacroRuntime).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToArray();
            Require(!names.Any(n => n.Contains("Automation") || n.Contains("FastFingers") ||
                n.Contains("PresentationFramework") || n.Contains("WindowsForms")), "Core dependencies");
            return Task.CompletedTask;
        });
    }

    private static MacroExtEventHost ConnectedLayout(List<string> trace, PhysicalMonitorLayout layout)
    {
        var host = new MacroExtEventHost(layout, maxPendingSessions: 3);
        host.OnMouseMove += (x, y) => trace.Add($"MOVE:{x},{y}");
        host.OnSendMouseKey += (key, action) => trace.Add($"MOUSE:{key}:{action}");
        host.OnMouseWheel += (delta, horizontal) => trace.Add($"WHEEL:{delta}:{horizontal}");
        host.OnGetPixel += (x, y) => { trace.Add($"PIXEL:{x},{y}"); return "#AaBbCc"; };
        host.OnTestOut += text => trace.Add("LOG:" + text);
        return host;
    }

    private static MacroExtEventHost Connected(List<string> trace, PhysicalPixelBounds? bounds = null)
    {
        var host = new MacroExtEventHost(3, bounds);
        host.OnSendKeyboardKey += (keys, action) => trace.Add("KEY:" + string.Join("+", keys) + ":" + action);
        host.OnTypeText += s => trace.Add("TYPE:" + s);
        host.OnMouseMove += (x, y) => trace.Add($"MOVE:{x},{y}");
        host.OnSendMouseKey += (key, action) => trace.Add($"MOUSE:{key}:{action}");
        host.OnMouseWheel += (delta, horizontal) => trace.Add($"WHEEL:{delta}:{horizontal}");
        host.OnReadOcr += area => { trace.Add("OCR:" + area); return "detected"; };
        host.OnGetPixel += (x, y) => { trace.Add($"PIXEL:{x},{y}"); return "#AaBbCc"; };
        host.OnRuleState += name => { trace.Add("RULE:" + name); return name == "Ready"; };
        host.OnScreenRuleExecute += (name, command) => trace.Add("SR:" + name + ":" + command);
        host.OnScreenRuleResult += (name, box, command) =>
            { trace.Add($"SRRESULT:{name}:{box}:{command}"); return "ready"; };
        host.OnWindowActive += title => { trace.Add("WINDOW:" + title); return title == "Editor"; };
        host.OnTestOut += s => trace.Add("LOG:" + s);
        return host;
    }

    private static async Task<MacroRunResult> Execute(string source, MacroExtEventHost host)
    {
        var registry = new CommandRegistry();
        AutomationProvider.RegisterAll(registry);
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null,
            "fixture compile: " + string.Join(";", compiled.Diagnostics));
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
