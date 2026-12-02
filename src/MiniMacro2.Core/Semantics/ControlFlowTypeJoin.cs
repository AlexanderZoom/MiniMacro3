using System;
using System.Collections.Generic;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Merges only types proven equal on every continuing control-flow path.
    /// Lexical locals shadow rather than mutate variables in an outer block.
    /// The analysis never evaluates a host function or user expression.
    /// </summary>
    internal static class ControlFlowTypeJoin
    {
        internal static bool ApplyIf(IfStatement branch, Dictionary<string, MacroValueKind?> variables,
            ExpressionTypeInference types)
        {
            if (StaticFlowFacts.TryBoolean(branch.Condition, out bool known))
            {
                if (known) return AnalyzeBlock(branch.ThenBlock, variables, types);
                if (branch.ElseBranch is BlockStatement onlyElse)
                    return AnalyzeBlock(onlyElse, variables, types);
                return branch.ElseBranch is IfStatement next ? ApplyIf(next, variables, types) : true;
            }
            var whenTrue = Copy(variables);
            var whenFalse = Copy(variables);
            bool trueContinues = AnalyzeBlock(branch.ThenBlock, whenTrue, types);
            bool falseContinues = branch.ElseBranch is BlockStatement other
                ? AnalyzeBlock(other, whenFalse, types)
                : branch.ElseBranch is IfStatement nested
                    ? ApplyIf(nested, whenFalse, types) : true;

            foreach (string name in new List<string>(variables.Keys))
            {
                if (trueContinues && falseContinues)
                    variables[name] = whenTrue[name] == whenFalse[name] ? whenTrue[name] : null;
                else if (trueContinues) variables[name] = whenTrue[name];
                else if (falseContinues) variables[name] = whenFalse[name];
                else variables[name] = null; // no reachable successor
            }
            return trueContinues || falseContinues;
        }

        private static bool AnalyzeBlock(BlockStatement block, Dictionary<string, MacroValueKind?> outer,
            ExpressionTypeInference types)
        {
            var current = Copy(outer);
            var shadowed = new Dictionary<string, MacroValueKind?>(StringComparer.Ordinal);
            bool continues = true;
            foreach (Statement statement in block.Statements)
            {
                if (statement is VariableStatement variable)
                {
                    MacroValueKind? value = types.InferAssignedValue(variable, current);
                    if (variable.Declare && outer.ContainsKey(variable.Name)
                        && !shadowed.ContainsKey(variable.Name))
                        shadowed.Add(variable.Name, current[variable.Name]);
                    current[variable.Name] = value;
                }
                else if (statement is TryStatement guarded)
                {
                    AssignmentAnalysis.Invalidate(guarded, current);
                    if (!GuaranteedReturnAnalysis.CanContinue(guarded, types.IsBuiltInExit()))
                    {
                        continues = false;
                        break;
                    }
                }
                else if (statement is SwitchStatement selection)
                {
                    AssignmentAnalysis.Invalidate(selection, current);
                    if (!GuaranteedReturnAnalysis.CanContinue(selection, types.IsBuiltInExit()))
                    {
                        continues = false;
                        break;
                    }
                }
                else if (statement is IfStatement branch)
                {
                    if (!ApplyIf(branch, current, types)) { continues = false; break; }
                }
                else if (statement is LoopStatement loop && !StaticFlowFacts.NeverEntersLoop(loop))
                {
                    AssignmentAnalysis.Invalidate(loop, current);
                    if (!GuaranteedReturnAnalysis.CanContinue(loop, types.IsBuiltInExit()))
                    {
                        continues = false;
                        break;
                    }
                }
                else if (statement is ReturnStatement
                    || statement is ExitStatement && types.IsBuiltInExit()
                    || statement is JumpStatement)
                {
                    continues = false;
                    break;
                }
            }
            if (!continues) return false;
            foreach (string name in new List<string>(outer.Keys))
                outer[name] = shadowed.TryGetValue(name, out var old) ? old : current[name];
            return true;
        }

        private static Dictionary<string, MacroValueKind?> Copy(Dictionary<string, MacroValueKind?> values)
            => new Dictionary<string, MacroValueKind?>(values, StringComparer.Ordinal);
    }
}
