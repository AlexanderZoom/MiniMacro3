using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public API regression without MiniMacro2.Automation or internal test hooks.</summary>
internal static class CoreConsumerProviderMutationEpochChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        registry.Register(Export("live"));
        var revision = registry.Snapshot().Revision;
        using var exports = new DelayedExports(Export("stale", "2"));
        Task oldUpdate = Task.Run(() => registry.ReplaceProvider("consumer", exports));
        try
        {
            await exports.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            // A maintenance interval may update native callbacks without a
            // catalog revision change. The older enumerator must still fail.
            using (await registry.BeginMaintenanceAsync()) { }
        }
        finally { exports.Release(); }
        bool denied = false;
        try { await oldUpdate.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("superseded"))
        { denied = true; }
        Check(denied, "Late callback cannot publish after a completed maintenance interval");
        Check(registry.Snapshot().Revision == revision && registry.Snapshot().TryGet("live", out _)
            && !registry.Snapshot().TryGet("stale", out _), "Rejected callback preserves catalog");

        registry.ReplaceProvider("consumer", new[] { Export("fresh", "2") });
        var compilation = new MacroCompiler().Compile("fresh\n", registry);
        Check(compilation.Success && compilation.Program != null,
            "Host can register new plugin exports after maintenance");
        var events = new List<string>();
        var run = await new MacroRuntime().RunAsync(compilation.Program!, registry, new ConsumerHost(events));
        Check(run.Status == MacroRunStatus.Completed, "Fresh version runs from Core-only consumer");
    }

    private static CommandDescriptor Export(string name, string version = "1")
        => new CommandDescriptor("consumer", version, name, name, CommandKind.Action,
            0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));

    private static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    private sealed class DelayedExports : IEnumerable<CommandDescriptor>, IDisposable
    {
        private readonly CommandDescriptor _export;
        private readonly ManualResetEventSlim _continue = new ManualResetEventSlim();
        internal TaskCompletionSource<bool> Entered { get; } =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DelayedExports(CommandDescriptor export) { _export = export; }
        public IEnumerator<CommandDescriptor> GetEnumerator() => Enumerate().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private IEnumerable<CommandDescriptor> Enumerate()
        {
            Entered.TrySetResult(true);
            if (!_continue.Wait(TimeSpan.FromSeconds(4)))
                throw new TimeoutException("Host test did not release plugin iterator");
            yield return _export;
        }
        internal void Release() => _continue.Set();
        public void Dispose() => _continue.Dispose();
    }
}
