using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Whether a procedure can reach a return carrying a value.
    /// Only side-effect-free static facts guide reachability.</summary>
    internal static class ReachableValueReturnAnalysis
    {
        internal static bool HasValueReturn(BlockStatement body, bool builtInExit)
            => InspectBlock(body, builtInExit).ValueReturn;

        private static (bool ValueReturn, bool MayContinue) InspectBlock(
            BlockStatement block, bool builtInExit)
        {
            bool valueReturn = false;
            foreach (var statement in block.Statements)
            {
                var path = Inspect(statement, builtInExit);
                valueReturn |= path.ValueReturn;
                if (!path.MayContinue) return (valueReturn, false);
            }
            return (valueReturn, true);
        }

        private static (bool ValueReturn, bool MayContinue) Inspect(
            Statement statement, bool builtInExit)
        {
            if (statement is ReturnStatement returned) return (returned.Value != null, false);
            if (statement is ExitStatement && builtInExit) return (false, false);
            if (statement is JumpStatement) return (false, false);
            if (statement is TryStatement guarded)
            {
                bool valueReturn = InspectBlock(guarded.TryBlock, builtInExit).ValueReturn;
                if (guarded.CatchBlock != null)
                    valueReturn |= InspectBlock(guarded.CatchBlock, builtInExit).ValueReturn;
                if (guarded.FinallyBlock != null)
                    valueReturn |= InspectBlock(guarded.FinallyBlock, builtInExit).ValueReturn;
                return (valueReturn,
                    GuaranteedReturnAnalysis.CanContinue(guarded, builtInExit));
            }
            if (statement is SwitchStatement selection)
            {
                bool valueReturn = false;
                foreach (var clause in selection.Cases)
                    valueReturn |= InspectBlock(clause.Body, builtInExit).ValueReturn;
                if (selection.DefaultBlock != null)
                    valueReturn |= InspectBlock(selection.DefaultBlock, builtInExit).ValueReturn;
                return (valueReturn,
                    GuaranteedReturnAnalysis.CanContinue(selection, builtInExit));
            }
            if (statement is IfStatement branch)
            {
                if (StaticFlowFacts.TryBoolean(branch.Condition, out bool known))
                    return known ? InspectBlock(branch.ThenBlock, builtInExit)
                        : branch.ElseBranch == null ? (false, true)
                        : Inspect(branch.ElseBranch, builtInExit);
                var whenTrue = InspectBlock(branch.ThenBlock, builtInExit);
                var whenFalse = branch.ElseBranch == null
                    ? (ValueReturn: false, MayContinue: true)
                    : Inspect(branch.ElseBranch, builtInExit);
                return (whenTrue.ValueReturn || whenFalse.ValueReturn,
                    whenTrue.MayContinue || whenFalse.MayContinue);
            }
            if (statement is BlockStatement block) return InspectBlock(block, builtInExit);
            if (statement is LoopStatement loop)
            {
                return (StaticFlowFacts.NeverEntersLoop(loop) ? false
                    : InspectBlock(loop.Body, builtInExit).ValueReturn,
                    GuaranteedReturnAnalysis.CanContinue(loop, builtInExit));
            }
            return (false, true);
        }
    }
}
