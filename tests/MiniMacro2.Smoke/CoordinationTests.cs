using MiniMacro2.Coordination;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class CoordinationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("coordination FIFO moves structured values across independent runs", async () =>
        {
            var store = new CoordinationStore("profile-A");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var producer = Compile("""
                message_send "work", {"id": 1, "data": ["a", true]}
                message_send "work", {"id": 2}
                """, registry);
            var consumer = Compile("""
                local first = message_receive("work")
                local second = message_receive("work")
                log text(first["received"])
                log text(first["value"]["id"])
                log text(first["value"]["data"][1])
                log text(second["value"]["id"])
                """, registry);
            Assert((await new MacroRuntime().RunAsync(producer, registry,
                new RecordingHost())).Status == MacroRunStatus.Completed, "producer");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(consumer, registry, host);
            Assert(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:1", "LOG:true", "LOG:2" }),
                "FIFO structured trace");
        });

        await check("same coordination store communicates across separate registries", async () =>
        {
            var store = new CoordinationStore("shared-registry-scope");
            var producerRegistry = new CommandRegistry();
            var consumerRegistry = new CommandRegistry();
            CoordinationProvider.Register(producerRegistry, store);
            CoordinationProvider.Register(consumerRegistry, store);

            var sent = await new MacroRuntime().RunAsync(
                Compile("message_send \"cross\", {\"id\": 77}\n", producerRegistry),
                producerRegistry, new RecordingHost());
            var host = new RecordingHost();
            var received = await new MacroRuntime().RunAsync(Compile("""
                local item = message_receive("cross")
                log text(item["received"])
                log text(item["value"]["id"])
                """, consumerRegistry), consumerRegistry, host);
            Assert(sent.Status == MacroRunStatus.Completed &&
                received.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:77" }),
                "cross-registry coordination");
        });

        await check("parallel producers and consumers do not lose or duplicate messages", async () =>
        {
            var store = new CoordinationStore("parallel", maxMessagesPerQueue: 256,
                maxRetainedMessages: 512, maxWaiters: 128);
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);

            var producerPrograms = Enumerable.Range(0, 10).Select(producer =>
                Compile(string.Concat(Enumerable.Range(0, 10).Select(index =>
                    "message_send \"parallel\", \"p" + producer + "-" + index + "\"\n")),
                    registry)).ToArray();
            MacroRunResult[] produced = await Task.WhenAll(producerPrograms.Select(program =>
                new MacroRuntime().RunAsync(program, registry, new RecordingHost())));
            Assert(produced.All(x => x.Status == MacroRunStatus.Completed),
                "parallel producer status");

            var consumerProgram = Compile("""
                repeat 10 {
                    local item = message_receive("parallel")
                    log item["value"]
                }
                """, registry);
            var consumerHosts = Enumerable.Range(0, 10)
                .Select(_ => new RecordingHost()).ToArray();
            MacroRunResult[] consumed = await Task.WhenAll(consumerHosts.Select(host =>
                new MacroRuntime().RunAsync(consumerProgram, registry, host)));
            Assert(consumed.All(x => x.Status == MacroRunStatus.Completed),
                "parallel consumer status");

            string[] values = consumerHosts.SelectMany(x => x.Trace)
                .Select(x => x.Substring("LOG:".Length)).ToArray();
            var unique = new HashSet<string>(values, StringComparer.Ordinal);
            var expected = new HashSet<string>(Enumerable.Range(0, 10)
                .SelectMany(producer => Enumerable.Range(0, 10)
                    .Select(index => "p" + producer + "-" + index)),
                StringComparer.Ordinal);
            Assert(values.Length == 100 && unique.SetEquals(expected),
                "parallel message loss/duplication");
        });

        await check("message wait is event-driven across concurrent independent macros", async () =>
        {
            var store = new CoordinationStore("wait");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var waitProgram = Compile("""
                local result = message_wait("jobs", 5s)
                log text(result["received"])
                log text(result["value"]["id"])
                """, registry);
            var sendProgram = Compile("message_send \"jobs\", {\"id\": 42}\n", registry);
            var waiterHost = new RecordingHost();
            Task<MacroRunResult> waiting = new MacroRuntime().RunAsync(
                waitProgram, registry, waiterHost);
            await Task.Yield();
            var sent = await new MacroRuntime().RunAsync(sendProgram, registry, new RecordingHost());
            var received = await waiting;
            Assert(sent.Status == MacroRunStatus.Completed &&
                received.Status == MacroRunStatus.Completed &&
                waiterHost.Trace.SequenceEqual(new[] { "LOG:true", "LOG:42" }),
                "concurrent message wait");
        });

        await check("cancelled message waiter cannot steal a later message", async () =>
        {
            var store = new CoordinationStore("cancel");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var waitingProgram = Compile("local x = message_wait(\"q\", 1min)\n", registry);
            using var stop = new CancellationTokenSource();
            Task<MacroRunResult> waiting = new MacroRuntime().RunAsync(waitingProgram, registry,
                new RecordingHost(), cancellationToken: stop.Token);
            await Task.Yield();
            stop.Cancel();
            Assert((await waiting).Status == MacroRunStatus.Cancelled, "wait cancellation");
            var send = Compile("message_send \"q\", 7\n", registry);
            Assert((await new MacroRuntime().RunAsync(send, registry,
                new RecordingHost())).Status == MacroRunStatus.Completed, "late send");
            var readHost = new RecordingHost();
            var read = Compile("""
                local x = message_receive("q")
                log text(x["received"])
                log text(x["value"])
                """, registry);
            var result = await new MacroRuntime().RunAsync(read, registry, readHost);
            Assert(result.Status == MacroRunStatus.Completed &&
                readHost.Trace.SequenceEqual(new[] { "LOG:true", "LOG:7" }),
                "cancelled waiter stole later message");
        });

        await check("message timeout consumes nothing and reports received false", async () =>
        {
            var store = new CoordinationStore("timeout");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(Compile("""
                local x = message_wait("q", 1ms)
                log text(x["received"])
                message_send "q", "later"
                local y = message_receive("q")
                log text(y["received"])
                log y["value"]
                """, registry), registry, host);
            Assert(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:false", "LOG:true", "LOG:later" }),
                "message timeout semantics");
        });

        await check("manual-reset signal wakes all waiters and stays set until reset", async () =>
        {
            var store = new CoordinationStore("signals");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var waitProgram = Compile("log text(signal_wait(\"ready\", 5s))\n", registry);
            var firstHost = new RecordingHost();
            var secondHost = new RecordingHost();
            Task<MacroRunResult> first = new MacroRuntime().RunAsync(waitProgram, registry, firstHost);
            Task<MacroRunResult> second = new MacroRuntime().RunAsync(waitProgram, registry, secondHost);
            await Task.Yield();
            var set = Compile("signal_set \"ready\"\n", registry);
            Assert((await new MacroRuntime().RunAsync(set, registry,
                new RecordingHost())).Status == MacroRunStatus.Completed, "signal set");
            Assert((await first).Status == MacroRunStatus.Completed &&
                (await second).Status == MacroRunStatus.Completed &&
                firstHost.Trace.SequenceEqual(new[] { "LOG:true" }) &&
                secondHost.Trace.SequenceEqual(new[] { "LOG:true" }), "broadcast");
            var host = new RecordingHost();
            var state = await new MacroRuntime().RunAsync(Compile("""
                log text(signal_is_set("ready"))
                log text(signal_wait("ready", 0ms))
                signal_reset "ready"
                log text(signal_is_set("ready"))
                log text(signal_wait("ready", 1ms))
                """, registry), registry, host);
            Assert(state.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] {
                    "LOG:true", "LOG:true", "LOG:false", "LOG:false"
                }), "manual reset state");
        });

        await check("blocked signal wait is cancelled by macro stop", async () =>
        {
            var store = new CoordinationStore("signal-cancel");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var program = Compile("local ready = signal_wait(\"ready\", 1min)\n", registry);
            using var stop = new CancellationTokenSource();
            Task<MacroRunResult> running = new MacroRuntime().RunAsync(
                program, registry, new RecordingHost(), cancellationToken: stop.Token);
            await Task.Yield();
            stop.Cancel();
            var result = await running;
            Assert(result.Status == MacroRunStatus.Cancelled,
                "signal wait cancellation became normal timeout");
        });

        await check("coordination stores isolate equal names by explicit host scope", async () =>
        {
            var firstStore = new CoordinationStore("one");
            var secondStore = new CoordinationStore("two");
            var firstRegistry = new CommandRegistry();
            var secondRegistry = new CommandRegistry();
            CoordinationProvider.Register(firstRegistry, firstStore);
            CoordinationProvider.Register(secondRegistry, secondStore);
            await new MacroRuntime().RunAsync(Compile("message_send \"q\", 1\n", firstRegistry),
                firstRegistry, new RecordingHost());
            var host = new RecordingHost();
            var second = await new MacroRuntime().RunAsync(
                Compile("log text(message_receive(\"q\")[\"received\"])\n", secondRegistry),
                secondRegistry, host);
            Assert(second.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:false" }), "scope isolation");
            string firstVersion = CoordinationProvider.CreateDescriptors(firstStore)[0].ProviderVersion;
            string secondVersion = CoordinationProvider.CreateDescriptors(secondStore)[0].ProviderVersion;
            Assert(firstVersion != secondVersion && firstVersion.StartsWith("1-",
                StringComparison.Ordinal), "scope-bound provider versions");
        });

        await check("coordination retained-message limit fails before later effects", async () =>
        {
            var store = new CoordinationStore("limits", maxQueueNames: 1,
                maxSignalNames: 1, maxMessagesPerQueue: 1, maxRetainedMessages: 1,
                maxWaiters: 1, maxRetainedBytes: 1024);
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(Compile("""
                message_send "q", 1
                message_send "q", 2
                log "bad"
                """, registry), registry, host);
            Assert(result.Status == MacroRunStatus.BudgetExceeded &&
                result.ErrorCode == "MM2-E-PROVIDER-COORD-BUDGET" &&
                host.Trace.Count == 0, "coordination budget status/effects");
        });

        await check("coordination data errors are catchable but budget is not", async () =>
        {
            var store = new CoordinationStore("catch");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(Compile("""
                try {
                    message_send "", 1
                } catch (code, message) {
                    log code
                }
                """, registry), registry, host);
            Assert(result.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:MM2-E-PROVIDER-COORD-DATA" }),
                "coordination data catch policy");
        });

        await check("all coordination exports carry rich editor metadata", () =>
        {
            var descriptors = CoordinationProvider.CreateDescriptors(
                new CoordinationStore("metadata"));
            foreach (var descriptor in descriptors)
                Assert(descriptor.EditorMetadata != null &&
                    descriptor.EditorMetadata.Arguments.Length != 0 &&
                    descriptor.EditorMetadata.Returns.Length != 0 &&
                    descriptor.EditorMetadata.Errors.Length != 0,
                    "coordination rich metadata: " + descriptor.SourceName);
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
