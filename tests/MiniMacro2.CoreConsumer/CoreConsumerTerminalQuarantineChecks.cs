using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent Core-only proof of terminal quarantine and recovery API.</summary>
internal static class CoreConsumerTerminalQuarantineChecks
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log 'core-only'\n", registry);
        Require(compiled.Success && compiled.Program != null, "compile without Automation");
        var original = registry.Snapshot().Revision;
        var faulty = await new MacroRuntime().RunAsync(compiled.Program!, registry, new FailingCleanupHost());
        Require(faulty.ErrorCode == "MM2-E-CLEANUP" && registry.ActivitySnapshot().UnsafeCleanup,
            "independent consumer reproduces unsafe host cleanup");
        try
        {
            await registry.ShutdownAndCancelAsync();
            throw new InvalidOperationException("unsafe unload was certified");
        }
        catch (HostRecoveryRequiredException) { }
        Require(registry.ActivitySnapshot().IsShutdown, "quarantine still closes admission permanently");
        try
        {
            registry.AcknowledgeCleanupRecovery();
            throw new InvalidOperationException("normal recovery reopened terminal registry");
        }
        catch (RegistryShutdownException) { }
        registry.AcknowledgeTerminalCleanupRecovery();
        await registry.ShutdownAsync();
        Require(!registry.ActivitySnapshot().UnsafeCleanup && registry.Snapshot().Revision == original,
            "recovery only clears latch, not catalog revision");
        var late = await new MacroRuntime().RunAsync(compiled.Program!, registry, new ConsumerHost(new List<string>()));
        Require(late.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN", "no callback after terminal recovery");
        Console.WriteLine("CoreConsumer terminal quarantine PASS");
    }

    private sealed class FailingCleanupHost : IExecutionHost, IExecutionCleanup
    {
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
            => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken cancellationToken)
            => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken cancellationToken)
            => throw new InvalidOperationException("internal physical cleanup error");
    }
}
