using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>
    /// Converts failures of the host-owned wait/log services into safe, located
    /// runtime faults. These built-ins do not pass through the plugin catalog.
    /// The host owns cooperative cancellation; Core never retries an effect.
    /// </summary>
    internal sealed class HostIoBoundary
    {
        private readonly IExecutionHost _host;
        private readonly CancellationToken _token;
        private readonly ExecutionResourceBudget _budget;
        private readonly ExecutionTelemetry _telemetry;

        internal HostIoBoundary(IExecutionHost host, CancellationToken token, ExecutionResourceBudget budget,
            ExecutionTelemetry telemetry)
        {
            _host = host;
            _token = token;
            _budget = budget;
            _telemetry = telemetry;
        }

        internal async Task WaitAsync(TimeSpan duration, SourceSpan span)
        {
            _token.ThrowIfCancellationRequested();
            _budget.BeforeWait(duration, span);
            _token.ThrowIfCancellationRequested();
            try
            {
                _telemetry.Record("WaitAttempt", span);
                await _host.WaitAsync(duration, _token).ConfigureAwait(false);
                _token.ThrowIfCancellationRequested();
                _budget.CompleteHostOperation();
                _telemetry.Record("WaitCompleted", span);
            }
            catch (Exception) when (_token.IsCancellationRequested)
            {
                throw new OperationCanceledException(_token);
            }
            catch (Exception ex)
            {
                throw new MacroFault("MM2-E-HOST-WAIT", "Host wait failed", span, ex);
            }
        }

        internal async Task LogAsync(string message, SourceSpan span)
        {
            _token.ThrowIfCancellationRequested();
            _budget.BeforeLog(span);
            _token.ThrowIfCancellationRequested();
            try
            {
                _telemetry.Record("LogAttempt", span);
                await _host.LogAsync(message, _token).ConfigureAwait(false);
                _token.ThrowIfCancellationRequested();
                _budget.CompleteHostOperation();
                _telemetry.Record("LogCompleted", span);
            }
            catch (Exception) when (_token.IsCancellationRequested)
            {
                throw new OperationCanceledException(_token);
            }
            catch (Exception ex)
            {
                throw new MacroFault("MM2-E-HOST-LOG", "Host logging failed", span, ex);
            }
        }
    }
}
