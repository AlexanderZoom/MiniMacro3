using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public Core-only EXE integration: isolation, cancellation, budgets and fault identity.</summary>
internal static class CoreConsumerExecutionMatrixChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var calls = new List<string>();
        registry.Register(new CommandDescriptor("consumer.execution", "1", "emit", "consumer_action",
            CommandKind.Action, 1, 1, "", (values, token) =>
            {
                token.ThrowIfCancellationRequested();
                calls.Add(values[0].AsString());
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: new[] { MacroValueKind.String }));
        var program = Compile("log 'before'\nrun Nested()\nlog 'after'\n" +
            "proc Nested() { consumer_action 'core-only' }\n", registry);
        var host = new ConsumerExecutionHost();
        var run = await new MacroRuntime().RunAsync(program, registry, host, captureTrace: true);
        Require(run.Status == MacroRunStatus.Completed && run.RunId != Guid.Empty &&
            host.Messages.SequenceEqual(new[] { "before", "after" }) &&
            calls.SequenceEqual(new[] { "core-only" }) &&
            run.Usage.HostOperations == 3, "nested Core-only action ordering and telemetry");
        Require(run.Trace.Any(x => x.Kind == "ActionAttempt" && x.ProviderId == "consumer.execution"),
            "public trace identifies provider without payloads");

        var limitedHost = new ConsumerExecutionHost();
        var capped = await new MacroRuntime().RunAsync(program, registry, limitedHost,
            maxHostOperations: 1);
        Require(capped.Status == MacroRunStatus.BudgetExceeded &&
            capped.ErrorCode == "MM2-E-HOST-BUDGET" &&
            limitedHost.Messages.SequenceEqual(new[] { "before" }) && calls.Count == 1,
            "independent host quota rejects before plugin effects");

        var preCancelledHost = new ConsumerExecutionHost();
        using (var source = new CancellationTokenSource())
        {
            source.Cancel();
            var cancelled = await new MacroRuntime().RunAsync(program, registry,
                preCancelledHost, cancellationToken: source.Token);
            Require(cancelled.Status == MacroRunStatus.Cancelled &&
                cancelled.RunId != Guid.Empty && preCancelledHost.Messages.Count == 0 && calls.Count == 1,
                "pre-cancellation prevents all externally visible effects");
        }

        var concurrentProgram = Compile("local x = 0\nrepeat 3 { x = x + 1 }\nlog text(x)\n", registry);
        var firstHost = new ConsumerExecutionHost();
        var secondHost = new ConsumerExecutionHost();
        var runtime = new MacroRuntime();
        var completed = await Task.WhenAll(runtime.RunAsync(concurrentProgram, registry, firstHost),
            runtime.RunAsync(concurrentProgram, registry, secondHost));
        Require(completed.All(x => x.Status == MacroRunStatus.Completed) &&
            completed[0].RunId != completed[1].RunId &&
            firstHost.Messages.SequenceEqual(new[] { "3" }) &&
            secondHost.Messages.SequenceEqual(new[] { "3" }), "independent concurrent Core sessions");

        var faultyRegistry = new CommandRegistry();
        faultyRegistry.Register(new CommandDescriptor("consumer.execution.fault", "1", "fail", "consumer_fail",
            CommandKind.Action, 0, 0, "", (args, token) =>
                throw new InvalidOperationException("SECRET_PROVIDER_MESSAGE")));
        var faultyHost = new ConsumerExecutionHost();
        var fault = await runtime.RunAsync(Compile("run Child()\nlog 'bad'\n" +
            "proc Child() { consumer_fail }\n", faultyRegistry), faultyRegistry, faultyHost,
            captureTrace: true);
        Require(fault.Status == MacroRunStatus.Faulted && fault.ErrorCode == "MM2-E-HOST" &&
            fault.ProviderId == "consumer.execution.fault" && fault.CommandId == "fail" &&
            fault.CallStack.Count > 0 && fault.Span != null &&
            !fault.ErrorMessage.Contains("SECRET_PROVIDER_MESSAGE") &&
            faultyHost.Messages.Count == 0 && fault.Trace.All(x => !x.Kind.Contains("SECRET_PROVIDER_MESSAGE")),
            "provider failure preserves safe diagnostic metadata without effects");
        Console.WriteLine("CoreConsumer EXE execution, cancellation, quotas, concurrency and diagnostic safety PASS");
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null,
            "compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static void Require(bool condition, string explanation)
    {
        if (!condition) throw new InvalidOperationException(explanation);
    }

    private sealed class ConsumerExecutionHost : IExecutionHost
    {
        internal List<string> Messages { get; } = new();
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public Task LogAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(text);
            return Task.CompletedTask;
        }
    }
}
