using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;

/// <summary>Host callback quiescence must cover direct legacy consumers, not only macro leases.</summary>
internal static class MacroExtCallbackDrainTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(4);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(5);
        Require(condition(), "timed out waiting for host transition");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt maintenance drains a direct asynchronous wait callback", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (_, _) => { entered.TrySetResult(true); return release.Task; };
            var running = host.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var updateTask = MacroExtProviderUpdate.BeginAsync(registry, host);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            Require(!updateTask.IsCompleted, "unleased provider callback must block unload");
            release.TrySetResult(true);
            await running.WaitAsync(TimeSpan.FromSeconds(4));
            using (var update = await updateTask.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(host.AdmissionSnapshot.IsInMaintenance, "exclusive window entered");
            Require(!host.AdmissionSnapshot.IsInMaintenance, "admission resumed");
        });

        await check("MacroExt cancellation of callback drain restores both admission gates", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (_, _) => { entered.TrySetResult(true); return release.Task; };
            var running = host.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            using var cancel = new CancellationTokenSource();
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host, cancel.Token);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            cancel.Cancel();
            try
            {
                using var invalid = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled maintenance granted unload");
            }
            catch (OperationCanceledException) { }
            Require(!host.AdmissionSnapshot.IsInMaintenance &&
                !registry.ActivitySnapshot().MaintenanceActive, "cancelled gates reopened");
            release.TrySetResult(true);
            await running.WaitAsync(TimeSpan.FromSeconds(4));
            using var retry = await MacroExtProviderUpdate.BeginAsync(registry, host);
            Require(retry.Snapshot().Revision == registry.Snapshot().Revision, "retry succeeds");
        });

        await check("MacroExt direct query and output callbacks reject provider maintenance", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            int invoked = 0;
            host.OnTestOut += _ => invoked++;
            host.OnReadOcr += _ => { invoked++; return "text"; };
            host.OnRuleState += _ => { invoked++; return true; };
            host.OnWindowActive += _ => { invoked++; return true; };
            host.OnGetPixel += (_, _) => { invoked++; return "#000000"; };
            host.OnScreenRuleExecute += (_, _) => invoked++;
            host.OnScreenRuleResult += (_, _, _) => { invoked++; return "ok"; };
            host.OnCheckKeyboardKey += _ => { invoked++; return false; };
            host.OnCheckMouseKey += _ => { invoked++; return false; };
            host.OnWaitAsync += (_, _) => { invoked++; return Task.CompletedTask; };
            using (var update = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                async Task Reject(Func<Task> action)
                {
                    try { await action(); throw new Exception("callback entered during unload"); }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("callbacks are closed")) { }
                }
                await Reject(() => host.LogAsync("x", CancellationToken.None));
                await Reject(async () => { await host.ReadOcrAsync("x", CancellationToken.None); });
                await Reject(async () => { await host.RuleStateAsync("x", CancellationToken.None); });
                await Reject(async () => { await host.WindowActiveAsync("x", CancellationToken.None); });
                await Reject(async () => { await host.PixelAsync(1, 2, CancellationToken.None); });
                await Reject(() => host.ExecuteRuleAsync("r", "c", CancellationToken.None));
                await Reject(async () => { await host.RuleResultAsync("r", "b", "c", CancellationToken.None); });
                await Reject(() => { host.CheckKeyboardKey("Ctrl"); return Task.CompletedTask; });
                await Reject(() => { host.CheckMouseKey("left"); return Task.CompletedTask; });
                await Reject(() => host.WaitAsync(TimeSpan.Zero, CancellationToken.None));
                Require(invoked == 0, "no callbacks invoked during maintenance");
            }
            await host.LogAsync("resumed", CancellationToken.None);
            Require(invoked == 1, "callbacks resume after update");
        });

        await check("MacroExt failed direct callback releases maintenance drain lease", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            host.OnReadOcr += _ => throw new InvalidOperationException("provider fault");
            try
            {
                await host.ReadOcrAsync("x", CancellationToken.None);
                throw new Exception("provider fault swallowed");
            }
            catch (InvalidOperationException ex) when (ex.Message == "provider fault") { }
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "failed callback not retained");
        });

        await check("MacroExt null asynchronous callback task releases its lease", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            host.OnWaitAsync += (_, _) => null!;
            try
            {
                await host.WaitAsync(TimeSpan.Zero, CancellationToken.None);
                throw new Exception("null callback task accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("OnWaitAsync task")) { }
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "callback lease cleaned up");
        });

        await check("MacroExt synchronous callback blocks unload until it returns", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            host.OnTestOut += _ => { entered.Set(); Require(release.Wait(TimeSpan.FromSeconds(4)), "released"); };
            var callback = Task.Run(() => host.LogAsync("slow", CancellationToken.None));
            Require(entered.Wait(TimeSpan.FromSeconds(4)), "callback entered");
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            Require(!pending.IsCompleted, "direct sync callback not drained");
            release.Set();
            await callback.WaitAsync(TimeSpan.FromSeconds(4));
            using var update = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "update starts after callback");
        });

        await check("MacroExt update waits for every concurrent direct callback", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            host.OnWaitAsync += (_, _) => Interlocked.Increment(ref calls) == 1
                ? first.Task : second.Task;
            var one = host.WaitAsync(TimeSpan.Zero, CancellationToken.None);
            var two = host.WaitAsync(TimeSpan.Zero, CancellationToken.None);
            Require(calls == 2, "both callbacks started");
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            first.TrySetResult(true);
            await one.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!pending.IsCompleted, "second callback still owns a drain lease");
            second.TrySetResult(true);
            await two.WaitAsync(TimeSpan.FromSeconds(4));
            using var update = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "both callbacks drained");
        });

        await check("MacroExt direct callback rejection does not invoke a removed provider", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            int oldCalls = 0, newCalls = 0;
            Func<string, string> old = _ => { oldCalls++; return "old"; };
            Func<string, string> replacement = _ => { newCalls++; return "new"; };
            host.OnReadOcr += old;
            using (var update = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                host.OnReadOcr -= old;
                host.OnReadOcr += replacement;
                try
                {
                    await host.ReadOcrAsync("region", CancellationToken.None);
                    throw new Exception("provider called while being replaced");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("callbacks are closed")) { }
            }
            Require(await host.ReadOcrAsync("region", CancellationToken.None) == "new"
                && oldCalls == 0 && newCalls == 1, "only replacement handler invoked");
        });

        await check("MacroExt maintenance drains an unleased direct input callback", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            host.OnTypeText += _ => { entered.Set(); Require(release.Wait(TimeSpan.FromSeconds(4)), "input released"); };
            var typing = Task.Run(() => host.TypeAsync("text", CancellationToken.None));
            Require(entered.Wait(TimeSpan.FromSeconds(4)), "direct input started");
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            Require(!pending.IsCompleted, "direct input must drain before unload");
            release.Set();
            await typing.WaitAsync(TimeSpan.FromSeconds(4));
            using var update = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance && !host.HasPotentiallyHeldInput,
                "completed input callback leaves safe update window");
        });

        await check("MacroExt cancelled maintenance wait does not interrupt physical input", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            host.OnMouseMove += (_, _) => { entered.Set(); Require(release.Wait(TimeSpan.FromSeconds(4)), "move released"); };
            var moving = Task.Run(() => host.MoveAsync(10, 20, CancellationToken.None));
            Require(entered.Wait(TimeSpan.FromSeconds(4)), "move started");
            using var cancel = new CancellationTokenSource();
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host, cancel.Token);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            cancel.Cancel();
            try
            {
                using var forbidden = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled maintenance granted access");
            }
            catch (OperationCanceledException) { }
            Require(!host.AdmissionSnapshot.IsInMaintenance &&
                !registry.ActivitySnapshot().MaintenanceActive, "cancelled update restored gates");
            release.Set();
            await moving.WaitAsync(TimeSpan.FromSeconds(4));
            using var retry = await MacroExtProviderUpdate.BeginAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "safe retry after direct move");
        });

        await check("MacroExt cancellation inside wait releases callback lease", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            host.OnWaitAsync += (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token);
            using var cancel = new CancellationTokenSource();
            var pending = host.WaitAsync(TimeSpan.FromSeconds(1), cancel.Token);
            cancel.Cancel();
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("wait cancellation swallowed");
            }
            catch (OperationCanceledException) { }
            using var update = await MacroExtProviderUpdate.BeginAndCancelAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsInMaintenance, "cancelled callback drained");
        });
    }
}
