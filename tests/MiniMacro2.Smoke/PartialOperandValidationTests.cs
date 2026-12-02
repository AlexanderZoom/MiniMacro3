using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class PartialOperandValidationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Known non-bool left with dynamic right is rejected", () =>
        {
            Reject("proc F(x) { return 1 and x }\n", "MM2-E-BOOL-TYPE");
            return Task.CompletedTask;
        });
        await check("Known non-bool right with dynamic left is rejected", () =>
        {
            Reject("proc F(x) { return x or 1 }\n", "MM2-E-BOOL-TYPE");
            return Task.CompletedTask;
        });
        await check("Known string multiply with dynamic other operand is rejected", () =>
        {
            Reject("proc F(x) { return \"a\" * x }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Known bool divide with dynamic other operand is rejected", () =>
        {
            Reject("proc F(x) { return x / true }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Known string ordered comparison with dynamic operand is rejected", () =>
        {
            Reject("proc F(x) { return \"a\" < x }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Known bool plus dynamic operand is rejected", () =>
        {
            Reject("proc F(x) { return x + true }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Known duration times dynamic operand is rejected", () =>
        {
            Reject("proc F(x) { return 1s * x }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Known bool minus dynamic operand is rejected", () =>
        {
            Reject("proc F(x) { return false - x }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Unknown operands do not trigger false static rejection", () =>
        {
            Accept("proc F(x) { return x and true }\nproc G(x) { return x + 1 }\n"
                + "proc H(x) { return x == 1 }\nproc J(x) { return x * 2 }\n");
            return Task.CompletedTask;
        });
        await check("Compatible known operands execute with original semantics", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log text(1 + 2)\nlog text(true and false)\n"
                + "log text(1s < 2s)\nlog \"a\" + \"b\"\n", registry);
            Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "run");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:3", "LOG:false", "LOG:true", "LOG:ab" }), "trace");
        });
    }

    private static void Reject(string script, string code)
    {
        var compiled = new MacroCompiler().Compile("log \"before\"\n" + script, new CommandRegistry());
        Assert(!compiled.Success && compiled.Program == null, "unexpected compile success");
        Assert(compiled.Diagnostics.Any(d => d.Code == code), "missing " + code + ": " + string.Join(";", compiled.Diagnostics));
    }
    private static void Accept(string script)
    {
        var compiled = new MacroCompiler().Compile(script, new CommandRegistry());
        Assert(compiled.Success, "over-rejection: " + string.Join(";", compiled.Diagnostics));
    }
    private static void Assert(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
