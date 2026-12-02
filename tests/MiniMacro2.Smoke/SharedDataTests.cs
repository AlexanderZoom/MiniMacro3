using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class SharedDataTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("shared data persists across independent runs in one scoped store", async () =>
        {
            var store = new SharedDataStore("profile-A");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var first = await new MacroRuntime().RunAsync(
                Compile("shared_set \"counter\", 7\n", registry), registry, host);
            Assert(first.Status == MacroRunStatus.Completed, "shared first run");
            var second = await new MacroRuntime().RunAsync(
                Compile("log text(shared_get(\"counter\"))\n", registry), registry, host);
            Assert(second.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:7" }), "shared second run");
        });

        await check("shared values remain immutable across local indexed replacement", async () =>
        {
            var store = new SharedDataStore("profile-immutable");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                shared_set "data", {"rows": [1, 2]}
                local copy = shared_get("data")
                copy["rows"][0] = 9
                log text(copy["rows"][0])
                log text(shared_get("data")["rows"][0])
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "shared immutable run");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:9", "LOG:1" }),
                "shared immutable trace");
        });

        await check("shared has and remove have explicit missing-key semantics", async () =>
        {
            var store = new SharedDataStore("profile-remove");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                log text(shared_exists("x"))
                shared_set "x", true
                log text(shared_exists("x"))
                log text(shared_has("x"))
                shared_remove "x"
                shared_remove "x"
                log text(shared_exists("x"))
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "shared remove run");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:false", "LOG:true", "LOG:true", "LOG:false"
            }), "shared exists/remove trace");
        });

        await check("shared_get default and shared_clear follow exact TZ semantics", async () =>
        {
            var store = new SharedDataStore("profile-default-clear");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                log text(shared_get("missing", false))
                shared_set "a", 1
                shared_set "b", 2
                shared_clear
                log text(shared_exists("a"))
                log text(shared_get("missing", 42))
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "shared default/clear status");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:false", "LOG:false", "LOG:42" }),
                "shared default/clear trace");
            Assert(store.Count == 0 && store.RetainedBytes == 0,
                "shared clear did not reset store");
        });

        await check("shared numeric counter add is atomic across concurrent runs", async () =>
        {
            var store = new SharedDataStore("profile-counter");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var compiled = Compile("local value = shared_add(\"counter\", 1)\n", registry);
            var tasks = Enumerable.Range(0, 100).Select(_ =>
                new MacroRuntime().RunAsync(compiled, registry, new RecordingHost()));
            var results = await Task.WhenAll(tasks);
            Assert(results.All(x => x.Status == MacroRunStatus.Completed),
                "shared atomic add run status");
            Assert(store.TryGet("counter", out var value) && value!.AsNumber() == 100,
                "shared atomic add final value");
        });

        await check("shared compare-exchange is atomic and structural", async () =>
        {
            var store = new SharedDataStore("profile-cas");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                shared_set "state", {"n": [1, 2]}
                log text(shared_compare_exchange("state", {"n": [1, 2]}, {"n": [3]}))
                log text(shared_compare_exchange("state", {"n": [1, 2]}, {"n": [4]}))
                log text(shared_get("state", {})["n"][0])
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "shared compare-exchange status");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:false", "LOG:3" }),
                "shared compare-exchange trace");
        });

        await check("missing shared_get is catchable with stable provider code", async () =>
        {
            var store = new SharedDataStore("profile-missing");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                try {
                    local value = shared_get("missing")
                    log "bad"
                } catch (code, message) {
                    log code
                }
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:MM2-E-PROVIDER-SHARED-KEY" }),
                "shared missing catch");
        });

        await check("provider safe faults retain provider identity and invocation span", async () =>
        {
            var store = new SharedDataStore("profile-span", maxEntries: 1,
                maxRetainedBytes: 4096);
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("shared_set \"a\", 1\nshared_set \"b\", 2\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-PROVIDER-SHARED-BUDGET", "shared provider fault");
            Assert(run.ProviderId == "org.minimacro2.shared" && run.CommandId == "set",
                "shared provider identity");
            Assert(run.Span != null && run.Span.Line == 2 && run.Span.Column == 1,
                "shared provider call-site span");
        });

        await check("scoped stores are isolated and bind catalog identity", () =>
        {
            var first = new SharedDataStore("profile-one");
            var second = new SharedDataStore("profile-two");
            Assert(first.TrySet("x", MacroValue.From(1.0)), "first set");
            Assert(second.TrySet("x", MacroValue.From(2.0)), "second set");
            Assert(first.TryGet("x", out var a) && a!.AsNumber() == 1, "first isolation");
            Assert(second.TryGet("x", out var b) && b!.AsNumber() == 2, "second isolation");
            var one = SharedDataProvider.CreateDescriptors(first)[0];
            var two = SharedDataProvider.CreateDescriptors(second)[0];
            Assert(one.ProviderId == two.ProviderId && one.ProviderVersion != two.ProviderVersion,
                "scope did not bind provider version");
            return Task.CompletedTask;
        });

        await check("shared store is thread-safe across concurrent writers", async () =>
        {
            var store = new SharedDataStore("profile-concurrent", maxEntries: 128,
                maxRetainedBytes: 1024 * 1024);
            var tasks = Enumerable.Range(0, 100).Select(i => Task.Run(() =>
            {
                Assert(store.TrySet("k" + i, MacroValue.From((double)i)),
                    "concurrent shared set " + i);
            }));
            await Task.WhenAll(tasks);
            Assert(store.Count == 100, "shared concurrent count");
            for (int i = 0; i < 100; i++)
                Assert(store.TryGet("k" + i, out var value) && value!.AsNumber() == i,
                    "shared concurrent value " + i);
        });

        await check("shared retained-memory limit fails before later effects", async () =>
        {
            var store = new SharedDataStore("profile-byte-limit", maxEntries: 8,
                maxRetainedBytes: 64);
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(
                Compile("shared_set \"x\", \"" + new string('a', 80)
                    + "\"\nlog \"bad\"\n", registry), registry, host);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-PROVIDER-SHARED-BUDGET",
                "shared retained budget");
            Assert(host.Trace.Count == 0, "shared retained budget later effect");
        });

        await check("shared exact API rejects invalid arity and statically known types", () =>
        {
            var store = new SharedDataStore("profile-static-errors");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            foreach (string source in new[] {
                "log text(shared_get())\n",
                "log text(shared_get(\"x\", 1, 2))\n",
                "log text(shared_exists(1))\n",
                "shared_clear 1\n",
                "log text(shared_add(\"x\", \"bad\"))\n",
                "log text(shared_compare_exchange(\"x\", 1))\n"
            })
            {
                var result = new MacroCompiler().Compile(source, registry);
                Assert(!result.Success && result.Program == null,
                    "invalid shared call compiled: " + source);
                Assert(result.Diagnostics.Any(d =>
                    d.Code == "MM2-E-ARGCOUNT" || d.Code == "MM2-E-ARGTYPE"),
                    "invalid shared call diagnostic");
            }
            return Task.CompletedTask;
        });

        await check("shared per-value budget rejects oversized public value", () =>
        {
            var store = new SharedDataStore("profile-value-budget",
                maxRetainedBytes: SharedDataStore.MaximumRetainedBytes);
            bool stored = store.TrySet("x",
                MacroValue.From(new string('v', SharedDataStore.MaximumValueBytes + 1)));
            Assert(!stored && store.Count == 0, "oversized shared value stored");
            return Task.CompletedTask;
        });

        await check("shared public store rejects unit and oversized keys", () =>
        {
            var store = new SharedDataStore("profile-public");
            try
            {
                store.TrySet("x", MacroValue.Unit);
                throw new InvalidOperationException("unit stored in shared data");
            }
            catch (ArgumentException) { }
            try
            {
                store.TrySet(new string('k', SharedDataStore.MaximumKeyChars + 1),
                    MacroValue.From(1.0));
                throw new InvalidOperationException("oversized key accepted");
            }
            catch (ArgumentOutOfRangeException) { }
            return Task.CompletedTask;
        });

        await check("shared_set validates dynamic key type through safe provider fault", async () =>
        {
            var store = new SharedDataStore("profile-types");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            var compiled = Compile("""
                try {
                    shared_set 1, "value"
                    log "bad"
                } catch (code, message) {
                    log code
                }
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:MM2-E-PROVIDER-SHARED-DATA" }),
                "shared_set type validation");
        });

        await check("provider safe fault public contract rejects spoofed codes and unsafe messages", () =>
        {
            foreach (var invalidCode in new[] { "MM2-E-CANCELLED", "MM2-E-PROVIDER-", "bad" })
            {
                try
                {
                    _ = new ProviderCommandException(invalidCode, "safe");
                    throw new InvalidOperationException("invalid provider code accepted");
                }
                catch (ArgumentException) { }
            }
            try
            {
                _ = new ProviderCommandException("MM2-E-PROVIDER-TEST", " ");
                throw new InvalidOperationException("blank provider message accepted");
            }
            catch (ArgumentException) { }
            return Task.CompletedTask;
        });

        await check("shared provider observes pre-cancellation without mutation", async () =>
        {
            var store = new SharedDataStore("profile-cancel");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var run = await new MacroRuntime().RunAsync(
                Compile("shared_set \"x\", 1\n", registry), registry, new RecordingHost(),
                cancellationToken: stop.Token);
            Assert(run.Status == MacroRunStatus.Cancelled && !store.Contains("x"),
                "cancelled shared mutation");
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
