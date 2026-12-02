using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ArrayLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Array literal, zero-based index and multiline syntax", async () =>
        {
            await Trace("local a = [\n  \"alpha\",\n  \"beta\"\n]\nlog a[0]\nlog a[1]\n",
                "LOG:alpha", "LOG:beta");
        });

        await check("Array indexed assignment is immutable across aliases", async () =>
        {
            await Trace("local a = [\"a\", \"b\"]\nlocal snapshot = a\na[0] = \"changed\"\n"
                + "log a[0]\nlog snapshot[0]\n",
                "LOG:changed", "LOG:a");
        });

        await check("Nested array assignment rebuilds only target path", async () =>
        {
            await Trace("local grid = [[1, 2], [3, 4]]\nlocal before = grid\ngrid[1][0] = 9\n"
                + "log text(grid[1][0])\nlog text(grid[0][1])\nlog text(before[1][0])\n",
                "LOG:9", "LOG:2", "LOG:3");
        });

        await check("for-in iterates array values and supports break continue", async () =>
        {
            await Trace("for value in [1, 2, 3] {\nif value == 2 {\ncontinue\n}\n"
                + "log text(value)\nif value == 3 {\nbreak\n}\n}\n",
                "LOG:1", "LOG:3");
        });

        await check("Array functions are pure and length is overloaded", async () =>
        {
            await Trace("local a = [3, 1, 2]\nlocal b = array_add(a, 4)\n"
                + "local c = array_insert(b, 1, 9)\nlocal d = array_remove(c, 0)\n"
                + "local e = array_reverse(array_sort(d))\nlocal s = array_slice(e, 1, 2)\n"
                + "log text(length(a))\nlog text(length(e))\nlog text(e[0])\n"
                + "log text(s[0])\nlog text(array_contains(e, 9))\n"
                + "log text(array_indexof(e, 4))\nlog text(length(array_clear(e)))\n"
                + "log text(length(\"old\"))\n",
                "LOG:3", "LOG:4", "LOG:9", "LOG:4", "LOG:true", "LOG:1", "LOG:0", "LOG:3");
        });

        await check("Array procedure parameter and return do not mutate caller", async () =>
        {
            await Trace("local original = [1, 2]\nlocal changed = Change(original)\n"
                + "log text(original[0])\nlog text(changed[0])\n"
                + "proc Change(values) {\nvalues[0] = 7\nreturn values\n}\n",
                "LOG:1", "LOG:7");
        });

        await check("Array equality is structural", async () =>
        {
            await Trace("log text([1, [\"x\"]] == [1, [\"x\"]])\n"
                + "log text([1, 2] != [2, 1])\n",
                "LOG:true", "LOG:true");
        });

        await check("Array bounds and index types fail without later effects", async () =>
        {
            var registry = new CommandRegistry();
            var outOfRange = Compile("local a = [1]\nlog text(a[1])\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(outOfRange, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-INDEX",
                "bounds runtime fault");
            Assert(host.Trace.Count == 0, "no effects after failed index");

            var badType = new MacroCompiler().Compile("local a = [1]\nlog text(a[\"0\"])\n",
                new CommandRegistry());
            Assert(!badType.Success && badType.Diagnostics.Any(d => d.Code == "MM2-E-INDEX-TYPE"),
                "static index type");
        });

        await check("Array builtins preserve stable bounds and sort diagnostics", async () =>
        {
            var registry = new CommandRegistry();
            var remove = Compile("local a = array_remove([1], 2)\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var removed = await new MacroRuntime().RunAsync(remove, registry, host);
            Assert(removed.Status == MacroRunStatus.Faulted && removed.ErrorCode == "MM2-E-INDEX",
                "remove bounds fault");
            Assert(host.Trace.Count == 0, "remove no later effects");

            registry = new CommandRegistry();
            var mixed = Compile("local a = array_sort([1, \"x\"])\nlog \"bad\"\n", registry);
            host = new RecordingHost();
            var sorted = await new MacroRuntime().RunAsync(mixed, registry, host);
            Assert(sorted.Status == MacroRunStatus.Faulted && sorted.ErrorCode == "MM2-E-ARRAY-SORT",
                "mixed sort fault");
            Assert(host.Trace.Count == 0, "sort no later effects");
        });

        await check("Array literal element budget is enforced at compile time", () =>
        {
            string source = "local tooMany = [" + string.Join(",", Enumerable.Repeat("0", 4097)) + "]\n";
            var result = new MacroCompiler().Compile(source, new CommandRegistry());
            Assert(!result.Success && result.Diagnostics.Any(d => d.Code == "MM2-E-COLLECTION-BUDGET"),
                "collection literal budget");
            return Task.CompletedTask;
        });

        await check("Public provider API can return array values", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("array.host", "1", "values", "host_values",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(
                    MacroValue.FromArray(new[] { MacroValue.From(4.0), MacroValue.From(5.0) })),
                resultKind: MacroValueKind.Array, hasEffects: false));
            var compiled = Compile("local values = host_values()\nlog text(length(values))\n"
                + "log text(values[1])\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "provider array result");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:2", "LOG:5" }), "provider array trace");
        });

        await check("Array foreach observes cooperative cancellation", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("for value in [1, 2, 3] {\nwait 1ms\nlog text(value)\n}\n", registry);
            using var cts = new CancellationTokenSource();
            var host = new RecordingHost { CancelDuringWait = true, CancelSource = cts };
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled && run.ErrorCode == "MM2-E-CANCELLED",
                "foreach cancellation status");
            Assert(host.WaitCount == 0 && host.Trace.Count == 0,
                "cancelled foreach performed no later effect");
        });

        await check("Array aggregate element budget is enforced on provider result", async () =>
        {
            var leafItems = Enumerable.Range(0, 4096).Select(i => MacroValue.From((double)i)).ToArray();
            var leaf = MacroValue.FromArray(leafItems);
            var oversized = MacroValue.FromArray(Enumerable.Repeat(leaf, 17).ToArray());
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("array.host", "1", "oversized", "host_big_array",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(oversized),
                resultKind: MacroValueKind.Array, hasEffects: false));
            var compiled = Compile("local values = host_big_array()\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded &&
                run.ErrorCode == "MM2-E-COLLECTION-BUDGET", "aggregate element budget");
            Assert(host.Trace.Count == 0, "aggregate budget blocked later effect");
        });

        await check("Transient array string bytes obey live memory ceiling", async () =>
        {
            var large = MacroValue.From(new string('x', 1_000_000));
            var oversized = MacroValue.FromArray(Enumerable.Repeat(large, 9).ToArray());
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("array.host", "1", "large-text", "host_large_text_array",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(oversized),
                resultKind: MacroValueKind.Array, hasEffects: false));
            var compiled = Compile("log host_large_text_array()\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded &&
                run.ErrorCode == "MM2-E-MEMORY-BUDGET", "aggregate string byte budget");
            Assert(host.Trace.Count == 0, "oversized transient array not logged");
        });

        await check("Public array value snapshots caller collection and redacts collection failure", () =>
        {
            var source = new List<MacroValue> { MacroValue.From(1.0), MacroValue.From(2.0) };
            var value = MacroValue.FromArray(source);
            source[0] = MacroValue.From(9.0);
            Assert(value.AsArray()[0].AsNumber() == 1, "public array did not snapshot source list");
            try
            {
                MacroValue.FromArray(new ThrowingArrayValueList());
                throw new InvalidOperationException("hostile array collection accepted");
            }
            catch (ArgumentException error)
            {
                Assert(!error.Message.Contains("secret", StringComparison.Ordinal),
                    "caller collection exception leaked");
            }
            return Task.CompletedTask;
        });

        await check("Array fractional index and malformed brackets are rejected", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("local values = [1]\nlog text(values[0.5])\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-INDEX-TYPE",
                "fractional index runtime fault");
            Assert(host.Trace.Count == 0, "fractional index produced log");

            var malformed = new MacroCompiler().Compile("local values = [1, 2\nlog \"bad\"\n",
                new CommandRegistry());
            Assert(!malformed.Success &&
                malformed.Diagnostics.Any(d => d.Code == "MM2-E-LEX-BRACKET"),
                "unclosed bracket diagnostic");
        });
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static async Task Trace(string source, params string[] expected)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host);
        Assert(run.Status == MacroRunStatus.Completed, "run: " + run.ErrorCode);
        Assert(host.Trace.SequenceEqual(expected),
            "trace: " + string.Join("; ", host.Trace));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class ThrowingArrayValueList : IReadOnlyList<MacroValue>
{
    public int Count => 1;
    public MacroValue this[int index] => throw new ArgumentException("secret-array-indexer");
    public IEnumerator<MacroValue> GetEnumerator() => throw new InvalidOperationException("secret-enumerator");
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
