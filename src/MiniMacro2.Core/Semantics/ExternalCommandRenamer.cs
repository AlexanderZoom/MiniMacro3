using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>An atomic, editor-owned proposal. Only Success permits committing Source.</summary>
    public sealed class ExternalCommandRenameResult
    {
        internal ExternalCommandRenameResult(string? source, CompilationResult? compilation,
            int replacements, string? rejectionCode)
        {
            Source = source;
            Compilation = compilation;
            Replacements = replacements;
            RejectionCode = rejectionCode;
        }
        public bool Success => Source != null && Compilation?.Success == true;
        public string? Source { get; }
        public CompilationResult? Compilation { get; }
        public int Replacements { get; }
        public string? RejectionCode { get; }
    }

    /// <summary>
    /// Rewrite references to one stable external command ID after a host-owned
    /// catalog rename. Never edits stored files, registry state or provider callbacks.
    /// No proposed source is returned until a full compile against the target catalog succeeds.
    /// </summary>
    public static class ExternalCommandRenamer
    {
        public static ExternalCommandRenameResult Propose(string source, CommandRegistry oldRegistry,
            CommandRegistry targetRegistry, string providerId, string commandId, CommandKind kind)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (oldRegistry == null) throw new ArgumentNullException(nameof(oldRegistry));
            if (targetRegistry == null) throw new ArgumentNullException(nameof(targetRegistry));
            if (providerId == null) throw new ArgumentNullException(nameof(providerId));
            if (commandId == null) throw new ArgumentNullException(nameof(commandId));
            if (!Enum.IsDefined(typeof(CommandKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));

            var compiler = new MacroCompiler();
            var previous = compiler.Compile(source, oldRegistry);
            if (!previous.Success) return Reject("MM2-E-REFACTOR-SOURCE-INVALID");
            var oldCatalog = previous.Program!.Catalog;
            var nextCatalog = targetRegistry.Snapshot();
            var old = Find(oldCatalog, providerId, commandId, kind);
            var next = Find(nextCatalog, providerId, commandId, kind);
            if (old == null || next == null) return Reject("MM2-E-REFACTOR-ID-MISSING");
            if (!SameContract(old, next)) return Reject("MM2-E-REFACTOR-CONTRACT-CHANGED");
            if (old.SourceName == next.SourceName) return Reject("MM2-E-REFACTOR-UNCHANGED");

            var positions = new List<SourceSpan>();
            Collect(previous.Program.Ast.Script, old, positions);
            foreach (var declaration in previous.Program.Ast.Declarations)
            {
                foreach (var param in declaration.Parameters)
                    if (param.DefaultValue != null) Collect(param.DefaultValue, old, positions);
                Collect(declaration.Body, old, positions);
            }
            if (positions.Count == 0) return Reject("MM2-E-REFACTOR-NO-REFERENCES");
            // Assemble the candidate once in ascending offset order. Repeated
            // string splicing would be quadratic for a script with many calls.
            long proposedLength = (long)source.Length +
                (long)positions.Count * (next.SourceName.Length - old.SourceName.Length);
            if (proposedLength > 4 * 1024 * 1024 || proposedLength < 0)
                return Reject("MM2-E-REFACTOR-SOURCE-BUDGET");
            positions.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            int cursor = 0;
            var output = new StringBuilder((int)proposedLength);
            foreach (var span in positions)
            {
                if (span.Offset < cursor || span.Length != old.SourceName.Length ||
                    span.Offset > source.Length - span.Length ||
                    !string.Equals(source.Substring(span.Offset, span.Length), old.SourceName,
                        StringComparison.Ordinal))
                    return Reject("MM2-E-REFACTOR-SPAN-MISMATCH");
                output.Append(source, cursor, span.Offset - cursor);
                output.Append(next.SourceName);
                cursor = span.Offset + span.Length;
            }
            output.Append(source, cursor, source.Length - cursor);
            string candidate = output.ToString();
            var compiled = compiler.Compile(candidate, targetRegistry);
            if (!compiled.Success) return Reject("MM2-E-REFACTOR-RECOMPILE-FAILED");
            // Catalogs may be replaced concurrently by the application. Never
            // return an apparently safe edit made against an obsolete catalog.
            if (!oldCatalog.Revision.Equals(oldRegistry.Snapshot().Revision) ||
                !nextCatalog.Revision.Equals(targetRegistry.Snapshot().Revision))
                return Reject("MM2-E-REFACTOR-CATALOG-CHANGED");
            return new ExternalCommandRenameResult(candidate, compiled, positions.Count, null);
        }

        private static ExternalCommandRenameResult Reject(string code)
            => new ExternalCommandRenameResult(null, null, 0, code);

        private static CommandDescriptor? Find(CommandCatalog catalog, string providerId,
            string commandId, CommandKind kind)
            => catalog.Commands.FirstOrDefault(c => c.ProviderId == providerId &&
                c.CommandId == commandId && c.Kind == kind);

        private static bool SameContract(CommandDescriptor a, CommandDescriptor b)
        {
            if (a.ProviderVersion != b.ProviderVersion || a.Kind != b.Kind ||
                a.MinArgs != b.MinArgs || a.MaxArgs != b.MaxArgs ||
                a.ResultKind != b.ResultKind || a.HasEffects != b.HasEffects ||
                a.RequiresCleanup != b.RequiresCleanup ||
                a.RequiredHostInterface != b.RequiredHostInterface ||
                !a.Capabilities.SequenceEqual(b.Capabilities, StringComparer.Ordinal)) return false;
            if ((a.ArgumentTypes == null) != (b.ArgumentTypes == null)) return false;
            return a.ArgumentTypes == null || a.ArgumentTypes.SequenceEqual(b.ArgumentTypes!);
        }

        private static void Collect(BlockStatement block, CommandDescriptor target,
            List<SourceSpan> spans)
        {
            foreach (var statement in block.Statements) Collect(statement, target, spans);
        }

        private static void Collect(Statement statement, CommandDescriptor target,
            List<SourceSpan> spans)
        {
            switch (statement)
            {
                case BlockStatement block:
                    Collect(block, target, spans);
                    break;
                case ActionStatement action:
                    if (target.Kind == CommandKind.Action && action.Name == target.SourceName)
                        spans.Add(action.Span);
                    foreach (var argument in action.Arguments) Collect(argument, target, spans);
                    break;
                case ExitStatement exit:
                    if (target.Kind == CommandKind.Action && target.SourceName == "exit")
                        spans.Add(exit.Span);
                    foreach (var argument in exit.Arguments) Collect(argument, target, spans);
                    break;
                case VariableStatement variable:
                    Collect(variable.Value, target, spans);
                    break;
                case IndexedAssignmentStatement indexed:
                    foreach (var index in indexed.Indices) Collect(index, target, spans);
                    Collect(indexed.Value, target, spans);
                    break;
                case RunStatement run:
                    // `run name()` calls a user declaration, not an external action.
                    foreach (var argument in run.Call.Arguments) Collect(argument, target, spans);
                    break;
                case ReturnStatement ret when ret.Value != null:
                    Collect(ret.Value!, target, spans);
                    break;
                case TryStatement guarded:
                    Collect(guarded.TryBlock, target, spans);
                    if (guarded.CatchBlock != null) Collect(guarded.CatchBlock, target, spans);
                    if (guarded.FinallyBlock != null) Collect(guarded.FinallyBlock, target, spans);
                    break;
                case SwitchStatement selection:
                    Collect(selection.Selector, target, spans);
                    foreach (var clause in selection.Cases)
                    {
                        Collect(clause.Value, target, spans);
                        Collect(clause.Body, target, spans);
                    }
                    if (selection.DefaultBlock != null)
                        Collect(selection.DefaultBlock, target, spans);
                    break;
                case IfStatement branch:
                    Collect(branch.Condition, target, spans);
                    Collect(branch.ThenBlock, target, spans);
                    if (branch.ElseBranch != null) Collect(branch.ElseBranch, target, spans);
                    break;
                case LoopStatement loop:
                    Collect(loop.First, target, spans);
                    if (loop.Second != null) Collect(loop.Second, target, spans);
                    Collect(loop.Body, target, spans);
                    break;
            }
        }

        private static void Collect(Expression expression, CommandDescriptor target,
            List<SourceSpan> spans)
        {
            switch (expression)
            {
                case CallExpression call:
                    if (target.Kind == CommandKind.Function && call.Name == target.SourceName)
                        spans.Add(call.Span);
                    foreach (var argument in call.Arguments) Collect(argument, target, spans);
                    break;
                case ArrayExpression array:
                    foreach (var element in array.Elements) Collect(element, target, spans);
                    break;
                case DictionaryExpression dictionary:
                    foreach (var entry in dictionary.Entries) Collect(entry.Value, target, spans);
                    break;
                case IndexExpression indexed:
                    Collect(indexed.Target, target, spans);
                    Collect(indexed.Index, target, spans);
                    break;
                case UnaryExpression unary:
                    Collect(unary.Operand, target, spans);
                    break;
                case BinaryExpression binary:
                    Collect(binary.Left, target, spans);
                    Collect(binary.Right, target, spans);
                    break;
            }
        }
    }
}
