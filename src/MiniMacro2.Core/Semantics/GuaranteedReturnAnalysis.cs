using System;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Conservative terminal-flow analysis. ExitStatement is terminal only when
    /// the compilation catalog does not bind a legacy external action named exit.
    /// </summary>
    internal static class GuaranteedReturnAnalysis
    {
        [Flags]
        private enum Exits { None = 0, Normal = 1, Return = 2, Break = 4, Continue = 8, Exit = 16 }

        internal static bool AlwaysReturns(Statement statement, bool builtInExit = true)
            => Analyze(statement, builtInExit) == Exits.Return;
        internal static bool AlwaysExitsRun(Statement statement, bool builtInExit = true)
            => Analyze(statement, builtInExit) == Exits.Exit;
        internal static bool CanContinue(Statement statement, bool builtInExit = true)
            => (Analyze(statement, builtInExit) & Exits.Normal) != 0;

        private static Exits Analyze(Statement statement, bool builtInExit)
        {
            if (statement is ReturnStatement) return Exits.Return;
            if (statement is ExitStatement) return builtInExit ? Exits.Exit : Exits.Normal;
            if (statement is JumpStatement jump)
                return jump.Kind == "break" ? Exits.Break : Exits.Continue;
            if (statement is BlockStatement block)
            {
                Exits exits = Exits.Normal;
                foreach (var child in block.Statements)
                {
                    if ((exits & Exits.Normal) == 0) break;
                    exits = (exits & ~Exits.Normal) | Analyze(child, builtInExit);
                }
                return exits;
            }
            if (statement is TryStatement guarded)
                return AnalyzeTry(guarded, builtInExit);
            if (statement is SwitchStatement selection)
                return AnalyzeSwitch(selection, builtInExit);
            if (statement is IfStatement branch)
            {
                if (StaticFlowFacts.TryBoolean(branch.Condition, out bool known))
                    return known ? Analyze(branch.ThenBlock, builtInExit)
                        : AnalyzeElse(branch.ElseBranch, builtInExit);
                return Analyze(branch.ThenBlock, builtInExit)
                    | AnalyzeElse(branch.ElseBranch, builtInExit);
            }
            if (statement is LoopStatement loop)
            {
                if (StaticFlowFacts.NeverEntersLoop(loop)) return Exits.Normal;
                Exits body = Analyze(loop.Body, builtInExit);
                if (StaticFlowFacts.EntersLoopAtLeastOnce(loop)
                    && (body & (Exits.Normal | Exits.Break | Exits.Continue)) == 0)
                    return body & (Exits.Return | Exits.Exit);
                return Exits.Normal | (body & (Exits.Return | Exits.Exit));
            }
            return Exits.Normal;
        }

        private static Exits AnalyzeSwitch(SwitchStatement selection, bool builtInExit)
        {
            Exits exits = selection.DefaultBlock == null
                ? Exits.Normal : Analyze(selection.DefaultBlock, builtInExit);
            foreach (var clause in selection.Cases)
                exits |= Analyze(clause.Body, builtInExit);
            return exits;
        }

        private static Exits AnalyzeTry(TryStatement guarded, bool builtInExit)
        {
            Exits guardedExits = Analyze(guarded.TryBlock, builtInExit);
            if (guarded.CatchBlock != null)
                guardedExits |= Analyze(guarded.CatchBlock, builtInExit);
            if (guarded.FinallyBlock == null) return guardedExits;

            Exits finalExits = Analyze(guarded.FinallyBlock, builtInExit);
            Exits result = finalExits & ~Exits.Normal;
            if ((finalExits & Exits.Normal) != 0) result |= guardedExits;
            return result;
        }

        private static Exits AnalyzeElse(Statement? branch, bool builtInExit)
            => branch == null ? Exits.Normal : Analyze(branch, builtInExit);
    }
}
