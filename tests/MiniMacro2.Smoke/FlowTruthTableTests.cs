using System.Globalization;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Exhaustive small-domain preflight-vs-runtime flow regressions.</summary>
internal static class FlowTruthTableTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Boolean flow truth table preserves preflight and runtime agreement", async () =>
        {
            foreach (bool left in new[] { false, true })
                foreach (bool right in new[] { false, true })
                    foreach (string op in new[] { "and", "or" })
                        foreach (bool negate in new[] { false, true })
                        {
                            bool expected = op == "and" ? left && right : left || right;
                            if (negate) expected = !expected;
                            string condition = (negate ? "not (" : "")
                                + (left ? "true" : "false") + " " + op + " "
                                + (right ? "true" : "false") + (negate ? ")" : "");
                            await CheckAdmission("if " + condition + " { restricted } else { log \"safe\" }\n",
                                expected);
                        }
        });
        await check("Numeric comparison truth table preserves preflight and runtime agreement", async () =>
        {
            foreach (int left in new[] { -2, -1, 0, 1, 2 })
                foreach (int right in new[] { -2, -1, 0, 1, 2 })
                    foreach (string op in new[] { "<", "<=", ">", ">=", "==", "!=" })
                    {
                        bool expected = Compare(left, right, op);
                        string condition = "(" + left.ToString(CultureInfo.InvariantCulture) + " " + op + " "
                            + right.ToString(CultureInfo.InvariantCulture) + ")";
                        await CheckAdmission("if " + condition + " { restricted } else { log \"safe\" }\n",
                            expected);
                    }
        });
    }

    private static async Task CheckAdmission(string source, bool shouldDeny)
    {
        int effects = 0;
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("flow.table", "1", "restricted", "restricted",
            CommandKind.Action, 0, 0, "missing", (args, token) =>
            {
                effects++;
                return Task.FromResult(MacroValue.Unit);
            }));
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Assert(result.Status == (shouldDeny ? MacroRunStatus.CapabilityMissing : MacroRunStatus.Completed),
            "flow mismatch: " + source + " status=" + result.Status);
        Assert(effects == 0 && host.Trace.SequenceEqual(shouldDeny
            ? Array.Empty<string>() : new[] { "LOG:safe" }), "preflight effects mismatch: " + source);
    }

    private static bool Compare(int left, int right, string op)
        => op switch
        {
            "<" => left < right,
            "<=" => left <= right,
            ">" => left > right,
            ">=" => left >= right,
            "==" => left == right,
            "!=" => left != right,
            _ => throw new InvalidOperationException("Unknown comparison")
        };

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
