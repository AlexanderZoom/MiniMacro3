using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal sealed class StatementExecutor
    {
        private readonly ExecutionSession _session;
        internal StatementExecutor(ExecutionSession session) { _session = session; }
        internal async Task<Flow> ExecuteBlockAsync(BlockStatement block, Scope parent)
        {
            using var scope = new Scope(_session.Budget, parent);
            foreach (var statement in block.Statements)
            {
                _session.Step(statement.Span);
                var flow = await ExecuteAsync(statement, scope).ConfigureAwait(false);
                if (flow.Kind != FlowKind.Normal) return flow;
            }
            return Flow.Normal;
        }
        private async Task<Flow> ExecuteAsync(Statement statement, Scope scope)
        {
            if (statement is VariableStatement variable)
            {
                MacroValue? current = null;
                if (!variable.Declare && variable.AssignmentOperator != "=")
                    current = scope.Get(variable.Name);
                var value = await _session.Evaluator.EvaluateAsync(variable.Value, scope)
                    .ConfigureAwait(false);
                if (current != null)
                    value = ValueOperations.ApplyBinary(
                        variable.AssignmentOperator.Substring(0, 1), current, value, variable.Span);
                if (variable.Declare)
                    scope.Declare(variable.Name, value, variable.Span, variable.ReadOnly,
                        variable.ReadOnly ? "Cannot assign to const" : null);
                else scope.Assign(variable.Name, value, variable.Span);
                return Flow.Normal;
            }
            if (statement is IndexedAssignmentStatement indexed)
            {
                var indices = new List<MacroValue>(indexed.Indices.Count);
                foreach (var expression in indexed.Indices)
                    indices.Add(await _session.Evaluator.EvaluateAsync(expression, scope).ConfigureAwait(false));
                var value = await _session.Evaluator.EvaluateAsync(indexed.Value, scope).ConfigureAwait(false);
                var updated = CollectionValueOperations.ReplacePath(scope.Get(indexed.Name), indices, value, indexed.Span);
                _session.Budget.CheckValue(updated, indexed.Span);
                scope.Assign(indexed.Name, updated, indexed.Span);
                return Flow.Normal;
            }
            if (statement is RunStatement run)
            {
                await _session.CallAsync(run.Call, scope).ConfigureAwait(false);
                return Flow.Normal;
            }
            if (statement is ActionStatement action) return await ExecuteActionAsync(action, scope).ConfigureAwait(false);
            if (statement is ReturnStatement ret)
                return new Flow(FlowKind.Return, ret.Value == null ? MacroValue.Unit
                    : await _session.Evaluator.EvaluateAsync(ret.Value, scope).ConfigureAwait(false));
            if (statement is ExitStatement exit)
                return await ExecuteExitAsync(exit, scope).ConfigureAwait(false);
            if (statement is TryStatement guarded)
                return await ExecuteTryAsync(guarded, scope).ConfigureAwait(false);
            if (statement is SwitchStatement selection)
                return await ExecuteSwitchAsync(selection, scope).ConfigureAwait(false);
            if (statement is IfStatement condition)
            {
                bool success = (await _session.Evaluator.EvaluateAsync(condition.Condition, scope).ConfigureAwait(false)).AsBool();
                if (success) return await ExecuteBlockAsync(condition.ThenBlock, scope).ConfigureAwait(false);
                if (condition.ElseBranch is BlockStatement elseBlock)
                    return await ExecuteBlockAsync(elseBlock, scope).ConfigureAwait(false);
                if (condition.ElseBranch != null) return await ExecuteAsync(condition.ElseBranch, scope).ConfigureAwait(false);
                return Flow.Normal;
            }
            if (statement is LoopStatement loop) return await ExecuteLoopAsync(loop, scope).ConfigureAwait(false);
            if (statement is JumpStatement jump)
                return new Flow(jump.Kind == "break" ? FlowKind.Break : FlowKind.Continue, MacroValue.Unit);
            throw new InvalidOperationException("Unsupported statement node");
        }
        private async Task<Flow> ExecuteExitAsync(ExitStatement exit, Scope scope)
        {
            if (_session.Program.Catalog.TryGet("exit", out var external)
                && external.Kind == CommandKind.Action)
            {
                var args = new List<MacroValue>(exit.Arguments.Count);
                foreach (var expression in exit.Arguments)
                    args.Add(await _session.Evaluator.EvaluateAsync(expression, scope).ConfigureAwait(false));
                await _session.InvokeCommandAsync("exit", CommandKind.Action, args, exit.Span)
                    .ConfigureAwait(false);
                return Flow.Normal;
            }
            if (exit.Arguments.Count != 0)
                throw new MacroFault("MM2-E-ARGCOUNT", "exit takes no arguments", exit.Span);
            return new Flow(FlowKind.Exit, MacroValue.Unit);
        }

        private async Task<Flow> ExecuteActionAsync(ActionStatement action, Scope scope)
        {
            var args = new List<MacroValue>();
            foreach (var e in action.Arguments)
                args.Add(await _session.Evaluator.EvaluateAsync(e, scope).ConfigureAwait(false));
            if (action.Name == "wait")
            {
                TimeSpan duration = WaitDuration(args[0], action.Span);
                await _session.HostIo.WaitAsync(duration, action.Span).ConfigureAwait(false);
            }
            else if (action.Name == "log")
            {
                await _session.HostIo.LogAsync(args[0].ToString(), action.Span).ConfigureAwait(false);
            }
            else await _session.InvokeCommandAsync(action.Name, CommandKind.Action, args, action.Span).ConfigureAwait(false);
            return Flow.Normal;
        }
        private static TimeSpan WaitDuration(MacroValue value, SourceSpan span)
        {
            if (value.Kind == MacroValueKind.Duration) return value.AsDuration();
            if (value.Kind == MacroValueKind.String)
            {
                if (DurationLiteralParser.TryParseText(value.AsString(), out TimeSpan duration))
                    return duration;
                throw new MacroFault("MM2-E-WAIT",
                    "Invalid wait duration text; expected number followed by ms, s or min", span);
            }
            if (value.Kind != MacroValueKind.Number)
                throw new MacroFault("MM2-E-WAIT-TYPE",
                    "wait expects duration, duration text or milliseconds number", span);

            double milliseconds = value.AsNumber();
            if (milliseconds < 0)
                throw new MacroFault("MM2-E-WAIT", "Negative wait", span);

            double rounded = Math.Round(milliseconds, MidpointRounding.AwayFromZero);
            long maxMilliseconds = TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond;
            if (rounded > maxMilliseconds)
                throw new MacroFault("MM2-E-WAIT", "Wait duration overflow", span);

            try
            {
                return TimeSpan.FromTicks(checked((long)rounded * TimeSpan.TicksPerMillisecond));
            }
            catch (OverflowException error)
            {
                throw new MacroFault("MM2-E-WAIT", "Wait duration overflow", span, error);
            }
        }

        private async Task<Flow> ExecuteSwitchAsync(SwitchStatement statement, Scope scope)
        {
            var selector = await _session.Evaluator.EvaluateAsync(statement.Selector, scope)
                .ConfigureAwait(false);
            foreach (var clause in statement.Cases)
            {
                _session.Step(clause.Span);
                var candidate = await _session.Evaluator.EvaluateAsync(clause.Value, scope)
                    .ConfigureAwait(false);
                if (ValueOperations.ApplyBinary("==", selector, candidate, clause.Span).AsBool())
                    return await ExecuteBlockAsync(clause.Body, scope).ConfigureAwait(false);
            }
            return statement.DefaultBlock == null ? Flow.Normal
                : await ExecuteBlockAsync(statement.DefaultBlock, scope).ConfigureAwait(false);
        }

        private async Task<Flow> ExecuteTryAsync(TryStatement statement, Scope scope)
        {
            Flow flow = Flow.Normal;
            Flow finallyFlow = Flow.Normal;
            try
            {
                try
                {
                    flow = await ExecuteBlockAsync(statement.TryBlock, scope).ConfigureAwait(false);
                }
                catch (MacroFault fault) when (statement.CatchBlock != null
                    && ScriptCatchPolicy.IsCatchable(fault))
                {
                    flow = await ExecuteCatchAsync(statement, scope, fault).ConfigureAwait(false);
                }
            }
            finally
            {
                if (statement.FinallyBlock != null)
                    finallyFlow = await ExecuteBlockAsync(statement.FinallyBlock, scope).ConfigureAwait(false);
            }
            // Global exit cannot be neutralized by return/break/continue in finally.
            if (flow.Kind == FlowKind.Exit) return flow;
            return finallyFlow.Kind == FlowKind.Normal ? flow : finallyFlow;
        }

        private async Task<Flow> ExecuteCatchAsync(TryStatement statement, Scope scope,
            MacroFault fault)
        {
            if (statement.CatchCodeName == null)
                return await ExecuteBlockAsync(statement.CatchBlock!, scope).ConfigureAwait(false);

            using var catchScope = new Scope(_session.Budget, scope);
            catchScope.Declare(statement.CatchCodeName, MacroValue.From(fault.Code),
                statement.CatchBlock!.Span);
            catchScope.Declare(statement.CatchMessageName!, MacroValue.From(fault.Message),
                statement.CatchBlock.Span);
            return await ExecuteBlockAsync(statement.CatchBlock, catchScope).ConfigureAwait(false);
        }

        private async Task<Flow> ExecuteLoopAsync(LoopStatement loop, Scope scope)
        {
            if (loop.Kind == "foreach")
            {
                var collection = await _session.Evaluator.EvaluateAsync(loop.First, scope).ConfigureAwait(false);
                if (collection.Kind != MacroValueKind.Array)
                    throw new MacroFault("MM2-E-LOOP-TYPE", "for-in collection must be an array", loop.Span);
                using var arrayIterationScope = new Scope(_session.Budget, scope);
                foreach (var item in collection.AsArray())
                {
                    _session.Step(loop.Span);
                    using var frame = new Scope(_session.Budget, arrayIterationScope);
                    frame.Declare(loop.Variable!, item, loop.Span, readOnly: true);
                    var flow = await ExecuteBlockAsync(loop.Body, frame).ConfigureAwait(false);
                    if (flow.Kind == FlowKind.Return || flow.Kind == FlowKind.Exit) return flow;
                    if (flow.Kind == FlowKind.Break) break;
                }
                return Flow.Normal;
            }
            if (loop.Kind == "while")
            {
                while ((await _session.Evaluator.EvaluateAsync(loop.First, scope).ConfigureAwait(false)).AsBool())
                {
                    _session.Step(loop.Span);
                    var flow = await ExecuteBlockAsync(loop.Body, scope).ConfigureAwait(false);
                    if (flow.Kind == FlowKind.Return || flow.Kind == FlowKind.Exit) return flow;
                    if (flow.Kind == FlowKind.Break) break;
                }
                return Flow.Normal;
            }
            long start = Integer(await _session.Evaluator.EvaluateAsync(loop.First, scope).ConfigureAwait(false), loop.Span, loop.Kind == "for");
            long end = loop.Kind == "for"
                ? Integer(await _session.Evaluator.EvaluateAsync(loop.Second!, scope).ConfigureAwait(false), loop.Span, true)
                : start - 1;
            if (loop.Kind == "repeat") start = 0;
            using var iterationScope = new Scope(_session.Budget, scope);
            for (long i = start; i <= end; i++)
            {
                _session.Step(loop.Span);
                using var frame = new Scope(_session.Budget, iterationScope);
                if (loop.Variable != null) frame.Declare(loop.Variable, MacroValue.From((double)i), loop.Span, readOnly: true);
                var flow = await ExecuteBlockAsync(loop.Body, frame).ConfigureAwait(false);
                if (flow.Kind == FlowKind.Return || flow.Kind == FlowKind.Exit) return flow;
                if (flow.Kind == FlowKind.Break) break;
            }
            return Flow.Normal;
        }
        private static long Integer(MacroValue value, SourceSpan span, bool allowNegative)
        {
            double number = value.AsNumber();
            if (number != Math.Truncate(number) || Math.Abs(number) > 1_000_000 || !allowNegative && number < 0)
                throw new MacroFault("MM2-E-LOOP-RANGE", "Loop value must be an integer within the configured limit", span);
            return (long)number;
        }
    }
}
