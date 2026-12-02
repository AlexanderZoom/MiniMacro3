using System;
using System.Collections.Generic;
using System.Linq;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    internal sealed class SemanticChecker
    {
        private readonly List<Diagnostic> _errors = new List<Diagnostic>();
        private readonly CommandCatalog _catalog;
        private readonly ExpressionTypeInference _types;
        private readonly bool _allowNextStageBuiltins;
        private readonly Dictionary<string, NamedBlock> _named = new Dictionary<string, NamedBlock>(StringComparer.Ordinal);
        private readonly HashSet<string> _functions = new HashSet<string>(StringComparer.Ordinal)
        { "text", "number", "abs", "min", "max", "round", "length", "lower", "upper", "trim", "contains", "random", "waituntil",
          "array_add", "array_insert", "array_remove", "array_clear", "array_contains", "array_indexof",
          "array_sort", "array_reverse", "array_slice", "dict_has", "dict_get", "dict_set",
          "dict_remove", "dict_keys", "dict_values", "dict_clear" };
        private readonly HashSet<string> _reserved = new HashSet<string>(StringComparer.Ordinal)
        { "macro", "proc", "local", "run", "return", "if", "else", "while", "repeat", "for", "in",
          "break", "continue", "true", "false",
          "and", "or", "not", "wait", "waituntil", "log" };
        internal SemanticChecker(CommandCatalog catalog, bool allowNextStageBuiltins)
        {
            _catalog = catalog;
            _types = new ExpressionTypeInference(catalog, allowNextStageBuiltins);
            _allowNextStageBuiltins = allowNextStageBuiltins;
        }
        internal IReadOnlyList<Diagnostic> Check(ScriptDocument document)
        {
            foreach (var block in document.Declarations)
            {
                if (DiagnosticBudgetExceeded) break;
                if (_named.ContainsKey(block.Name) || _functions.Contains(block.Name) || _reserved.Contains(block.Name)
                    || _catalog.TryGet(block.Name, out _))
                    Add(block.Span, "MM2-E-NAME-DUP", "Duplicate or reserved declaration: " + block.Name);
                else _named.Add(block.Name, block);
            }
            // Infer only provable return kinds before checking call-site contracts.
            ProcedureResultTypeAnalysis.Infer(_named, _types);
            foreach (var block in document.Declarations)
            {
                if (DiagnosticBudgetExceeded) break;
                CheckParameters(block);
            }
            if (!DiagnosticBudgetExceeded)
                CheckBlock(document.Script, new Dictionary<string, MacroValueKind?>(StringComparer.Ordinal), 0);
            foreach (var block in document.Declarations)
            {
                if (DiagnosticBudgetExceeded) break;
                var parameters = new Dictionary<string, MacroValueKind?>(StringComparer.Ordinal);
                foreach (var parameter in block.Parameters) parameters[parameter.Name] = null;
                CheckBlock(block.Body, parameters, 0);
            }
            return _errors;
        }
        private void CheckParameters(NamedBlock block)
        {
            bool optionalStarted = false;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in block.Parameters)
            {
                if (DiagnosticBudgetExceeded) break;
                if (!used.Add(p.Name)) Add(p.Span, "MM2-E-PARAM-DUP", "Duplicate parameter");
                if (IsUnavailableLocalName(p.Name))
                    Add(p.Span, "MM2-E-RESERVED", "Reserved or externally bound parameter name");
                if (p.DefaultValue != null)
                {
                    optionalStarted = true;
                    if (!ParameterDefaultIsConstant(p.DefaultValue))
                        Add(p.Span, "MM2-E-PARAM-DEFAULT", "Only literal numeric/string/bool/duration defaults are supported");
                }
                else if (optionalStarted) Add(p.Span, "MM2-E-PARAM-ORDER", "Required parameter follows optional");
            }
            if (block.Parameters.Count > 16) Add(block.Span, "MM2-E-ARGCOUNT", "Too many parameters");
        }
        private void CheckBlock(BlockStatement block, Dictionary<string, MacroValueKind?> inherited, int loops,
            HashSet<string>? inheritedReadOnly = null, HashSet<string>? inheritedConstants = null)
        {
            var variables = new Dictionary<string, MacroValueKind?>(inherited, StringComparer.Ordinal);
            var declaredHere = new HashSet<string>(StringComparer.Ordinal);
            var readOnly = inheritedReadOnly == null ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(inheritedReadOnly, StringComparer.Ordinal);
            var constants = inheritedConstants == null ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(inheritedConstants, StringComparer.Ordinal);
            foreach (var statement in block.Statements)
            {
                if (DiagnosticBudgetExceeded) break;
                if (statement is VariableStatement v)
                {
                    CheckExpression(v.Value, variables);
                    if (!v.Declare && v.AssignmentOperator != "="
                        && variables.ContainsKey(v.Name))
                    {
                        var combined = new BinaryExpression(v.Span,
                            new NameExpression(v.Span, v.Name),
                            v.AssignmentOperator.Substring(0, 1), v.Value);
                        var invalid = BinaryOperatorValidation.Check(combined, _types, variables);
                        if (invalid != null)
                            Add(invalid.Span, invalid.Code, invalid.Message);
                    }
                    var valueType = _types.InferAssignedValue(v, variables);
                    if (v.Declare)
                    {
                        if (IsUnavailableLocalName(v.Name))
                            Add(v.Span, "MM2-E-RESERVED", "Reserved or externally bound local name");
                        if (!declaredHere.Add(v.Name)) Add(v.Span, "MM2-E-NAME-DUP", "Duplicate local: " + v.Name);
                        variables[v.Name] = valueType;
                        if (v.ReadOnly)
                        {
                            readOnly.Add(v.Name);
                            constants.Add(v.Name);
                        }
                        else
                        {
                            readOnly.Remove(v.Name);
                            constants.Remove(v.Name);
                        }
                    }
                    else if (!variables.ContainsKey(v.Name)) Add(v.Span, "MM2-E-UNKNOWN", "Unknown variable: " + v.Name);
                    else
                    {
                        if (readOnly.Contains(v.Name))
                            Add(v.Span, constants.Contains(v.Name)
                                ? "MM2-E-READONLY" : "MM2-E-LOOP-READONLY",
                                constants.Contains(v.Name)
                                    ? "Cannot assign to const: " + v.Name
                                    : "Cannot assign to for-loop index: " + v.Name);
                        variables[v.Name] = valueType;
                    }
                }
                else if (statement is IndexedAssignmentStatement indexed)
                {
                    if (!variables.ContainsKey(indexed.Name))
                        Add(indexed.Span, "MM2-E-UNKNOWN", "Unknown variable: " + indexed.Name);
                    else
                    {
                        if (readOnly.Contains(indexed.Name))
                            Add(indexed.Span, constants.Contains(indexed.Name)
                                ? "MM2-E-READONLY" : "MM2-E-LOOP-READONLY",
                                constants.Contains(indexed.Name)
                                    ? "Cannot assign through const: " + indexed.Name
                                    : "Cannot assign through for-loop index: " + indexed.Name);
                        MacroValueKind? root = variables[indexed.Name];
                        if (root.HasValue && root.Value != MacroValueKind.Array
                            && root.Value != MacroValueKind.Dictionary)
                            Add(indexed.Span, "MM2-E-INDEX-TYPE",
                                "Indexed assignment requires an array or dictionary");
                        if (root == MacroValueKind.Array && indexed.Indices.Count > 0)
                            RequireType(indexed.Indices[0], MacroValueKind.Number, variables, "MM2-E-INDEX-TYPE");
                        if (root == MacroValueKind.Dictionary && indexed.Indices.Count > 0)
                            RequireType(indexed.Indices[0], MacroValueKind.String, variables, "MM2-E-INDEX-TYPE");
                    }
                    foreach (var index in indexed.Indices) CheckExpression(index, variables);
                    CheckExpression(indexed.Value, variables);
                }
                else CheckStatement(statement, variables, loops, readOnly, constants);
            }
        }
        private void CheckStatement(Statement statement, Dictionary<string, MacroValueKind?> variables, int loops,
            HashSet<string> readOnly, HashSet<string> constants)
        {
            if (DiagnosticBudgetExceeded) return;
            if (statement is ActionStatement a)
            {
                if (a.Name == "wait" || a.Name == "log")
                {
                    if (a.Arguments.Count != 1) Add(a.Span, "MM2-E-ARGCOUNT", "Expected one argument");
                    if (a.Name == "wait" && a.Arguments.Count == 1)
                        RequireWaitType(a.Arguments[0], variables);
                }
                else if (_catalog.TryGet(a.Name, out var cmd))
                {
                    if (cmd.Kind != CommandKind.Action)
                        Add(a.Span, "MM2-E-CALL-KIND",
                            "Function '" + a.Name +
                            "' returns a value and cannot be used as an action; " +
                            "use it in an expression or assign its result");
                    else
                        CheckCommandSignature(a.Span, a.Arguments, cmd, variables);
                }
                else if (_functions.Contains(a.Name) || IsAvailableExtensionBuiltin(a.Name))
                    Add(a.Span, "MM2-E-CALL-KIND",
                        "Function '" + a.Name +
                        "' returns a value and cannot be used as an action; " +
                        "use it in an expression or assign its result");
                else if (_named.ContainsKey(a.Name))
                    Add(a.Span, "MM2-E-CALL-KIND",
                        "Macro/procedure '" + a.Name +
                        "' cannot be invoked as an action; use run " + a.Name + "(...)");
                else
                    Add(a.Span, "MM2-E-UNKNOWN-COMMAND", "Unknown action: " + a.Name);
                foreach (var arg in a.Arguments) CheckExpression(arg, variables);
            }
            else if (statement is ExitStatement exit)
            {
                if (_types.IsBuiltInExit())
                    CheckArity(exit.Span, exit.Arguments.Count, 0, 0);
                else if (!_catalog.TryGet("exit", out var command)
                    || command.Kind != CommandKind.Action)
                    Add(exit.Span, "MM2-E-UNKNOWN-COMMAND", "Unknown action: exit");
                else
                    CheckCommandSignature(exit.Span, exit.Arguments, command, variables);
                foreach (var arg in exit.Arguments) CheckExpression(arg, variables);
            }
            else if (statement is RunStatement r)
            {
                if (_named.TryGetValue(r.Call.Name, out var target))
                    CheckArity(r.Span, r.Call.Arguments.Count,
                        target.Parameters.Count(p => p.DefaultValue == null), target.Parameters.Count);
                else if (_functions.Contains(r.Call.Name) ||
                    IsAvailableExtensionBuiltin(r.Call.Name) ||
                    _catalog.TryGet(r.Call.Name, out _))
                    Add(r.Span, "MM2-E-CALL-KIND",
                        "run requires a macro/procedure; '" + r.Call.Name +
                        "' is a function or external command");
                else
                    Add(r.Span, "MM2-E-UNKNOWN-MACRO",
                        "Unknown macro/procedure: " + r.Call.Name);
                foreach (var arg in r.Call.Arguments) CheckExpression(arg, variables);
            }
            else if (statement is ReturnStatement ret)
            {
                if (ret.Value != null) CheckExpression(ret.Value, variables);
            }
            else if (statement is TryStatement guarded)
            {
                CheckBlock(guarded.TryBlock, variables, loops, readOnly, constants);
                if (guarded.CatchBlock != null)
                {
                    var catchVariables = new Dictionary<string, MacroValueKind?>(
                        variables, StringComparer.Ordinal);
                    if (guarded.CatchCodeName != null)
                    {
                        if (guarded.CatchCodeName == guarded.CatchMessageName)
                            Add(guarded.Span, "MM2-E-NAME-DUP",
                                "Catch error variables must have different names");
                        if (IsUnavailableLocalName(guarded.CatchCodeName))
                            Add(guarded.Span, "MM2-E-RESERVED",
                                "Reserved or externally bound catch variable name");
                        if (IsUnavailableLocalName(guarded.CatchMessageName!))
                            Add(guarded.Span, "MM2-E-RESERVED",
                                "Reserved or externally bound catch variable name");
                        catchVariables[guarded.CatchCodeName] = MacroValueKind.String;
                        catchVariables[guarded.CatchMessageName!] = MacroValueKind.String;
                    }
                    var catchReadOnly = new HashSet<string>(readOnly, StringComparer.Ordinal);
                    var catchConstants = new HashSet<string>(constants, StringComparer.Ordinal);
                    if (guarded.CatchCodeName != null)
                    {
                        catchReadOnly.Remove(guarded.CatchCodeName);
                        catchReadOnly.Remove(guarded.CatchMessageName!);
                        catchConstants.Remove(guarded.CatchCodeName);
                        catchConstants.Remove(guarded.CatchMessageName!);
                    }
                    CheckBlock(guarded.CatchBlock, catchVariables, loops,
                        catchReadOnly, catchConstants);
                }
                if (guarded.FinallyBlock != null)
                    CheckBlock(guarded.FinallyBlock, variables, loops, readOnly, constants);
                AssignmentAnalysis.Invalidate(guarded, variables);
            }
            else if (statement is SwitchStatement selection)
            {
                CheckExpression(selection.Selector, variables);
                var selectorKind = _types.Infer(selection.Selector, variables);
                foreach (var clause in selection.Cases)
                {
                    CheckExpression(clause.Value, variables);
                    var caseKind = _types.Infer(clause.Value, variables);
                    if (selectorKind.HasValue && caseKind.HasValue
                        && selectorKind.Value != caseKind.Value)
                        Add(clause.Value.Span, "MM2-E-BINARY-TYPE",
                            "Switch case type must match selector type");
                    CheckBlock(clause.Body, variables, loops, readOnly, constants);
                }
                if (selection.DefaultBlock != null)
                    CheckBlock(selection.DefaultBlock, variables, loops, readOnly, constants);
                AssignmentAnalysis.Invalidate(selection, variables);
            }
            else if (statement is IfStatement i)
            {
                CheckExpression(i.Condition, variables);
                RequireType(i.Condition, MacroValueKind.Bool, variables, "MM2-E-CONDITION-TYPE");
                CheckBlock(i.ThenBlock, variables, loops, readOnly, constants);
                if (i.ElseBranch is BlockStatement b)
                    CheckBlock(b, variables, loops, readOnly, constants);
                else if (i.ElseBranch != null) CheckStatement(i.ElseBranch,
                    new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal),
                    loops, readOnly, constants);
                ControlFlowTypeJoin.ApplyIf(i, variables, _types);
            }
            else if (statement is LoopStatement loop)
            {
                CheckExpression(loop.First, variables);
                if (loop.Second != null) CheckExpression(loop.Second, variables);
                RequireType(loop.First, loop.Kind == "while" ? MacroValueKind.Bool
                    : loop.Kind == "foreach" ? MacroValueKind.Array : MacroValueKind.Number,
                    variables, "MM2-E-LOOP-TYPE");
                if (loop.Second != null)
                    RequireType(loop.Second, MacroValueKind.Number, variables, "MM2-E-LOOP-TYPE");
                if (!StaticFlowFacts.NeverEntersLoop(loop))
                    AssignmentAnalysis.Invalidate(loop, variables);
                var child = new Dictionary<string, MacroValueKind?>(variables, StringComparer.Ordinal);
                if (loop.Variable != null)
                {
                    if (IsUnavailableLocalName(loop.Variable))
                        Add(loop.Span, "MM2-E-RESERVED", "Reserved or externally bound for-variable name");
                    child[loop.Variable] = loop.Kind == "foreach" ? null : MacroValueKind.Number;
                }
                var childReadOnly = new HashSet<string>(readOnly, StringComparer.Ordinal);
                var childConstants = new HashSet<string>(constants, StringComparer.Ordinal);
                if (loop.Variable != null)
                {
                    childReadOnly.Add(loop.Variable);
                    childConstants.Remove(loop.Variable);
                }
                CheckBlock(loop.Body, child, loops + 1, childReadOnly, childConstants);
            }
            else if (statement is JumpStatement jump && loops == 0)
                Add(jump.Span, "MM2-E-LOOP", "break/continue outside loop");
        }
        private void CheckExpression(Expression expression, Dictionary<string, MacroValueKind?> variables)
        {
            if (DiagnosticBudgetExceeded) return;
            if (expression is NameExpression name && !variables.ContainsKey(name.Name))
                Add(name.Span, "MM2-E-UNKNOWN", "Unknown variable: " + name.Name);
            else if (expression is ArrayExpression array)
            {
                foreach (var element in array.Elements) CheckExpression(element, variables);
            }
            else if (expression is DictionaryExpression dictionary)
            {
                foreach (var entry in dictionary.Entries) CheckExpression(entry.Value, variables);
            }
            else if (expression is IndexExpression indexed)
            {
                CheckExpression(indexed.Target, variables);
                CheckExpression(indexed.Index, variables);
                var targetKind = _types.Infer(indexed.Target, variables);
                if (targetKind == MacroValueKind.Array)
                    RequireType(indexed.Index, MacroValueKind.Number, variables, "MM2-E-INDEX-TYPE");
                else if (targetKind == MacroValueKind.Dictionary)
                    RequireType(indexed.Index, MacroValueKind.String, variables, "MM2-E-INDEX-TYPE");
                else if (targetKind.HasValue)
                    Add(indexed.Target.Span, "MM2-E-INDEX-TYPE",
                        "Indexed value must be an Array or Dictionary");
            }
            else if (expression is BinaryExpression b)
            {
                CheckExpression(b.Left, variables); CheckExpression(b.Right, variables);
                var invalid = BinaryOperatorValidation.Check(b, _types, variables);
                if (invalid != null) Add(invalid.Span, invalid.Code, invalid.Message);
            }
            else if (expression is UnaryExpression u)
            {
                CheckExpression(u.Operand, variables);
                RequireType(u.Operand, u.Operator == "not" ? MacroValueKind.Bool : MacroValueKind.Number,
                    variables, "MM2-E-UNARY-TYPE");
            }
            else if (expression is CallExpression call)
            {
                bool extensionBuiltin = IsAvailableExtensionBuiltin(call.Name)
                    && (!_catalog.TryGet(call.Name, out var extensionCommand)
                        || extensionCommand.Kind != CommandKind.Function);
                bool selectedBuiltin = false;
                if (_named.TryGetValue(call.Name, out var proc))
                {
                    bool builtInExit = _types.IsBuiltInExit();
                    if (!ReachableValueReturnAnalysis.HasValueReturn(proc.Body, builtInExit)
                        && !GuaranteedReturnAnalysis.AlwaysExitsRun(proc.Body, builtInExit))
                        Add(call.Span, "MM2-E-NOVALUE", "Procedure has no value-returning path: " + call.Name);
                    CheckArity(call.Span, call.Arguments.Count,
                        proc.Parameters.Count(p => p.DefaultValue == null), proc.Parameters.Count);
                }
                else if (_functions.Contains(call.Name))
                {
                    selectedBuiltin = true;
                    if (call.Name == "round")
                        CheckArity(call.Span, call.Arguments.Count, 1, 2);
                    else
                    {
                        int expected = call.Name == "waituntil" ? 2
                            : call.Name == "array_insert" || call.Name == "array_slice"
                              || call.Name == "dict_get" || call.Name == "dict_set" ? 3
                            : call.Name == "min" || call.Name == "max" || call.Name == "contains"
                              || call.Name == "random" || call.Name == "array_add"
                              || call.Name == "array_remove" || call.Name == "array_contains"
                              || call.Name == "array_indexof" || call.Name == "dict_has"
                              || call.Name == "dict_remove" ? 2 : 1;
                        CheckArity(call.Span, call.Arguments.Count, expected,
                            call.Name == "waituntil" ? 3 : expected);
                    }
                }
                else if (extensionBuiltin)
                {
                    selectedBuiltin = true;
                    BuiltinFunctions.ArgumentRange(call.Name, out int minArgs, out int maxArgs);
                    CheckArity(call.Span, call.Arguments.Count, minArgs, maxArgs);
                }
                else if (_catalog.TryGet(call.Name, out var cmd))
                {
                    if (cmd.Kind != CommandKind.Function)
                        Add(call.Span, "MM2-E-CALL-KIND",
                            "Action '" + call.Name +
                            "' does not return a value and cannot be used as an expression; " +
                            "invoke it as a statement");
                    else
                        CheckCommandSignature(call.Span, call.Arguments, cmd, variables);
                }
                else if (call.Name == "wait" || call.Name == "log" ||
                    call.Name == "exit" && _types.IsBuiltInExit())
                    Add(call.Span, "MM2-E-CALL-KIND",
                        "Action '" + call.Name +
                        "' does not return a value and cannot be used as an expression; " +
                        "invoke it as a statement");
                else
                    Add(call.Span, "MM2-E-UNKNOWN-FUNCTION",
                        "Unknown function: " + call.Name);
                foreach (var arg in call.Arguments) CheckExpression(arg, variables);
                if (selectedBuiltin)
                {
                    for (int i = 0; i < call.Arguments.Count; i++)
                    {
                        if (BuiltinArgumentTypes.TryGet(call.Name, out var required))
                            RequireType(call.Arguments[i], required, variables, "MM2-E-BUILTIN-TYPE");
                    }
                    CheckCollectionBuiltinTypes(call, variables);
                }
                if (call.Name == "waituntil")
                {
                    if (call.Arguments.Count > 0)
                        RequireType(call.Arguments[0], MacroValueKind.Bool, variables, "MM2-E-WAITUNTIL-TYPE");
                    for (int i = 1; i < call.Arguments.Count && i < 3; i++)
                        RequireType(call.Arguments[i], MacroValueKind.Duration, variables, "MM2-E-WAITUNTIL-TYPE");
                }
            }
        }
        private void CheckCollectionBuiltinTypes(CallExpression call,
            Dictionary<string, MacroValueKind?> variables)
        {
            if (call.Name == "join" && call.Arguments.Count > 0)
            {
                RequireType(call.Arguments[0], MacroValueKind.Array, variables,
                    "MM2-E-BUILTIN-TYPE");
                if (call.Arguments.Count > 1)
                    RequireType(call.Arguments[1], MacroValueKind.String, variables,
                        "MM2-E-BUILTIN-TYPE");
                return;
            }
            if (call.Name == "format" && call.Arguments.Count > 0)
            {
                RequireType(call.Arguments[0], MacroValueKind.String, variables,
                    "MM2-E-BUILTIN-TYPE");
                return;
            }
            if (call.Name == "length" && call.Arguments.Count > 0)
            {
                var kind = _types.Infer(call.Arguments[0], variables);
                if (kind.HasValue && kind.Value != MacroValueKind.String
                    && kind.Value != MacroValueKind.Array && kind.Value != MacroValueKind.Dictionary)
                    Add(call.Arguments[0].Span, "MM2-E-BUILTIN-TYPE",
                        "length expects String, Array or Dictionary");
                return;
            }
            bool arrayFunction = call.Name == "array_add" || call.Name == "array_insert"
                || call.Name == "array_remove" || call.Name == "array_clear"
                || call.Name == "array_contains" || call.Name == "array_indexof"
                || call.Name == "array_sort" || call.Name == "array_reverse"
                || call.Name == "array_slice";
            if (arrayFunction && call.Arguments.Count > 0)
            {
                RequireType(call.Arguments[0], MacroValueKind.Array, variables, "MM2-E-BUILTIN-TYPE");
                if ((call.Name == "array_insert" || call.Name == "array_remove" || call.Name == "array_slice")
                    && call.Arguments.Count > 1)
                    RequireType(call.Arguments[1], MacroValueKind.Number, variables, "MM2-E-BUILTIN-TYPE");
                if (call.Name == "array_slice" && call.Arguments.Count > 2)
                    RequireType(call.Arguments[2], MacroValueKind.Number, variables, "MM2-E-BUILTIN-TYPE");
            }

            bool dictionaryFunction = call.Name == "dict_has" || call.Name == "dict_get"
                || call.Name == "dict_set" || call.Name == "dict_remove"
                || call.Name == "dict_keys" || call.Name == "dict_values"
                || call.Name == "dict_clear";
            if (!dictionaryFunction || call.Arguments.Count == 0) return;
            RequireType(call.Arguments[0], MacroValueKind.Dictionary, variables, "MM2-E-BUILTIN-TYPE");
            if ((call.Name == "dict_has" || call.Name == "dict_get" || call.Name == "dict_set"
                || call.Name == "dict_remove") && call.Arguments.Count > 1)
                RequireType(call.Arguments[1], MacroValueKind.String, variables, "MM2-E-BUILTIN-TYPE");
        }

        private static bool ParameterDefaultIsConstant(Expression value)
            => value is LiteralExpression || value is UnaryExpression unary
                && unary.Operator == "-" && unary.Operand is LiteralExpression literal
                && literal.Value is double;

        private void RequireWaitType(Expression expression,
            Dictionary<string, MacroValueKind?> variables)
        {
            MacroValueKind? actual = _types.Infer(expression, variables);
            if (!actual.HasValue) return;
            if (actual.Value == MacroValueKind.String)
            {
                if (expression is LiteralExpression literal &&
                    literal.Value is string text &&
                    !DurationLiteralParser.TryParseText(text, out _))
                    Add(expression.Span, "MM2-E-WAIT",
                        "Invalid wait duration text; expected number followed by ms, s or min");
                return;
            }
            if (actual.Value != MacroValueKind.Duration &&
                actual.Value != MacroValueKind.Number)
                Add(expression.Span, "MM2-E-WAIT-TYPE",
                    "Expected Duration, duration String or Number milliseconds, got " + actual.Value);
        }

        private void RequireType(Expression expression, MacroValueKind expected,
            Dictionary<string, MacroValueKind?> variables, string code)
        {
            var actual = _types.Infer(expression, variables);
            if (actual.HasValue && actual.Value != expected)
                Add(expression.Span, code, "Expected " + expected + ", got " + actual.Value);
        }
        private void CheckCommandSignature(SourceSpan span, IReadOnlyList<Expression> args,
            CommandDescriptor command, Dictionary<string, MacroValueKind?> variables)
        {
            CheckArity(span, args.Count, command.MinArgs, command.MaxArgs);
            if (command.ArgumentTypes == null) return;
            for (int i = 0; i < args.Count && i < command.ArgumentTypes.Count; i++)
            {
                MacroValueKind? actual = _types.Infer(args[i], variables);
                if (actual.HasValue && actual.Value != command.ArgumentTypes[i])
                    Add(args[i].Span, "MM2-E-ARGTYPE",
                        "Invalid argument type for " + command.SourceName +
                        " at position " + (i + 1) + ": expected " +
                        command.ArgumentTypes[i] + ", got " + actual.Value);
            }
        }
        private bool IsAvailableExtensionBuiltin(string name)
            => BuiltinFunctions.IsExtensionBuiltin(name)
                && (_allowNextStageBuiltins || !IsNextStageBuiltin(name));

        internal static bool IsNextStageBuiltin(string name)
        {
            switch (name)
            {
                case "type_of":
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_not":
                case "bit_shift_left":
                case "bit_shift_right":
                    return true;
                default:
                    return false;
            }
        }

        private bool IsUnavailableLocalName(string name)
            => _reserved.Contains(name) || _functions.Contains(name) || _named.ContainsKey(name)
                || _catalog.TryGet(name, out _);

        private void CheckArity(SourceSpan span, int got, int min, int max)
        {
            if (got < min || got > max) Add(span, "MM2-E-ARGCOUNT", $"Expected {min}..{max} args, got {got}");
        }
        private bool DiagnosticBudgetExceeded => _errors.Count > SyntaxResourceLimits.MaxDiagnostics;

        private void Add(SourceSpan span, string code, string message)
        {
            if (_errors.Count < SyntaxResourceLimits.MaxDiagnostics)
                _errors.Add(new Diagnostic(code, message, span));
            else if (_errors.Count == SyntaxResourceLimits.MaxDiagnostics)
                _errors.Add(new Diagnostic("MM2-E-DIAGNOSTIC-BUDGET",
                    "Too many semantic diagnostics", span));
        }
    }
}
