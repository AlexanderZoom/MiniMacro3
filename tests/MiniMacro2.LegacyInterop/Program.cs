using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MiniMacro;
using MiniMacro2.Automation;
using MiniMacro2.Compatibility;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

// This Windows-only test invokes an owner-supplied legacy DLL with four bounded,
// fixed scripts and intercepted callbacks. No real mouse, keyboard, screen,
// dialogs, network operations or arbitrary third-party macro scripts are run.
// It is deliberately NOT part of the portable .NET solution.
internal static class Program
{
    private const string LegacySha256 =
        "24f64bc37d666bd9b42007500d84e455a1646cf35cb0cfb0464258ebdc8a6493";

    private static int Main()
    {
        try
        {
            CheckAssemblyCoexistence();
            ProbeReadOnlyNativeWindowsDesktop();
            RunCase("C1", "keypress f1\ntypetext \"hello\"",
                "key 'F1'\ntype 'hello'\n",
                new[] { "KEY:F1:press", "TYPE:hello" });
            RunCase("C2", "keydown f1\nkeyup f1",
                "keydown 'F1'\nkeyup 'F1'\n",
                new[] { "KEY:F1:down", "KEY:F1:up" });
            RunCase("C3", "wait 1\nkeypress f1",
                "wait 1ms\nkey 'F1'\n",
                new[] { "KEY:F1:press" });
            RunCase("C4", "mousemove 7 9",
                "move 7, 9\n",
                new[] { "MOVE:7,9" });
            Console.WriteLine("CMP06_REAL_LEGACY_BINARY_TRACES_PASS: 4 fixed cases");
            return 0;
        }
        catch (Exception e)
        {
            // No raw script/trace arguments or exception messages in CI logs.
            Console.Error.WriteLine("LEGACY_INTEROP_FAIL: " + e.GetType().Name);
            return 1;
        }
    }

    private static void CheckAssemblyCoexistence()
    {
        byte[] actual = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "MiniMacro.dll"));
        if (actual.Length > 128 * 1024 ||
            !Convert.ToHexString(SHA256.HashData(actual)).Equals(LegacySha256,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Legacy DLL identity invalid");
        Assembly oldAssembly = typeof(MacroExt).Assembly;
        Assembly core = typeof(MacroRuntime).Assembly;
        Assembly automation = typeof(MacroExtEventHost).Assembly;
        Assembly compatibility = typeof(LegacyTraceFixture).Assembly;
        if (oldAssembly == core || oldAssembly == automation || oldAssembly == compatibility ||
            oldAssembly.GetName().Name != "MiniMacro" ||
            core.GetName().Name != "MiniMacro2.Core" ||
            compatibility.GetName().Name != "MiniMacro2.Compatibility" ||
            !AppDomain.CurrentDomain.GetAssemblies().Contains(oldAssembly) ||
            !AppDomain.CurrentDomain.GetAssemblies().Contains(core))
            throw new InvalidOperationException("Legacy and modern assemblies not co-loaded");
        if (oldAssembly.GetType("MiniMacro.MacroAnalyzer") == null ||
            oldAssembly.GetType("MiniMacro.MacroExecutor") == null)
            throw new InvalidOperationException("Legacy public ABI missing");
        Console.WriteLine("CMP04_REAL_ASSEMBLY_COLOAD_PASS");
    }

    private static void ProbeReadOnlyNativeWindowsDesktop()
    {
        // Inspection only: do not create input delegates or synthesize a DPI scale.
        // Hosted Windows runners commonly have only one virtual monitor; this
        // does not prove mixed-DPI coordinates or HOST-03 acceptance.
        try
        {
            PhysicalMonitorLayout layout = WindowsPhysicalDesktop.Capture();
            if (layout.Monitors.Count == 0 || !layout.AcceptsPhysicalPixels)
                throw new InvalidOperationException("Native layout invalid");
            Console.WriteLine("HOST03_WINDOWS_NATIVE_PROBE_READONLY: valid-aware-thread");
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine("HOST03_WINDOWS_NATIVE_PROBE_READONLY: unaware-thread-denied");
        }
    }

    private static void RunCase(string caseId, string oldSource, string newSource, string[] expected)
    {
        // Only fixed, non-sensitive test identifiers and stages are ever emitted.
        string stage = "legacy-setup";
        try
        {
            var oldEvents = new List<string>();
            var oldHost = new MacroExt();
            oldHost.OnCheckKeyboardKey += key => key == "f1";
            oldHost.OnSendKeyboardKey += (keys, action) =>
                oldEvents.Add("KEY:" + string.Join("+", keys).ToUpperInvariant() + ":" + action);
            oldHost.OnTypeText += text => oldEvents.Add("TYPE:" + text);
            oldHost.OnMouseMove += (x, y) => oldEvents.Add("MOVE:" + x + "," + y);
            var executor = new MacroExecutor(oldHost);
            var legacy = new MacroAnalyzer(oldSource, "", "", executor);
            stage = "legacy-parse";
            legacy.Parse();
            if (legacy.hasError()) throw new InvalidOperationException("Legacy parse failed");
            stage = "legacy-run";
            legacy.Execute();
            stage = "legacy-expected";
            if (!oldEvents.SequenceEqual(expected))
                throw new InvalidOperationException("Legacy callback mismatch");

            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            stage = "modern-compile";
            CompilationResult compilation = new MacroCompiler().Compile(newSource, registry);
            if (!compilation.Success)
                throw new InvalidOperationException("Modern compile failed");
            var modernEvents = new List<string>();
            var modernHost = new MacroExtEventHost();
            modernHost.OnSendKeyboardKey += (keys, action) =>
                modernEvents.Add("KEY:" + string.Join("+", keys).ToUpperInvariant() + ":" + action);
            modernHost.OnTypeText += text => modernEvents.Add("TYPE:" + text);
            modernHost.OnMouseMove += (x, y) => modernEvents.Add("MOVE:" + x + "," + y);
            // Capabilities are deliberately all-or-nothing: provide the entire
            // mouse group, but unexpected physical callbacks must fail the test.
            modernHost.OnSendMouseKey += (_, _) =>
                throw new InvalidOperationException("Unexpected mouse button callback");
            modernHost.OnMouseWheel += (_, _) =>
                throw new InvalidOperationException("Unexpected mouse wheel callback");
            stage = "modern-run";
            MacroRunResult result = new MacroRuntime().RunAsync(
                compilation.Program!, registry, modernHost).GetAwaiter().GetResult();
            stage = "modern-expected";
            if (result.Status != MacroRunStatus.Completed || !modernEvents.SequenceEqual(expected))
                throw new InvalidOperationException("Modern callback mismatch");

            // The legacy DLL actually produced the reference events above. The XML
            // envelope is constructed for this test, not a historical user document.
            byte[] xml = Encoding.UTF8.GetBytes("<Macro><Main>" +
                System.Security.SecurityElement.Escape(oldSource) + "</Main></Macro>");
            stage = "capture";
            LegacyTraceFixture witness = LegacyTraceFixture.Capture(xml, "real-dll-intercept", oldEvents);
            stage = "trace-compare";
            if (!witness.Compare(xml, modernEvents).Matches)
                throw new InvalidOperationException("Cross-engine callback difference");
            stage = "negative-controls";
            byte[] altered = Encoding.UTF8.GetBytes("<Macro><Main>" +
                System.Security.SecurityElement.Escape(oldSource + "\n") + "</Main></Macro>");
            if (witness.Compare(altered, modernEvents).Code != "CMP-TRACE-SOURCE-MISMATCH")
                throw new InvalidOperationException("Incorrect source identity accepted");
            if (modernEvents.Count > 1 &&
                witness.Compare(xml, modernEvents.AsEnumerable().Reverse()).Matches)
                throw new InvalidOperationException("Incorrect event order accepted");
            Console.WriteLine("CMP06_REAL_EVENT_CASE_PASS " + caseId);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("CMP06_BOUNDED_FAILURE " + caseId + " " + stage +
                " " + exception.GetType().Name);
            throw;
        }
    }
}
