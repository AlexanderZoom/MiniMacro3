using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class HostCapabilityBoundaryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Capability disappearing after preflight denies action", async () =>
        {
            var registry = Registry(out var invoked);
            var host = new ChangingHost(2);
            var result = await Execute(registry, host);
            Assert(result.Status == MacroRunStatus.CapabilityMissing && result.ErrorCode == "MM2-E-CAPABILITY", "capability denied");
            Assert(result.ProviderId == "mock" && result.CommandId == "sensitive", "provider identity");
            Assert(!invoked(), "no callback after capability loss");
        });
        await check("Capability getter throwing after preflight is controlled", async () =>
        {
            var registry = Registry(out var invoked);
            var host = new ChangingHost(2, throwOnSecond: true);
            var result = await Execute(registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-CAPABILITY", "controlled failure");
            Assert(result.ProviderId == "mock" && result.CommandId == "sensitive", "provider identity");
            Assert(result.Span != null && !result.ErrorMessage.Contains("secret"), "safe diagnostic and span");
            Assert(!invoked(), "no callback after getter fault");
        });
        await check("Cancellation during capability getter takes precedence", async () =>
        {
            using var source = new CancellationTokenSource();
            var registry = Registry(out var invoked);
            var host = new ChangingHost(2, throwOnSecond: true, cancel: source);
            var result = await Execute(registry, host, source.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel wins");
            Assert(!invoked(), "no callback after cancellation");
        });
        await check("Stable capability allows action after both checks", async () =>
        {
            var registry = Registry(out var invoked);
            var host = new ChangingHost(0);
            var result = await Execute(registry, host);
            Assert(result.Status == MacroRunStatus.Completed && invoked(), "action invoked");
        });
    }

    private static CommandRegistry Registry(out Func<bool> invoked)
    {
        bool wasInvoked = false;
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("mock", "1", "sensitive", "sensitive", CommandKind.Action,
            0, 0, "sensitive-cap", (a, t) =>
            {
                wasInvoked = true;
                return Task.FromResult(MacroValue.Unit);
            }));
        invoked = () => wasInvoked;
        return registry;
    }

    private static async Task<MacroRunResult> Execute(CommandRegistry registry, IExecutionHost host,
        CancellationToken token = default)
    {
        var compiled = new MacroCompiler().Compile("sensitive\n", registry);
        Assert(compiled.Success, "compile");
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host, cancellationToken: token);
    }

    private sealed class ChangingHost : IExecutionHost
    {
        private readonly int _changeOn;
        private readonly bool _throwOnSecond;
        private readonly CancellationTokenSource? _cancel;
        private int _reads;
        internal ChangingHost(int changeOn, bool throwOnSecond = false, CancellationTokenSource? cancel = null)
        {
            _changeOn = changeOn;
            _throwOnSecond = throwOnSecond;
            _cancel = cancel;
        }
        public IReadOnlyCollection<string> Capabilities
        {
            get
            {
                _reads++;
                if (_reads == _changeOn)
                {
                    _cancel?.Cancel();
                    if (_throwOnSecond) throw new InvalidOperationException("secret capability data");
                    return Array.Empty<string>();
                }
                return new[] { "sensitive-cap" };
            }
        }
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
    }

    private static void Assert(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
