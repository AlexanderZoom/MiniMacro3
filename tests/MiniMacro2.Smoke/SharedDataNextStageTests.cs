using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class SharedDataNextStageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("shared snapshot is atomic and returns only requested existing keys", async () =>
        {
            var store = new SharedDataStore("snapshot-basic");
            Assert(store.TrySet("a", MacroValue.From(1.0)), "set a");
            Assert(store.TrySet("b", MacroValue.From(2.0)), "set b");
            MacroValue snapshot = store.Snapshot(new[] { "b", "missing", "a" });
            var map = snapshot.AsDictionary();
            Assert(map["revision"].Kind == MacroValueKind.String, "revision token");
            var values = map["values"].AsDictionary();
            Assert(values.Count == 2 && values["a"].AsNumber() == 1 &&
                values["b"].AsNumber() == 2 && !values.ContainsKey("missing"), "snapshot values");

            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var compiled = Compile("""
                local s = shared_snapshot(["a", "b", "missing"])
                log text(s["values"]["a"])
                log text(s["values"]["b"])
                """, registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:1", "LOG:2" }), "script snapshot");
        });

        await check("shared revision wait closes snapshot-to-wait race without polling", async () =>
        {
            var store = new SharedDataStore("wait-race");
            var initial = store.Snapshot(new[] { "x" }).AsDictionary()["revision"].AsString();
            Assert(store.TrySet("x", MacroValue.From(1.0)), "mutation");
            bool changed = await store.WaitForChangeAsync(initial, TimeSpan.FromSeconds(1),
                CancellationToken.None);
            Assert(changed, "change between snapshot and wait was lost");

            string current = store.Snapshot(new[] { "x" }).AsDictionary()["revision"].AsString();
            bool timedOut = await store.WaitForChangeAsync(current, TimeSpan.FromMilliseconds(1),
                CancellationToken.None);
            Assert(!timedOut, "unchanged revision did not time out");
        });

        await check("shared semantic no-ops do not advance revision", async () =>
        {
            var store = new SharedDataStore("no-op");
            Assert(store.TrySet("x", MacroValue.From(1.0)), "initial set");
            string revision = store.Snapshot(new[] { "x" }).AsDictionary()["revision"].AsString();
            Assert(store.TrySet("x", MacroValue.From(1.0)), "equal set");
            Assert(!store.Remove("missing"), "missing remove");
            bool changed = await store.WaitForChangeAsync(revision, TimeSpan.FromMilliseconds(1),
                CancellationToken.None);
            Assert(!changed, "semantic no-op advanced revision");
            store.Clear();
            string emptyRevision = store.Snapshot(Array.Empty<string>())
                .AsDictionary()["revision"].AsString();
            store.Clear();
            Assert(!await store.WaitForChangeAsync(emptyRevision, TimeSpan.FromMilliseconds(1),
                CancellationToken.None), "empty clear advanced revision");
        });

        await check("shared add compare-exchange remove and clear all notify revisions", async () =>
        {
            var store = new SharedDataStore("mutation-notify");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);

            string beforeAdd = store.Snapshot(new[] { "counter" })
                .AsDictionary()["revision"].AsString();
            var add = await new MacroRuntime().RunAsync(
                Compile("log text(shared_add(\"counter\", 1))\n", registry),
                registry, new RecordingHost());
            Assert(add.Status == MacroRunStatus.Completed &&
                await store.WaitForChangeAsync(beforeAdd, TimeSpan.Zero, CancellationToken.None),
                "shared_add did not notify");

            string beforeCas = store.Snapshot(new[] { "counter" })
                .AsDictionary()["revision"].AsString();
            var casHost = new RecordingHost();
            var cas = await new MacroRuntime().RunAsync(
                Compile("log text(shared_compare_exchange(\"counter\", 1, 2))\n", registry),
                registry, casHost);
            Assert(cas.Status == MacroRunStatus.Completed &&
                casHost.Trace.SequenceEqual(new[] { "LOG:true" }) &&
                await store.WaitForChangeAsync(beforeCas, TimeSpan.Zero, CancellationToken.None),
                "shared_compare_exchange did not notify");

            string beforeRemove = store.Snapshot(new[] { "counter" })
                .AsDictionary()["revision"].AsString();
            Assert(store.Remove("counter") &&
                await store.WaitForChangeAsync(beforeRemove, TimeSpan.Zero,
                    CancellationToken.None), "remove did not notify");

            Assert(store.TrySet("a", MacroValue.From(1.0)), "set before clear");
            string beforeClear = store.Snapshot(new[] { "a" })
                .AsDictionary()["revision"].AsString();
            store.Clear();
            Assert(await store.WaitForChangeAsync(beforeClear, TimeSpan.Zero,
                CancellationToken.None), "clear did not notify");
        });

        await check("shared blocked wait is cancellation aware and does not become timeout", async () =>
        {
            var store = new SharedDataStore("wait-cancel");
            string revision = store.Snapshot(Array.Empty<string>())
                .AsDictionary()["revision"].AsString();
            using var cancel = new CancellationTokenSource();
            Task<bool> wait = store.WaitForChangeAsync(revision, TimeSpan.FromMinutes(1), cancel.Token);
            cancel.Cancel();
            try
            {
                await wait;
                throw new InvalidOperationException("cancelled wait completed normally");
            }
            catch (OperationCanceledException) { }
        });

        await check("shared revision tokens are bound to the exact store instance", async () =>
        {
            var first = new SharedDataStore("same-scope");
            var second = new SharedDataStore("same-scope");
            string token = first.Snapshot(Array.Empty<string>())
                .AsDictionary()["revision"].AsString();
            try
            {
                await second.WaitForChangeAsync(token, TimeSpan.Zero, CancellationToken.None);
                throw new InvalidOperationException("foreign revision token accepted");
            }
            catch (ArgumentException) { }
        });

        await check("shared snapshot remains well-formed under concurrent writers", async () =>
        {
            var store = new SharedDataStore("snapshot-concurrent", maxEntries: 256,
                maxRetainedBytes: 1024 * 1024);
            var writers = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 200; i++)
                    Assert(store.TrySet("k" + worker, MacroValue.From((double)i)),
                        "concurrent set");
            })).ToArray();
            for (int i = 0; i < 500; i++)
            {
                MacroValue snapshot = store.Snapshot(
                    Enumerable.Range(0, 8).Select(x => "k" + x).ToArray());
                var map = snapshot.AsDictionary();
                Assert(map["revision"].Kind == MacroValueKind.String &&
                    map["values"].Kind == MacroValueKind.Dictionary, "snapshot shape");
                foreach (var value in map["values"].AsDictionary().Values)
                    Assert(value.Kind == MacroValueKind.Number, "snapshot partial value");
            }
            await Task.WhenAll(writers);
        });

        await check("shared provider wait is cancelled by macro stop", async () =>
        {
            var store = new SharedDataStore("script-wait-cancel");
            string revision = store.Snapshot(Array.Empty<string>())
                .AsDictionary()["revision"].AsString();
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var compiled = Compile("local changed = shared_wait_change(\"" + revision +
                "\", 1min)\n", registry);
            using var stop = new CancellationTokenSource();
            Task<MacroRunResult> running = new MacroRuntime().RunAsync(
                compiled, registry, new RecordingHost(), cancellationToken: stop.Token);
            stop.Cancel();
            var result = await running;
            Assert(result.Status == MacroRunStatus.Cancelled, "script wait cancellation");
        });

        await check("shared next-stage metadata is rich and executable", () =>
        {
            var descriptors = SharedDataProvider.CreateDescriptors(new SharedDataStore("meta-next"));
            foreach (string name in new[] { "shared_snapshot", "shared_wait_change" })
            {
                var descriptor = descriptors.Single(x => x.SourceName == name);
                Assert(descriptor.EditorMetadata != null &&
                    descriptor.EditorMetadata.Arguments.Length != 0 &&
                    descriptor.EditorMetadata.Returns.Length != 0 &&
                    descriptor.EditorMetadata.Errors.Length != 0, "rich metadata " + name);
            }
            return Task.CompletedTask;
        });
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success && result.Program != null,
            "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
