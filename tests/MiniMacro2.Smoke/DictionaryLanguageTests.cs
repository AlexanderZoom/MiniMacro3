using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class DictionaryLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Dictionary literal supports multiline read and string keys", async () =>
        {
            await Trace("local button = {\n\"x\": 100,\n\"name\": \"Start\"\n}\n"
                + "log text(button[\"x\"])\nlog button[\"name\"]\n",
                "LOG:100", "LOG:Start");
        });

        await check("Dictionary indexed assignment is immutable and can add a key", async () =>
        {
            await Trace("local original = {\"x\": 1}\nlocal snapshot = original\n"
                + "original[\"x\"] = 2\noriginal[\"y\"] = 3\n"
                + "log text(original[\"x\"])\nlog text(original[\"y\"])\n"
                + "log text(snapshot[\"x\"])\nlog text(dict_has(snapshot, \"y\"))\n",
                "LOG:2", "LOG:3", "LOG:1", "LOG:false");
        });

        await check("Nested dictionary and array assignment rebuilds target path", async () =>
        {
            await Trace("local data = {\"rows\": [{\"x\": 1}, {\"x\": 2}]}\n"
                + "local before = data\ndata[\"rows\"][1][\"x\"] = 9\n"
                + "log text(data[\"rows\"][1][\"x\"])\n"
                + "log text(before[\"rows\"][1][\"x\"])\n",
                "LOG:9", "LOG:2");
        });

        await check("Dictionary procedure passing and return do not mutate caller", async () =>
        {
            await Trace("local original = {\"x\": 1}\nlocal changed = Change(original)\n"
                + "log text(original[\"x\"])\nlog text(changed[\"x\"])\n"
                + "proc Change(values) {\nvalues[\"x\"] = 7\nreturn values\n}\n",
                "LOG:1", "LOG:7");
        });

        await check("Dictionary builtins use deterministic ordinal key order", async () =>
        {
            await Trace("local d = {\"z\": 1, \"a\": 2}\n"
                + "log text(length(d))\nlog text(dict_has(d, \"a\"))\n"
                + "log text(dict_get(d, \"missing\", 42))\n"
                + "local changed = dict_set(d, \"m\", 3)\n"
                + "local removed = dict_remove(changed, \"z\")\n"
                + "local keys = dict_keys(removed)\nlocal values = dict_values(removed)\n"
                + "log keys[0]\nlog keys[1]\nlog text(values[0])\nlog text(values[1])\n"
                + "log text(length(dict_clear(removed)))\nlog text(length(d))\n",
                "LOG:2", "LOG:true", "LOG:42", "LOG:a", "LOG:m",
                "LOG:2", "LOG:3", "LOG:0", "LOG:2");
        });

        await check("Dictionary direct missing key faults but dict_get supplies fallback", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("local d = {}\nlog d[\"missing\"]\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-KEY",
                "missing key fault");
            Assert(host.Trace.Count == 0, "missing key produced effects");
            await Trace("local d = {}\nlog dict_get(d, \"missing\", \"fallback\")\n",
                "LOG:fallback");
        });

        await check("Dictionary duplicate literal and wrong index type are rejected", () =>
        {
            var duplicate = new MacroCompiler().Compile(
                "local d = {\"x\": 1, \"x\": 2}\n", new CommandRegistry());
            Assert(!duplicate.Success &&
                duplicate.Diagnostics.Any(d => d.Code == "MM2-E-DICT-DUPLICATE"),
                "duplicate key diagnostic");

            var wrongIndex = new MacroCompiler().Compile(
                "local d = {\"x\": 1}\nlog text(d[0])\n", new CommandRegistry());
            Assert(!wrongIndex.Success &&
                wrongIndex.Diagnostics.Any(d => d.Code == "MM2-E-INDEX-TYPE"),
                "dictionary index type diagnostic");

            var wrongBuiltin = new MacroCompiler().Compile(
                "local a = [1]\nlog text(dict_has(a, \"x\"))\n", new CommandRegistry());
            Assert(!wrongBuiltin.Success &&
                wrongBuiltin.Diagnostics.Any(d => d.Code == "MM2-E-BUILTIN-TYPE"),
                "dictionary builtin type diagnostic");
            return Task.CompletedTask;
        });

        await check("Dictionary equality is structural and key-order independent", async () =>
        {
            await Trace("log text({\"a\": 1, \"b\": [2]} == {\"b\": [2], \"a\": 1})\n"
                + "log text({\"a\": 1} != {\"a\": 2})\n",
                "LOG:true", "LOG:true");
        });

        await check("Public dictionary API snapshots source and provider result", async () =>
        {
            var source = new Dictionary<string, MacroValue>(StringComparer.Ordinal)
            {
                ["x"] = MacroValue.From(4.0),
                ["y"] = MacroValue.From(5.0)
            };
            var value = MacroValue.FromDictionary(source);
            source["x"] = MacroValue.From(99.0);
            Assert(value.AsDictionary()["x"].AsNumber() == 4, "dictionary snapshot alias");

            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("dict.host", "1", "values", "host_dictionary",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(value),
                resultKind: MacroValueKind.Dictionary, hasEffects: false));
            var compiled = Compile("local d = host_dictionary()\nlog text(d[\"y\"])\n"
                + "log text(length(d))\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "provider dictionary result");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:5", "LOG:2" }), "provider dictionary trace");
        });

        await check("Public dictionary API redacts hostile collection failure", () =>
        {
            try
            {
                MacroValue.FromDictionary(new ThrowingDictionaryValueMap());
                throw new InvalidOperationException("hostile dictionary accepted");
            }
            catch (ArgumentException error)
            {
                Assert(!error.Message.Contains("secret", StringComparison.Ordinal),
                    "dictionary collection exception leaked");
            }
            return Task.CompletedTask;
        });

        await check("Dictionary aggregate element budget rejects provider result", async () =>
        {
            var leafSource = new Dictionary<string, MacroValue>(StringComparer.Ordinal);
            for (int i = 0; i < 4096; i++)
                leafSource.Add("k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    MacroValue.From((double)i));
            var leaf = MacroValue.FromDictionary(leafSource);
            var rootSource = new Dictionary<string, MacroValue>(StringComparer.Ordinal);
            for (int i = 0; i < 17; i++)
                rootSource.Add("group" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), leaf);
            var oversized = MacroValue.FromDictionary(rootSource);

            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("dict.host", "1", "big", "host_big_dictionary",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(oversized),
                resultKind: MacroValueKind.Dictionary, hasEffects: false));
            var compiled = Compile("local d = host_big_dictionary()\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded &&
                run.ErrorCode == "MM2-E-COLLECTION-BUDGET", "dictionary aggregate budget");
            Assert(host.Trace.Count == 0, "oversized dictionary produced effects");
        });

        await check("Dictionary construction observes cooperative cancellation", async () =>
        {
            using var cts = new CancellationTokenSource();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("dict.cancel", "1", "cancel", "cancel_value",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.From(1.0));
                }, resultKind: MacroValueKind.Number, hasEffects: false));
            var compiled = Compile("local d = {\"first\": cancel_value(), \"second\": 2}\n"
                + "log text(length(d))\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled && run.ErrorCode == "MM2-E-CANCELLED",
                "dictionary cancellation status");
            Assert(host.Trace.Count == 0, "dictionary cancellation allowed later effects");
        });

        await check("Public mixed collection formatting is depth bounded", () =>
        {
            MacroValue value = MacroValue.From(1.0);
            for (int i = 0; i < 96; i++)
            {
                value = i % 2 == 0
                    ? MacroValue.FromArray(new[] { value })
                    : MacroValue.FromDictionary(new Dictionary<string, MacroValue>(
                        StringComparer.Ordinal)
                    {
                        ["x"] = value
                    });
            }
            string formatted = value.ToString();
            Assert(formatted.Contains("...", StringComparison.Ordinal),
                "mixed collection formatting did not stop at depth limit");
            Assert(formatted.Length < 2048, "mixed collection formatting grew beyond bounded depth");
            return Task.CompletedTask;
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

internal sealed class ThrowingDictionaryValueMap : IReadOnlyDictionary<string, MacroValue>
{
    public int Count => 1;
    public IEnumerable<string> Keys => new[] { "x" };
    public IEnumerable<MacroValue> Values => new[] { MacroValue.From(1.0) };
    public MacroValue this[string key] => throw new InvalidOperationException("secret-indexer");
    public bool ContainsKey(string key) => true;
    public bool TryGetValue(string key, out MacroValue value)
    {
        value = MacroValue.From(1.0);
        return true;
    }
    public IEnumerator<KeyValuePair<string, MacroValue>> GetEnumerator()
        => throw new InvalidOperationException("secret-dictionary-enumerator");
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
