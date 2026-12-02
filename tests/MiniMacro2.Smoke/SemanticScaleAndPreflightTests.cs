using System.Text;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class SemanticScaleAndPreflightTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Semantic diagnostics capped with explicit truncation marker", () =>
        {
            var source = new StringBuilder();
            for (int i = 0; i < 400; i++) source.Append("log missing_").Append(i).Append('\n');
            var result = Compile(source.ToString());
            Assert(!result.Success && result.Program == null, "semantic errors prevent execution");
            Assert(result.Diagnostics.Count == 257, "256 errors plus a single marker");
            Assert(result.Diagnostics.Last().Code == "MM2-E-DIAGNOSTIC-BUDGET", "semantic marker");
            Assert(result.Diagnostics.Take(256).All(d => d.Code == "MM2-E-UNKNOWN"), "diagnostic identity");
            return Task.CompletedTask;
        });
        await check("Semantic diagnostics below limit remain complete", () =>
        {
            var result = Compile("log missing_a\nlog missing_b\n");
            Assert(!result.Success && result.Diagnostics.Count == 2, "two exact errors");
            Assert(result.Diagnostics.All(d => d.Code == "MM2-E-UNKNOWN"), "no artificial marker");
            return Task.CompletedTask;
        });
        await check("Forward procedure return chain infers final numeric kind", () =>
        {
            var result = Compile(ForwardReturnChain(160, "if P0() {\nlog \"forbidden\"\n}\n"));
            Assert(!result.Success && result.Program == null, "boolean condition must be rejected");
            Assert(result.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
                "forward return chain must infer Number, not unknown");
            return Task.CompletedTask;
        });
        await check("Forward return chain executes with a bounded runtime depth", async () =>
        {
            var registry = new CommandRegistry();
            var compilation = new MacroCompiler().Compile(ForwardReturnChain(24,
                "log text(P0())\n"), registry);
            Assert(compilation.Success, string.Join(";", compilation.Diagnostics));
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "forward chain execution");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:7" }), "correct inferred result at runtime");
        });
        await check("Dependency index includes calls stored in locals", () =>
        {
            var source = "if Outer() {\nlog \"forbidden\"\n}\n"
                + "proc Outer() {\nlocal result = Inner()\nreturn result\n}\n"
                + "proc Inner() {\nreturn 42\n}\n";
            var compiled = Compile(source);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
                "local assignment dependency must propagate Number");
            return Task.CompletedTask;
        });
        await check("Dependency index includes conditional return calls", () =>
        {
            var source = "if Outer() {\nlog \"forbidden\"\n}\n"
                + "proc Outer() {\nif true {\nreturn Inner()\n} else {\nreturn 3\n}\n}\n"
                + "proc Inner() {\nreturn 7\n}\n";
            var compiled = Compile(source);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
                "nested branch dependency must propagate Number");
            return Task.CompletedTask;
        });
        await check("Recursive return types remain unknown without false static rejection", async () =>
        {
            var registry = new CommandRegistry();
            var compilation = new MacroCompiler().Compile(
                "local x = A()\nproc A() {\nreturn B()\n}\nproc B() {\nreturn A()\n}\n", registry);
            Assert(compilation.Success, string.Join(";", compilation.Diagnostics));
            var run = await new MacroRuntime().RunAsync(compilation.Program!, registry, new RecordingHost());
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-DEPTH",
                "runtime call-depth budget must stop recursive cycle");
        });
        await check("Long transitive host preflight avoids recursive call-graph traversal", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, new RecordingHost());
            var source = new StringBuilder("log \"forbidden\"\nrun P0()\n");
            const int count = 512;
            for (int i = 0; i < count; i++)
            {
                source.Append("proc P").Append(i).Append("() {\n");
                if (i + 1 < count) source.Append("run P").Append(i + 1).Append("()\n");
                else source.Append("key \"F1\"\n");
                source.Append("}\n");
            }
            var compiled = new MacroCompiler().Compile(source.ToString(), registry);
            Assert(compiled.Success, string.Join(";", compiled.Diagnostics.Take(5)));
            var host = new RecordingHost();
            host.CapabilitySet.Remove("keyboard");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.CapabilityMissing, "transitive capability gate");
            Assert(host.Trace.Count == 0, "preflight must deny before first log or key");
        });
    }

    private static CompilationResult Compile(string source)
        => new MacroCompiler().Compile(source, new CommandRegistry());

    private static string ForwardReturnChain(int count, string script)
    {
        var source = new StringBuilder(script);
        for (int i = 0; i < count; i++)
        {
            source.Append("proc P").Append(i).Append("() {\nreturn ");
            if (i + 1 < count) source.Append("P").Append(i + 1).Append("()");
            else source.Append('7');
            source.Append("\n}\n");
        }
        return source.ToString();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
