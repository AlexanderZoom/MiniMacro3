using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal sealed class ExecutionSession
    {
        internal ExecutionSession(CompiledProgram program, IExecutionHost host, int seed, int stepLimit,
            CancellationToken token, ExecutionResourceBudget budget, ExecutionClock clock,
            ExecutionTelemetry telemetry)
        {
            Program = program;
            Host = host;
            Random = new Random(seed);
            StepLimit = stepLimit;
            Token = token;
            Budget = budget;
            Clock = clock;
            Evaluator = new ExpressionEvaluator(this);
            Executor = new StatementExecutor(this);
            Telemetry = telemetry;
            HostIo = new HostIoBoundary(host, token, budget, telemetry);
        }
        internal CompiledProgram Program { get; }
        internal IExecutionHost Host { get; }
        internal CancellationToken Token { get; }
        internal ExecutionResourceBudget Budget { get; }
        internal ExecutionClock Clock { get; }
        internal Random Random { get; }
        internal int StepLimit { get; }
        internal int Steps { get; private set; }
        internal int Depth { get; private set; }
        internal ExpressionEvaluator Evaluator { get; }
        internal StatementExecutor Executor { get; }
        internal HostIoBoundary HostIo { get; }
        internal ExecutionTelemetry Telemetry { get; }
        internal void Step(SourceSpan span)
        {
            Token.ThrowIfCancellationRequested();
            if (++Steps > StepLimit) throw new MacroFault("MM2-E-BUDGET", "Execution step budget exceeded", span);
        }
        internal async Task<MacroValue> CallAsync(CallExpression call, Scope caller)
        {
            Step(call.Span);
            var proc = Program.FindDeclaration(call.Name);
            if (proc != null)
            {
                if (++Depth > 64)
                {
                    Depth--;
                    throw new MacroFault("MM2-E-DEPTH", "Call depth exceeded", call.Span);
                }
                try
                {
                    var supplied = new List<MacroValue>(call.Arguments.Count);
                    foreach (var argument in call.Arguments)
                        supplied.Add(await Evaluator.EvaluateAsync(argument, caller).ConfigureAwait(false));
                    return await ExecuteNamedBodyAsync(proc, supplied).ConfigureAwait(false);
                }
                catch (MacroFault fault) { throw fault.WithFrame(proc.Name); }
                finally { Depth--; }
            }
            var values = new List<MacroValue>();
            foreach (var arg in call.Arguments)
                values.Add(await Evaluator.EvaluateAsync(arg, caller).ConfigureAwait(false));
            bool extensionBuiltin = BuiltinFunctions.IsExtensionBuiltin(call.Name);
            bool externalFunction = Program.Catalog.TryGet(call.Name, out var external)
                && external.Kind == CommandKind.Function;
            if (TimeFunctions.IsBuiltin(call.Name) && !externalFunction)
                return TimeFunctions.Invoke(call.Name, values, Clock, Host, call.Span);
            if (BuiltinFunctions.IsBuiltin(call.Name)
                && (!extensionBuiltin || !externalFunction))
                return BuiltinFunctions.Invoke(call.Name, values, Random, call.Span);
            return await InvokeCommandAsync(call.Name, CommandKind.Function, values, call.Span)
                .ConfigureAwait(false);
        }
        // Entry and language calls use the same parameter/default binding semantics.
        // Entry values arrive from the public API, so check their budgets before any effect.
        internal Task<MacroValue> ExecuteEntryAsync(NamedBlock entry, IReadOnlyList<MacroValue> supplied)
            => ExecuteNamedBodyAsync(entry, supplied);

        private async Task<MacroValue> ExecuteNamedBodyAsync(NamedBlock proc, IReadOnlyList<MacroValue> supplied)
        {
            using var scope = new Scope(Budget);
            for (int i = 0; i < proc.Parameters.Count; i++)
            {
                Token.ThrowIfCancellationRequested();
                MacroValue value = i < supplied.Count ? supplied[i]
                    : await Evaluator.EvaluateAsync(proc.Parameters[i].DefaultValue!, scope).ConfigureAwait(false);
                Budget.CheckValue(value, proc.Parameters[i].Span);
                scope.Declare(proc.Parameters[i].Name, value, proc.Parameters[i].Span);
            }
            var flow = await Executor.ExecuteBlockAsync(proc.Body, scope).ConfigureAwait(false);
            if (flow.Kind == FlowKind.Exit) throw new RunExitSignal();
            return flow.Kind == FlowKind.Return ? flow.Value : MacroValue.Unit;
        }

        internal async Task<MacroValue> InvokeCommandAsync(string name, CommandKind kind, IReadOnlyList<MacroValue> args, SourceSpan span)
        {
            Step(span);
            if (!Program.Catalog.TryGet(name, out var command) || command.Kind != kind)
                throw new MacroFault("MM2-E-UNKNOWN-COMMAND", "Unknown command: " + name, span);
            // Validate and invoke the same immutable argument snapshot. Providers must
            // not rewrite caller-owned arguments while a callback is in progress.
            var invocationArguments = Array.AsReadOnly(args.ToArray());
            try { CommandContract.ValidateArguments(command, invocationArguments, span); }
            catch (MacroFault fault) { throw fault.WithProvider(command.ProviderId, command.CommandId); }
            Token.ThrowIfCancellationRequested();
            // Validate the host-owned collection once per invocation. A malicious
            // IReadOnlyCollection may lie about Count or never end enumeration;
            // an immutable local snapshot also prevents mixed capability views.
            if (command.Capabilities.Count != 0)
            {
                HashSet<string> available;
                try { available = HostCapabilitySnapshot.Capture(Host, Token); }
                catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
                catch (Exception) when (Token.IsCancellationRequested)
                { throw new OperationCanceledException(Token); }
                catch (Exception ex)
                {
                    throw new MacroFault("MM2-E-HOST-CAPABILITY", "Host capability query failed", span, ex,
                        providerId: command.ProviderId, commandId: command.CommandId);
                }
                foreach (string capability in command.Capabilities)
                {
                    Token.ThrowIfCancellationRequested();
                    if (!available.Contains(capability))
                        throw new MacroFault("MM2-E-CAPABILITY", "Missing capability: " + capability, span,
                            providerId: command.ProviderId, commandId: command.CommandId);
                }
            }
            Token.ThrowIfCancellationRequested();
            if (command.RequiredHostInterface != null &&
                !command.RequiredHostInterface.IsInstanceOfType(Host))
                throw new MacroFault("MM2-E-HOST-CONTRACT", "Runtime host lacks required command interface", span,
                    providerId: command.ProviderId, commandId: command.CommandId);
            try
            {
                Budget.BeforeHostOperation(span, kind == CommandKind.Action
                    ? HostOperationKind.Action : HostOperationKind.Function);
                Token.ThrowIfCancellationRequested();
                Telemetry.Record(kind == CommandKind.Action ? "ActionAttempt" : "FunctionAttempt",
                    span, command.ProviderId, command.CommandId);
                var result = await command.InvokeForHost(Host, invocationArguments, Token).ConfigureAwait(false);
                Token.ThrowIfCancellationRequested();
                if (result == null)
                    throw new MacroFault("MM2-E-HOST-RESULT", "Provider returned null result", span);
                Budget.CheckValue(result, span);
                CommandContract.ValidateResult(command, result, span);
                Token.ThrowIfCancellationRequested();
                Budget.CompleteHostOperation();
                Telemetry.Record(kind == CommandKind.Action ? "ActionCompleted" : "FunctionCompleted",
                    span, command.ProviderId, command.CommandId);
                return result;
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
            catch (MacroFault) when (Token.IsCancellationRequested) { throw new OperationCanceledException(Token); }
            catch (MacroFault fault) { throw fault.WithProvider(command.ProviderId, command.CommandId); }
            catch (ProviderCommandException) when (Token.IsCancellationRequested)
            { throw new OperationCanceledException(Token); }
            catch (ProviderCommandException error)
            {
                throw new MacroFault(error.Code, error.Message, span, error,
                    providerId: command.ProviderId, commandId: command.CommandId);
            }
            catch (Exception) when (Token.IsCancellationRequested) { throw new OperationCanceledException(Token); }
            catch (Exception ex)
            {
                throw new MacroFault("MM2-E-HOST", "Host command failed: " + name, span, ex,
                    providerId: command.ProviderId, commandId: command.CommandId);
            }
        }
    }
}
