using System.Collections.Generic;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Conservatively forget types of variables changed on control-flow paths.</summary>
    internal static class AssignmentAnalysis
    {
        internal static void Invalidate(Statement statement, Dictionary<string, MacroValueKind?> variables)
        {
            var modified = new HashSet<string>();
            Collect(statement, modified);
            foreach (string name in modified)
                if (variables.ContainsKey(name)) variables[name] = null;
        }

        private static void Collect(Statement statement, HashSet<string> modified)
        {
            if (statement is VariableStatement variable)
            {
                if (!variable.Declare) modified.Add(variable.Name);
            }
            else if (statement is BlockStatement block)
            {
                foreach (var child in block.Statements) Collect(child, modified);
            }
            else if (statement is TryStatement guarded)
            {
                Collect(guarded.TryBlock, modified);
                if (guarded.CatchBlock != null) Collect(guarded.CatchBlock, modified);
                if (guarded.FinallyBlock != null) Collect(guarded.FinallyBlock, modified);
            }
            else if (statement is SwitchStatement selection)
            {
                foreach (var clause in selection.Cases) Collect(clause.Body, modified);
                if (selection.DefaultBlock != null) Collect(selection.DefaultBlock, modified);
            }
            else if (statement is IfStatement branch)
            {
                Collect(branch.ThenBlock, modified);
                if (branch.ElseBranch != null) Collect(branch.ElseBranch, modified);
            }
            else if (statement is LoopStatement loop) Collect(loop.Body, modified);
        }
    }
}
