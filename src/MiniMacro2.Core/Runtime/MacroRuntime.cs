using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;

namespace MiniMacro2.Core.Runtime
{
    public sealed class MacroRuntime
    {
        /// <summary>Run with named, downward-only limits and entry selection. The legacy
        /// RunAsync overload is retained for source and binary compatibility.
        /// Options must not be changed concurrently with this method call.
        /// </summary>
        public Task<MacroRunResult> RunWithOptionsAsync(CompiledProgram program,
            CommandRegistry registry, IExecutionHost host, MacroExecutionOptions options,
            CancellationToken cancellationToken = default)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            return RunCoreAsync(program, registry, host, entryName: options.EntryName,
                cancellationToken: cancellationToken, stepLimit: options.StepLimit,
                randomSeed: options.RandomSeed, maxDuration: options.MaxDuration,
                maxStringBytes: options.MaxStringBytes,
                maxLogEventsPerMinute: options.MaxLogEventsPerMinute,
                entryArguments: options.EntryArguments, maxHostOperations: options.MaxHostOperations,
                maxRequestedWait: options.MaxRequestedWait, captureTrace: options.CaptureTrace,
                maxLiveBindings: options.MaxLiveBindings, maxLiveStringBytes: options.MaxLiveStringBytes,
                waitForCapacity: options.WaitForCapacity, maxAdmissionWait: options.MaxAdmissionWait,
                waitForHostCapacity: options.WaitForHostCapacity, maxHostAdmissionWait: options.MaxHostAdmissionWait);
        }

        public Task<MacroRunResult> RunAsync(CompiledProgram program, CommandRegistry registry,
            IExecutionHost host, string? entryName = null, CancellationToken cancellationToken = default,
            int stepLimit = 1000000, int randomSeed = 1,
            TimeSpan? maxDuration = null, int maxStringBytes = 1_048_576,
            int maxLogEventsPerMinute = 1000,
            IReadOnlyList<MacroValue>? entryArguments = null,
            int maxHostOperations = ExecutionResourceBudget.DefaultHostOperations,
            TimeSpan? maxRequestedWait = null, bool captureTrace = false,
            int maxLiveBindings = ExecutionResourceBudget.DefaultLiveBindings,
            int maxLiveStringBytes = ExecutionResourceBudget.DefaultLiveStringBytes)
        {
            return RunCoreAsync(program, registry, host, entryName, cancellationToken,
                stepLimit, randomSeed, maxDuration, maxStringBytes, maxLogEventsPerMinute,
                entryArguments, maxHostOperations, maxRequestedWait, captureTrace,
                maxLiveBindings, maxLiveStringBytes, false, null, false, null);
        }

        private async Task<MacroRunResult> RunCoreAsync(CompiledProgram program, CommandRegistry registry,
            IExecutionHost host, string? entryName = null, CancellationToken cancellationToken = default,
            int stepLimit = 1000000, int randomSeed = 1,
            TimeSpan? maxDuration = null, int maxStringBytes = 1_048_576,
            int maxLogEventsPerMinute = 1000,
            IReadOnlyList<MacroValue>? entryArguments = null,
            int maxHostOperations = ExecutionResourceBudget.DefaultHostOperations,
            TimeSpan? maxRequestedWait = null, bool captureTrace = false,
            int maxLiveBindings = ExecutionResourceBudget.DefaultLiveBindings,
            int maxLiveStringBytes = ExecutionResourceBudget.DefaultLiveStringBytes,
            bool waitForCapacity = false, TimeSpan? maxAdmissionWait = null,
            bool waitForHostCapacity = false, TimeSpan? maxHostAdmissionWait = null)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (stepLimit <= 0 || stepLimit > 1_000_000)
                throw new ArgumentOutOfRangeException(nameof(stepLimit));
            TimeSpan durationLimit = maxDuration ?? TimeSpan.FromMinutes(10);
            if (durationLimit <= TimeSpan.Zero || durationLimit > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException(nameof(maxDuration));
            if (maxStringBytes <= 0 || maxStringBytes > ExecutionResourceBudget.DefaultStringBytes)
                throw new ArgumentOutOfRangeException(nameof(maxStringBytes));
            if (maxLogEventsPerMinute <= 0 || maxLogEventsPerMinute > ExecutionResourceBudget.DefaultLogEventsPerMinute)
                throw new ArgumentOutOfRangeException(nameof(maxLogEventsPerMinute));
            if (maxHostOperations <= 0 || maxHostOperations > ExecutionResourceBudget.DefaultHostOperations)
                throw new ArgumentOutOfRangeException(nameof(maxHostOperations));
            TimeSpan waitLimit = maxRequestedWait ?? ExecutionResourceBudget.DefaultRequestedWait;
            if (waitLimit <= TimeSpan.Zero || waitLimit > ExecutionResourceBudget.DefaultRequestedWait)
                throw new ArgumentOutOfRangeException(nameof(maxRequestedWait));
            if (maxLiveBindings <= 0 || maxLiveBindings > ExecutionResourceBudget.DefaultLiveBindings)
                throw new ArgumentOutOfRangeException(nameof(maxLiveBindings));
            if (maxLiveStringBytes <= 0 || maxLiveStringBytes > ExecutionResourceBudget.DefaultLiveStringBytes)
                throw new ArgumentOutOfRangeException(nameof(maxLiveStringBytes));
            if (maxAdmissionWait.HasValue && !waitForCapacity)
                throw new ArgumentException("Admission wait limit requires WaitForCapacity", nameof(maxAdmissionWait));
            if (maxAdmissionWait.HasValue &&
                (maxAdmissionWait.Value <= TimeSpan.Zero || maxAdmissionWait.Value > TimeSpan.FromMinutes(10)))
                throw new ArgumentOutOfRangeException(nameof(maxAdmissionWait));
            if (maxHostAdmissionWait.HasValue && !waitForHostCapacity)
                throw new ArgumentException("Host admission wait limit requires WaitForHostCapacity",
                    nameof(maxHostAdmissionWait));
            if (maxHostAdmissionWait.HasValue &&
                (maxHostAdmissionWait.Value <= TimeSpan.Zero ||
                    maxHostAdmissionWait.Value > TimeSpan.FromMinutes(10)))
                throw new ArgumentOutOfRangeException(nameof(maxHostAdmissionWait));
            Guid runId = Guid.NewGuid();
            var telemetry = new ExecutionTelemetry(captureTrace);
            telemetry.Record("RunStart");
            if (cancellationToken.IsCancellationRequested)
                return Finish(Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled"),
                    telemetry, runId);
            // Public entry arguments can be supplied by an arbitrary IReadOnlyList.
            // Never trust its enumerator: Count may advertise one element while
            // enumeration yields unbounded values or throws after side effects.
            if (!EntryArgumentSnapshot.TryCapture(entryArguments, out var frozenArguments))
                return Finish(cancellationToken.IsCancellationRequested
                    ? Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled")
                    : Result(MacroRunStatus.Faulted, "MM2-E-ENTRY-ARGS", "Invalid entry argument list"),
                    telemetry, runId);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(durationLimit);
                var options = new RuntimeRunOptions(stepLimit, randomSeed, maxStringBytes,
                    maxLogEventsPerMinute, maxHostOperations, waitLimit, frozenArguments,
                    maxLiveBindings, maxLiveStringBytes, waitForCapacity, maxAdmissionWait,
                    waitForHostCapacity, maxHostAdmissionWait);
                var result = await RunWithDeadlineAsync(program, registry, host, entryName,
                    cancellationToken, deadline.Token, options, telemetry).ConfigureAwait(false);
                return Finish(result, telemetry, runId);
            }
        }

        private static async Task<MacroRunResult> RunWithDeadlineAsync(CompiledProgram program,
            CommandRegistry registry, IExecutionHost host, string? entryName, CancellationToken userToken,
            CancellationToken effectiveToken, RuntimeRunOptions options, ExecutionTelemetry telemetry)
        {
            RegistrySessionLease lease;
            CancellationTokenSource? admissionTimeout = null;
            try
            {
                if (options.WaitForCapacity)
                {
                    telemetry.Record("AdmissionRequested");
                    if (options.MaxAdmissionWait.HasValue)
                    {
                        admissionTimeout = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
                        admissionTimeout.CancelAfter(options.MaxAdmissionWait.Value);
                    }
                    lease = await registry.AcquireExecutionWhenAvailableAsync(program.Catalog,
                        admissionTimeout?.Token ?? effectiveToken).ConfigureAwait(false);
                }
                else lease = registry.AcquireExecution(program.Catalog);
                if (options.WaitForCapacity) telemetry.Record("AdmissionGranted");
            }
            catch (OperationCanceledException) when (admissionTimeout != null &&
                admissionTimeout.IsCancellationRequested && !effectiveToken.IsCancellationRequested)
            {
                telemetry.Record("AdmissionTimedOut");
                return Result(MacroRunStatus.Faulted, "MM2-E-ADMISSION-TIMEOUT",
                    "Registry admission wait limit exceeded; execution did not start");
            }
            catch (OperationCanceledException) when (effectiveToken.IsCancellationRequested)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled");
            }
            catch (AdmissionWaitCapacityExceededException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Faulted, "MM2-E-SESSION-QUEUE-LIMIT",
                        "Too many executions are waiting for admission");
            }
            catch (RegistryShutdownException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Faulted, "MM2-E-REGISTRY-SHUTDOWN",
                        "Provider registry is shut down; execution did not start");
            }
            catch (CatalogMaintenanceException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Faulted, "MM2-E-CATALOG-MAINTENANCE",
                        "Provider catalog is being updated; execution did not start");
            }
            catch (HostRecoveryRequiredException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Faulted, "MM2-E-HOST-RECOVERY",
                        "Host cleanup recovery required; execution did not start");
            }
            catch (SessionCapacityExceededException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.Faulted, "MM2-E-SESSION-LIMIT",
                        "Concurrent execution limit reached; execution did not start");
            }
            catch (InvalidOperationException)
            {
                return Interruption(userToken, effectiveToken)
                    ?? Result(MacroRunStatus.CatalogMismatch, "MM2-E-CATALOG", "Command catalog changed; recompile");
            }
            finally { admissionTimeout?.Dispose(); }
            using (lease)
            using (var cancellation = new RunCancellation(userToken, effectiveToken,
                lease.CancellationToken, () => lease.MaintenanceCancellationRequested))
            {
                var earlyInterruption = cancellation.Interruption();
                if (earlyInterruption != null) return earlyInterruption;
                var invalidEntry = ValidateEntry(program, entryName, options.EntryArguments);
                if (invalidEntry != null) return invalidEntry;
                var invalidValue = ValidateEntryBudget(options.EntryArguments, options.MaxStringBytes);
                if (invalidValue != null) return invalidValue;
                // The host lease is acquired before capability inspection and is
                // held through all effects and cleanup. Async host waiting is
                // opt-in and cannot bypass the registry's own admission gate.
                var acquisition = await HostSessionLeaseBoundary.AcquireAsync(host, registry, lease,
                    cancellation, options.WaitForHostCapacity, options.MaxHostAdmissionWait,
                    telemetry).ConfigureAwait(false);
                if (acquisition.Error != null) return acquisition.Error;
                IDisposable? hostLease = acquisition.Lease;
                MacroRunResult runResult;
                try
                {
                    runResult = await RunLeasedAsync(program, host, entryName, cancellation,
                        options, telemetry).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    registry.ReportUnsafeCleanup(lease);
                    runResult = cancellation.Interruption() ?? Result(MacroRunStatus.Faulted,
                        "MM2-E-RUNTIME", "Unhandled runtime boundary error");
                }
                if (runResult.ErrorCode == "MM2-E-CLEANUP")
                    registry.ReportUnsafeCleanup(lease);
                try { hostLease?.Dispose(); }
                catch (Exception)
                {
                    registry.ReportUnsafeCleanup(lease);
                    // A failed lease release can leave host resources locked. Never
                    // present a successful run when the host lifetime is uncertain.
                    return Result(MacroRunStatus.Faulted, "MM2-E-HOST-LEASE",
                        "Host execution lease release failed");
                }
                return runResult;
            }
        }

        private static async Task<MacroRunResult> RunLeasedAsync(CompiledProgram program,
            IExecutionHost host, string? entryName, RunCancellation cancellation,
            RuntimeRunOptions options, ExecutionTelemetry telemetry)
        {
            MacroRunResult? denial;
            try { denial = CheckCapabilities(program, host, entryName, cancellation); }
            catch (Exception)
            {
                return cancellation.Interruption() ?? Result(MacroRunStatus.Faulted,
                    "MM2-E-PREFLIGHT", "Host capability preflight failed");
            }
            var interruption = cancellation.Interruption();
            if (interruption != null) return interruption;
            if (denial != null) return denial;
            var clock = new ExecutionClock(host);
            var budget = new ExecutionResourceBudget(options.MaxStringBytes,
                options.MaxLogEventsPerMinute, clock, options.MaxHostOperations,
                options.MaxRequestedWait, options.MaxLiveBindings, options.MaxLiveStringBytes);
            var session = new ExecutionSession(program, host, options.RandomSeed, options.StepLimit,
                cancellation.Token, budget, clock, telemetry);
            telemetry.Record("EntryStart");
            var outcome = await ExecuteAsync(session, entryName, options.EntryArguments,
                cancellation).ConfigureAwait(false);
            var cleaned = await CleanupAsync(host, outcome, cancellation).ConfigureAwait(false);
            telemetry.SetUsage(session.Steps, budget.HostOperations, budget.RequestedWait,
                budget.PeakLiveBindings, budget.PeakLiveStringBytes, budget.CompletedHostOperations,
                budget.ActionAttempts, budget.FunctionAttempts, budget.WaitAttempts, budget.LogAttempts);
            return cleaned;
        }

        private static MacroRunResult? Interruption(CancellationToken userToken, CancellationToken effectiveToken)
        {
            if (userToken.IsCancellationRequested)
                return Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled");
            if (effectiveToken.IsCancellationRequested)
                return Result(MacroRunStatus.BudgetExceeded, "MM2-E-TIME-BUDGET", "Execution time limit exceeded");
            return null;
        }

        private static MacroRunResult? ValidateEntry(CompiledProgram program, string? entryName,
            IReadOnlyList<MacroValue> arguments)
        {
            if (entryName == null)
                return arguments.Count == 0 ? null : Result(MacroRunStatus.Faulted,
                    "MM2-E-ENTRY-ARGS", "An entry name is required when passing arguments");
            var entry = program.FindEntry(entryName);
            if (entry == null) return Result(MacroRunStatus.Faulted, "MM2-E-ENTRY", "Unknown entry macro");
            int required = entry.Parameters.Count(p => p.DefaultValue == null);
            if (arguments.Count < required || arguments.Count > entry.Parameters.Count)
                return Result(MacroRunStatus.Faulted, "MM2-E-ENTRY-ARGS", "Entry argument count is invalid");
            if (arguments.Any(value => value == null || value.Kind == MacroValueKind.Unit))
                return Result(MacroRunStatus.Faulted, "MM2-E-ENTRY-ARGTYPE", "Entry arguments must contain values");
            return null;
        }

        private static MacroRunResult? ValidateEntryBudget(IReadOnlyList<MacroValue> arguments, int maxStringBytes)
        {
            foreach (var value in arguments)
                if (value.Kind == MacroValueKind.String
                    && Encoding.UTF8.GetByteCount(value.AsString()) > maxStringBytes)
                    return Result(MacroRunStatus.BudgetExceeded, "MM2-E-STRING-BUDGET",
                        "Entry string exceeds the execution size limit");
            return null;
        }

        private static MacroRunResult? CheckCapabilities(CompiledProgram program, IExecutionHost host,
            string? entryName, RunCancellation cancellation)
        {
            // Preflight must not enumerate a host-owned capability collection once
            // per requirement. Capture one bounded view before the first effect;
            // actual invocations re-snapshot to detect late capability removal.
            HashSet<string>? available = null;
            foreach (var use in program.HostCommandsFor(entryName))
            {
                var interrupted = cancellation.Interruption();
                if (interrupted != null) return interrupted;
                if (use.Descriptor.Capabilities.Count != 0 && available == null)
                {
                    try { available = HostCapabilitySnapshot.Capture(host, cancellation.Token); }
                    catch (Exception)
                    {
                        return cancellation.Interruption()
                            ?? new MacroRunResult(MacroRunStatus.Faulted, MacroValue.Unit,
                                "MM2-E-PREFLIGHT", "Host capability preflight failed", use.Span,
                                providerId: use.Descriptor.ProviderId, commandId: use.Descriptor.CommandId);
                    }
                }
                foreach (string capability in use.Descriptor.Capabilities)
                {
                    var stopped = cancellation.Interruption();
                    if (stopped != null) return stopped;
                    if (!available!.Contains(capability))
                        return new MacroRunResult(MacroRunStatus.CapabilityMissing, MacroValue.Unit,
                            "MM2-E-CAPABILITY", "Missing capability: " + capability, use.Span,
                            providerId: use.Descriptor.ProviderId, commandId: use.Descriptor.CommandId);
                }
                if (use.Descriptor.RequiresCleanup && !(host is IExecutionCleanup))
                    return new MacroRunResult(MacroRunStatus.CapabilityMissing, MacroValue.Unit,
                        "MM2-E-CLEANUP-REQUIRED", "Host must provide resource cleanup", use.Span,
                        providerId: use.Descriptor.ProviderId, commandId: use.Descriptor.CommandId);
                if (use.Descriptor.RequiredHostInterface != null &&
                    !use.Descriptor.RequiredHostInterface.IsInstanceOfType(host))
                    return new MacroRunResult(MacroRunStatus.CapabilityMissing, MacroValue.Unit,
                        "MM2-E-HOST-CONTRACT", "Runtime host lacks required command interface", use.Span,
                        providerId: use.Descriptor.ProviderId, commandId: use.Descriptor.CommandId);
            }
            return null;
        }

        private static async Task<MacroRunResult> ExecuteAsync(ExecutionSession session, string? entryName,
            IReadOnlyList<MacroValue> entryArguments, RunCancellation cancellation)
        {
            try
            {
                MacroValue value;
                if (entryName == null)
                {
                    using var rootScope = new Scope(session.Budget);
                    var flow = await session.Executor.ExecuteBlockAsync(session.Program.Ast.Script,
                        rootScope).ConfigureAwait(false);
                    value = flow.Value;
                }
                else
                {
                    var entry = session.Program.FindEntry(entryName)!;
                    value = await session.ExecuteEntryAsync(entry, entryArguments).ConfigureAwait(false);
                }
                session.Token.ThrowIfCancellationRequested();
                return new MacroRunResult(MacroRunStatus.Completed, value, "", "", null);
            }
            catch (RunExitSignal)
            {
                return cancellation.Interruption()
                    ?? Result(MacroRunStatus.Completed, "", "");
            }
            catch (OperationCanceledException) when (cancellation.IsCancelled)
            {
                return Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled");
            }
            catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
            {
                return Result(MacroRunStatus.BudgetExceeded, "MM2-E-TIME-BUDGET", "Execution time limit exceeded");
            }
            catch (MacroFault) when (cancellation.IsCancelled)
            {
                return Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled");
            }
            catch (MacroFault) when (session.Token.IsCancellationRequested)
            {
                return Result(MacroRunStatus.BudgetExceeded, "MM2-E-TIME-BUDGET", "Execution time limit exceeded");
            }
            catch (MacroFault fault)
            {
                if (entryName != null) fault = fault.WithFrame(entryName);
                var status = fault.Code == "MM2-E-BUDGET" || fault.Code == "MM2-E-MEMORY-BUDGET"
                    || fault.Code == "MM2-E-STRING-BUDGET" || fault.Code == "MM2-E-COLLECTION-BUDGET"
                    || fault.Code == "MM2-E-REGEX-BUDGET" || fault.Code == "MM2-E-REGEX-TIMEOUT"
                    || fault.Code == "MM2-E-PROVIDER-SHARED-BUDGET"
                    || fault.Code == "MM2-E-PROVIDER-STORAGE-BUDGET"
                    || fault.Code == "MM2-E-PROVIDER-COORD-BUDGET"
                    || fault.Code == "MM2-E-LOG-BUDGET" || fault.Code == "MM2-E-HOST-BUDGET"
                    || fault.Code == "MM2-E-WAIT-BUDGET" ? MacroRunStatus.BudgetExceeded
                    : fault.Code == "MM2-E-CAPABILITY" || fault.Code == "MM2-E-HOST-CONTRACT"
                        ? MacroRunStatus.CapabilityMissing : MacroRunStatus.Faulted;
                return new MacroRunResult(status, MacroValue.Unit, fault.Code, fault.Message,
                    fault.Span, fault.CallStack, fault.ProviderId, fault.CommandId);
            }
            catch (Exception) when (cancellation.IsCancelled)
            {
                return Result(MacroRunStatus.Cancelled, "MM2-E-CANCELLED", "Execution cancelled");
            }
            catch (Exception) when (session.Token.IsCancellationRequested)
            {
                return Result(MacroRunStatus.BudgetExceeded, "MM2-E-TIME-BUDGET", "Execution time limit exceeded");
            }
            catch (Exception ex)
            {
                return Result(MacroRunStatus.Faulted, "MM2-E-RUNTIME", "Unhandled runtime error (" + ex.GetType().Name + ")");
            }
        }

        private static async Task<MacroRunResult> CleanupAsync(IExecutionHost host, MacroRunResult outcome,
            RunCancellation cancellation)
        {
            // Cleanup must be attempted even after cancellation. Never pass the cancelled
            // execution token to release operations for held keys or buttons.
            if (host is IExecutionCleanup cleanup)
            {
                try { await cleanup.CleanupAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception)
                {
                    // Failed cleanup can leave physical input held: surface that safety failure.
                    return Result(MacroRunStatus.Faulted, "MM2-E-CLEANUP", "Host resource cleanup failed");
                }
            }
            // A successful script is not a successful run if cancellation or the deadline
            // arrived while the host was releasing resources.
            return cancellation.Interruption() ?? outcome;
        }

        private static MacroRunResult Finish(MacroRunResult result, ExecutionTelemetry telemetry, Guid runId)
        {
            telemetry.Record(result.Status == MacroRunStatus.Completed ? "RunCompleted" : "RunStopped");
            return result.WithTelemetry(runId, telemetry);
        }

        private static MacroRunResult Result(MacroRunStatus status, string code, string message)
            => new MacroRunResult(status, MacroValue.Unit, code, message, null);
    }
}
