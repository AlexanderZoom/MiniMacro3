using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    internal sealed class CommandUse
    {
        internal CommandUse(CommandDescriptor descriptor, SourceSpan span)
        {
            Descriptor = descriptor;
            Span = span;
        }
        internal CommandDescriptor Descriptor { get; }
        internal SourceSpan Span { get; }
    }

    /// <summary>Conservative, entry-specific host requirements, including transitive procedure calls.</summary>
    internal sealed class CommandRequirements
    {
        private readonly CommandCatalog _catalog;
        private readonly IReadOnlyDictionary<string, NamedBlock> _declarations;
        private readonly HashSet<string> _visited = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<CommandUse> _uses = new List<CommandUse>();
        private readonly Queue<string> _pendingDeclarations = new Queue<string>();

        private CommandRequirements(CommandCatalog catalog,
            IReadOnlyDictionary<string, NamedBlock> declarations)
        {
            _catalog = catalog;
            _declarations = declarations;
        }

        internal static IReadOnlyList<CommandUse> Collect(ScriptDocument document, CommandCatalog catalog,
            string? entryName, IReadOnlyDictionary<string, NamedBlock> declarations)
        {
            var collector = new CommandRequirements(catalog, declarations);
            if (entryName == null) collector.VisitBlock(document.Script);
            else collector._pendingDeclarations.Enqueue(entryName);
            // Iterative transitive traversal avoids overflowing the CLR stack for
            // long chains of user procedures (the runtime separately caps calls).
            while (collector._pendingDeclarations.Count != 0)
                collector.VisitDeclaration(collector._pendingDeclarations.Dequeue());
            return collector._uses.AsReadOnly();
        }

        private void VisitDeclaration(string name)
        {
            if (!_declarations.TryGetValue(name, out var declaration) || !_visited.Add(name)) return;
            foreach (var parameter in declaration.Parameters)
                if (parameter.DefaultValue != null) VisitExpression(parameter.DefaultValue);
            VisitBlock(declaration.Body);
        }

        // Returns whether control can reach the statement following this block.
        // Only syntax-level certainties are pruned; no user or host code runs here.
        private bool VisitBlock(BlockStatement block)
        {
            foreach (var statement in block.Statements)
                if (!VisitStatement(statement)) return false;
            return true;
        }

        private void VisitCall(CallExpression call)
        {
            foreach (var argument in call.Arguments) VisitExpression(argument);
            if (_declarations.ContainsKey(call.Name)) _pendingDeclarations.Enqueue(call.Name);
            else Add(call.Name, call.Span, CommandKind.Function);
        }

        private bool VisitStatement(Statement statement)
        {
            if (statement is ActionStatement action)
            {
                Add(action.Name, action.Span, CommandKind.Action);
                foreach (var argument in action.Arguments) VisitExpression(argument);
            }
            else if (statement is VariableStatement variable) VisitExpression(variable.Value);
            else if (statement is IndexedAssignmentStatement indexed)
            {
                foreach (var index in indexed.Indices) VisitExpression(index);
                VisitExpression(indexed.Value);
            }
            else if (statement is ExitStatement exit)
            {
                foreach (var argument in exit.Arguments) VisitExpression(argument);
                bool builtInExit = !_catalog.TryGet("exit", out var external)
                    || external.Kind != CommandKind.Action;
                if (builtInExit) return false;
                Add("exit", exit.Span, CommandKind.Action);
            }
            else if (statement is RunStatement run)
            {
                VisitCall(run.Call);
                bool builtInExit = !_catalog.TryGet("exit", out var external)
                    || external.Kind != CommandKind.Action;
                if (_declarations.TryGetValue(run.Call.Name, out var target)
                    && GuaranteedReturnAnalysis.AlwaysExitsRun(target.Body, builtInExit))
                    return false;
            }
            else if (statement is ReturnStatement ret)
            {
                if (ret.Value != null) VisitExpression(ret.Value);
                return false;
            }
            else if (statement is ExitStatement || statement is JumpStatement) return false;
            else if (statement is TryStatement guarded)
            {
                VisitBlock(guarded.TryBlock);
                if (guarded.CatchBlock != null) VisitBlock(guarded.CatchBlock);
                if (guarded.FinallyBlock != null) VisitBlock(guarded.FinallyBlock);
                bool builtInExit = !_catalog.TryGet("exit", out var external)
                    || external.Kind != CommandKind.Action;
                return GuaranteedReturnAnalysis.CanContinue(guarded, builtInExit);
            }
            else if (statement is SwitchStatement selection)
            {
                VisitExpression(selection.Selector);
                foreach (var clause in selection.Cases)
                {
                    VisitExpression(clause.Value);
                    VisitBlock(clause.Body);
                }
                if (selection.DefaultBlock != null) VisitBlock(selection.DefaultBlock);
                bool builtInExit = !_catalog.TryGet("exit", out var external)
                    || external.Kind != CommandKind.Action;
                return GuaranteedReturnAnalysis.CanContinue(selection, builtInExit);
            }
            else if (statement is IfStatement condition) return VisitIf(condition);
            else if (statement is LoopStatement loop) return VisitLoop(loop);
            return true;
        }

        private bool VisitIf(IfStatement condition)
        {
            VisitExpression(condition.Condition);
            if (StaticFlowFacts.TryBoolean(condition.Condition, out bool known))
                return known ? VisitBlock(condition.ThenBlock) : VisitElse(condition.ElseBranch);
            bool trueContinues = VisitBlock(condition.ThenBlock);
            bool falseContinues = VisitElse(condition.ElseBranch);
            return trueContinues || falseContinues;
        }

        private bool VisitElse(Statement? branch)
        {
            if (branch is BlockStatement block) return VisitBlock(block);
            return branch is IfStatement nested ? VisitIf(nested) : true;
        }

        private bool VisitLoop(LoopStatement loop)
        {
            VisitExpression(loop.First);
            if (loop.Second != null) VisitExpression(loop.Second);
            if (StaticFlowFacts.NeverEntersLoop(loop)) return true;
            // Inspect the body once for capabilities. A following statement is
            // pruned when a guaranteed loop cannot continue because it returns
            // from the procedure or exits the entire run.
            VisitBlock(loop.Body);
            bool builtInExit = !_catalog.TryGet("exit", out var external)
                || external.Kind != CommandKind.Action;
            return GuaranteedReturnAnalysis.CanContinue(loop, builtInExit);
        }

        private void VisitExpression(Expression expression)
        {
            if (expression is CallExpression call) VisitCall(call);
            else if (expression is ArrayExpression array)
            {
                foreach (var element in array.Elements) VisitExpression(element);
            }
            else if (expression is DictionaryExpression dictionary)
            {
                foreach (var entry in dictionary.Entries) VisitExpression(entry.Value);
            }
            else if (expression is IndexExpression indexed)
            {
                VisitExpression(indexed.Target);
                VisitExpression(indexed.Index);
            }
            else if (expression is UnaryExpression unary) VisitExpression(unary.Operand);
            else if (expression is BinaryExpression binary)
            {
                VisitExpression(binary.Left);
                if (StaticFlowFacts.TryBoolean(binary.Left, out bool left)
                    && (binary.Operator == "and" && !left || binary.Operator == "or" && left))
                    return; // Runtime short-circuits without evaluating the right operand.
                VisitExpression(binary.Right);
            }
        }

        private void Add(string name, SourceSpan span, CommandKind kind)
        {
            if (_catalog.TryGet(name, out var descriptor) && descriptor.Kind == kind)
                _uses.Add(new CommandUse(descriptor, span));
        }
    }
}
