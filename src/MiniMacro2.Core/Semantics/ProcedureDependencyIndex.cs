using System;
using System.Collections.Generic;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Reverse procedure call graph used to revisit only callers whose inferred
    /// return type could have changed. Includes calls in local assignments,
    /// conditions, loops and parameter defaults, not only direct returns.
    /// </summary>
    internal static class ProcedureDependencyIndex
    {
        internal static Dictionary<string, HashSet<string>> Build(
            IReadOnlyDictionary<string, NamedBlock> declarations)
        {
            var dependents = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var name in declarations.Keys)
                dependents.Add(name, new HashSet<string>(StringComparer.Ordinal));
            foreach (var pair in declarations)
            {
                var calls = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in pair.Value.Parameters)
                    if (parameter.DefaultValue != null) VisitExpression(parameter.DefaultValue, calls);
                VisitBlock(pair.Value.Body, calls);
                foreach (var callee in calls)
                    if (dependents.TryGetValue(callee, out var callers)) callers.Add(pair.Key);
            }
            return dependents;
        }

        private static void VisitBlock(BlockStatement block, HashSet<string> calls)
        {
            var pending = new Stack<Statement>();
            pending.Push(block);
            while (pending.Count > 0)
            {
                var statement = pending.Pop();
                switch (statement)
                {
                    case BlockStatement nested:
                        foreach (var child in nested.Statements) pending.Push(child);
                        break;
                    case VariableStatement variable:
                        VisitExpression(variable.Value, calls);
                        break;
                    case IndexedAssignmentStatement indexed:
                        foreach (var index in indexed.Indices) VisitExpression(index, calls);
                        VisitExpression(indexed.Value, calls);
                        break;
                    case ActionStatement action:
                        foreach (var arg in action.Arguments) VisitExpression(arg, calls);
                        break;
                    case ExitStatement exit:
                        foreach (var arg in exit.Arguments) VisitExpression(arg, calls);
                        break;
                    case RunStatement run:
                        VisitExpression(run.Call, calls);
                        break;
                    case ReturnStatement ret when ret.Value != null:
                        VisitExpression(ret.Value!, calls);
                        break;
                    case TryStatement guarded:
                        pending.Push(guarded.TryBlock);
                        if (guarded.CatchBlock != null) pending.Push(guarded.CatchBlock);
                        if (guarded.FinallyBlock != null) pending.Push(guarded.FinallyBlock);
                        break;
                    case SwitchStatement selection:
                        VisitExpression(selection.Selector, calls);
                        foreach (var clause in selection.Cases)
                        {
                            VisitExpression(clause.Value, calls);
                            pending.Push(clause.Body);
                        }
                        if (selection.DefaultBlock != null) pending.Push(selection.DefaultBlock);
                        break;
                    case IfStatement branch:
                        VisitExpression(branch.Condition, calls);
                        pending.Push(branch.ThenBlock);
                        if (branch.ElseBranch != null) pending.Push(branch.ElseBranch);
                        break;
                    case LoopStatement loop:
                        VisitExpression(loop.First, calls);
                        if (loop.Second != null) VisitExpression(loop.Second, calls);
                        pending.Push(loop.Body);
                        break;
                }
            }
        }

        private static void VisitExpression(Expression expression, HashSet<string> calls)
        {
            var pending = new Stack<Expression>();
            pending.Push(expression);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                switch (current)
                {
                    case CallExpression call:
                        calls.Add(call.Name);
                        foreach (var arg in call.Arguments) pending.Push(arg);
                        break;
                    case ArrayExpression array:
                        foreach (var element in array.Elements) pending.Push(element);
                        break;
                    case DictionaryExpression dictionary:
                        foreach (var entry in dictionary.Entries) pending.Push(entry.Value);
                        break;
                    case IndexExpression indexed:
                        pending.Push(indexed.Target);
                        pending.Push(indexed.Index);
                        break;
                    case BinaryExpression binary:
                        pending.Push(binary.Left);
                        pending.Push(binary.Right);
                        break;
                    case UnaryExpression unary:
                        pending.Push(unary.Operand);
                        break;
                }
            }
        }
    }
}
