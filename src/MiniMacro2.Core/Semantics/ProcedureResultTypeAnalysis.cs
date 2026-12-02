using System;
using System.Collections.Generic;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Infers only a uniform, provable return kind. Tracks local assignments in
    /// lexical order, while treating parameters and control-flow joins conservatively.
    /// A known return kind does not guarantee that every path returns a value.
    /// </summary>
    internal static class ProcedureResultTypeAnalysis
    {
        internal static Dictionary<string, MacroValueKind?> Infer(
            IReadOnlyDictionary<string, NamedBlock> declarations, ExpressionTypeInference types)
        {
            var results = new Dictionary<string, MacroValueKind?>(StringComparer.Ordinal);
            foreach (string name in declarations.Keys) results.Add(name, null);
            types.SetProcedureResults(results);
            // A result is promoted from unknown to a concrete kind at most once.
            // Recheck only its callers instead of rescanning every declaration on
            // every pass (quadratic for long forward-reference chains).
            var dependents = ProcedureDependencyIndex.Build(declarations);
            var pending = new Queue<string>(declarations.Keys);
            var queued = new HashSet<string>(declarations.Keys, StringComparer.Ordinal);
            while (pending.Count != 0)
            {
                string name = pending.Dequeue();
                queued.Remove(name);
                if (results[name].HasValue) continue;
                var declaration = declarations[name];
                var variables = new Dictionary<string, MacroValueKind?>(StringComparer.Ordinal);
                foreach (var parameter in declaration.Parameters) variables[parameter.Name] = null;
                var returns = new List<MacroValueKind?>();
                CollectBlock(declaration.Body, variables, types, returns);
                if (returns.Count == 0 || !returns[0].HasValue) continue;
                var common = returns[0];
                bool uniform = true;
                foreach (var kind in returns)
                    if (kind != common) { uniform = false; break; }
                if (!uniform) continue;
                results[name] = common;
                foreach (var caller in dependents[name])
                    if (!results[caller].HasValue && queued.Add(caller)) pending.Enqueue(caller);
            }
            return results;
        }

        private static void CollectBlock(BlockStatement block,
            Dictionary<string, MacroValueKind?> inherited, ExpressionTypeInference types,
            List<MacroValueKind?> returns)
        {
            // Nested declarations shadow, and must not escape their lexical block.
            var variables = new Dictionary<string, MacroValueKind?>(inherited, StringComparer.Ordinal);
            foreach (var statement in block.Statements)
            {
                if (statement is VariableStatement variable)
                    variables[variable.Name] = types.InferAssignedValue(variable, variables);
                else if (statement is ReturnStatement result)
                {
                    returns.Add(result.Value == null ? null : types.Infer(result.Value, variables));
                    break; // An unconditional return makes following statements unreachable.
                }
                else if (statement is ExitStatement && types.IsBuiltInExit())
                {
                    break;
                }
                else if (statement is JumpStatement)
                {
                    break;
                }
                else if (statement is TryStatement guarded)
                {
                    CollectBlock(guarded.TryBlock,
                        new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                        types, returns);
                    if (guarded.CatchBlock != null)
                        CollectBlock(guarded.CatchBlock,
                            new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                            types, returns);
                    if (guarded.FinallyBlock != null)
                        CollectBlock(guarded.FinallyBlock,
                            new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                            types, returns);
                    if (!GuaranteedReturnAnalysis.CanContinue(guarded, types.IsBuiltInExit())) break;
                    AssignmentAnalysis.Invalidate(guarded, variables);
                }
                else if (statement is SwitchStatement selection)
                {
                    foreach (var clause in selection.Cases)
                        CollectBlock(clause.Body,
                            new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                            types, returns);
                    if (selection.DefaultBlock != null)
                        CollectBlock(selection.DefaultBlock,
                            new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                            types, returns);
                    if (!GuaranteedReturnAnalysis.CanContinue(selection, types.IsBuiltInExit()))
                        break;
                    AssignmentAnalysis.Invalidate(selection, variables);
                }
                else if (statement is IfStatement branch)
                {
                    CollectBranch(branch, variables, types, returns);
                    if (!ControlFlowTypeJoin.ApplyIf(branch, variables, types)) break;
                }
                else if (statement is LoopStatement loop && !StaticFlowFacts.NeverEntersLoop(loop))
                {
                    var loopVariables = new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal);
                    // An earlier iteration may have modified any captured variable.
                    AssignmentAnalysis.Invalidate(loop, loopVariables);
                    if (loop.Variable != null)
                        loopVariables[loop.Variable] = loop.Kind == "foreach" ? null : MacroValueKind.Number;
                    CollectBlock(loop.Body, loopVariables, types, returns);
                    if (!GuaranteedReturnAnalysis.CanContinue(loop, types.IsBuiltInExit())) break;
                    AssignmentAnalysis.Invalidate(loop, variables);
                }
            }
        }

        private static void CollectBranch(IfStatement branch,
            Dictionary<string, MacroValueKind?> variables, ExpressionTypeInference types,
            List<MacroValueKind?> returns)
        {
            if (StaticFlowFacts.TryBoolean(branch.Condition, out bool known))
            {
                if (known) CollectBlock(branch.ThenBlock, variables, types, returns);
                else if (branch.ElseBranch is BlockStatement selected)
                    CollectBlock(selected, variables, types, returns);
                else if (branch.ElseBranch is IfStatement selectedIf)
                    CollectBranch(selectedIf, variables, types, returns);
                return;
            }
            CollectBlock(branch.ThenBlock, variables, types, returns);
            if (branch.ElseBranch is BlockStatement otherwise)
                CollectBlock(otherwise, variables, types, returns);
            else if (branch.ElseBranch is IfStatement nested)
                CollectBranch(nested, variables, types, returns);
        }
    }
}
