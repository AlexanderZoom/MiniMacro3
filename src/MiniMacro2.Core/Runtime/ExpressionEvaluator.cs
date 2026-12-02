using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal sealed class ExpressionEvaluator
    {
        // A broken virtual clock combined with a host wait that returns immediately
        // must not cause an unbounded polling spin. Coarse clocks can still tick.
        private const int MaxUnadvancedPolls = 256;
        private readonly ExecutionSession _session;
        internal ExpressionEvaluator(ExecutionSession session) { _session = session; }
        internal async Task<MacroValue> EvaluateAsync(Expression expression, Scope scope)
        {
            _session.Step(expression.Span);
            try
            {
                var result = await EvaluateValueAsync(expression, scope).ConfigureAwait(false);
                if (result.Kind == MacroValueKind.Unit)
                    throw new MacroFault("MM2-E-NOVALUE", "Expression returned no value", expression.Span);
                _session.Budget.CheckValue(result, expression.Span);
                return result;
            }
            catch (MacroFault) { throw; }
            catch (RunExitSignal) { throw; }
            catch (OperationCanceledException) when (_session.Token.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new MacroFault("MM2-E-TYPE", "Failed to evaluate expression", expression.Span, ex); }
        }
        private async Task<MacroValue> EvaluateValueAsync(Expression expression, Scope scope)
        {
            if (expression is LiteralExpression literal) return MacroValue.Of(literal.Value);
            if (expression is ArrayExpression array)
            {
                var values = new MacroValue[array.Elements.Count];
                for (int i = 0; i < array.Elements.Count; i++)
                    values[i] = await EvaluateAsync(array.Elements[i], scope).ConfigureAwait(false);
                return MacroValue.FromArray(values);
            }
            if (expression is DictionaryExpression dictionary)
            {
                var values = new Dictionary<string, MacroValue>(StringComparer.Ordinal);
                foreach (var entry in dictionary.Entries)
                    values.Add(entry.Key,
                        await EvaluateAsync(entry.Value, scope).ConfigureAwait(false));
                return MacroValue.FromDictionary(values);
            }
            if (expression is IndexExpression indexed)
            {
                var target = await EvaluateAsync(indexed.Target, scope).ConfigureAwait(false);
                var index = await EvaluateAsync(indexed.Index, scope).ConfigureAwait(false);
                return CollectionValueOperations.Get(target, index, indexed.Span);
            }
            if (expression is NameExpression name) return scope.Get(name.Name);
            if (expression is CallExpression call)
            {
                if (call.Name == "waituntil") return await WaitUntilAsync(call, scope).ConfigureAwait(false);
                return await _session.CallAsync(call, scope).ConfigureAwait(false);
            }
            if (expression is UnaryExpression unary)
            {
                var operand = await EvaluateAsync(unary.Operand, scope).ConfigureAwait(false);
                return unary.Operator == "not" ? MacroValue.From(!operand.AsBool()) : MacroValue.From(-operand.AsNumber());
            }
            if (expression is BinaryExpression binary)
            {
                var left = await EvaluateAsync(binary.Left, scope).ConfigureAwait(false);
                if (binary.Operator == "and" && !left.AsBool()) return MacroValue.From(false);
                if (binary.Operator == "or" && left.AsBool()) return MacroValue.From(true);
                var right = await EvaluateAsync(binary.Right, scope).ConfigureAwait(false);
                if (binary.Operator == "and" || binary.Operator == "or") return MacroValue.From(right.AsBool());
                if (binary.Operator == "+" && left.Kind == MacroValueKind.String
                    && right.Kind == MacroValueKind.String)
                    return _session.Budget.Concatenate(left.AsString(), right.AsString(), expression.Span);
                return ValueOperations.ApplyBinary(binary.Operator, left, right, expression.Span);
            }
            throw new InvalidOperationException("Unknown expression node");
        }
        private async Task<MacroValue> WaitUntilAsync(CallExpression call, Scope scope)
        {
            if (call.Arguments.Count < 2 || call.Arguments.Count > 3)
                throw new MacroFault("MM2-E-ARGCOUNT", "waituntil(condition, timeout, interval=50ms)", call.Span);
            var timeout = (await EvaluateAsync(call.Arguments[1], scope).ConfigureAwait(false)).AsDuration();
            var interval = call.Arguments.Count == 3
                ? (await EvaluateAsync(call.Arguments[2], scope).ConfigureAwait(false)).AsDuration()
                : TimeSpan.FromMilliseconds(50);
            if (timeout < TimeSpan.Zero || interval < TimeSpan.FromMilliseconds(10))
                throw new MacroFault("MM2-E-WAIT", "Invalid timeout or polling interval", call.Span);
            // Count predicate execution and host delays, not just requested wait durations.
            // A zero timeout still evaluates the predicate once.
            TimeSpan started = _session.Clock.Read(call.Span);
            TimeSpan lastObserved = started;
            int unadvancedPolls = 0;
            bool firstProbe = true;
            while (true)
            {
                // An initial predicate check is always permitted, including a zero
                // timeout. Later checks must not invoke a host-owned predicate
                // after a wait has already consumed the full deadline. A host
                // may advance its monotonic clock by more than the requested wait.
                if (!firstProbe)
                {
                    _session.Token.ThrowIfCancellationRequested();
                    if (_session.Clock.Read(call.Span) - started >= timeout)
                        return MacroValue.From(false);
                }
                firstProbe = false;
                var result = await EvaluateAsync(call.Arguments[0], scope).ConfigureAwait(false);
                TimeSpan now = _session.Clock.Read(call.Span);
                TimeSpan elapsed = now - started;
                if (result.AsBool())
                    return MacroValue.From(timeout == TimeSpan.Zero || elapsed <= timeout);
                if (elapsed >= timeout) return MacroValue.From(false);
                if (now > lastObserved) unadvancedPolls = 0;
                else if (++unadvancedPolls >= MaxUnadvancedPolls)
                    throw new MacroFault("MM2-E-CLOCK-STALLED", "Host polling clock did not advance", call.Span);
                lastObserved = now;
                var remaining = timeout - elapsed;
                var delay = interval <= remaining ? interval : remaining;
                await _session.HostIo.WaitAsync(delay, call.Span).ConfigureAwait(false);
            }
        }
    }
}
