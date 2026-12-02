using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Conservative static types; unknown values are validated at invocation.</summary>
    internal sealed class ExpressionTypeInference
    {
        private readonly CommandCatalog _catalog;
        private readonly bool _allowNextStageBuiltins;
        private IReadOnlyDictionary<string, MacroValueKind?>? _procedureResults;

        internal ExpressionTypeInference(CommandCatalog catalog)
            : this(catalog, true) { }

        internal ExpressionTypeInference(CommandCatalog catalog, bool allowNextStageBuiltins)
        {
            _catalog = catalog;
            _allowNextStageBuiltins = allowNextStageBuiltins;
        }

        internal void SetProcedureResults(IReadOnlyDictionary<string, MacroValueKind?> results)
            => _procedureResults = results;

        internal MacroValueKind? InferAssignedValue(VariableStatement statement,
            IReadOnlyDictionary<string, MacroValueKind?> variables)
        {
            if (statement.AssignmentOperator == "=")
                return Infer(statement.Value, variables);
            var combined = new BinaryExpression(statement.Span,
                new NameExpression(statement.Span, statement.Name),
                statement.AssignmentOperator.Substring(0, 1), statement.Value);
            return Infer(combined, variables);
        }

        internal bool IsBuiltInExit()
            => !_catalog.TryGet("exit", out var descriptor)
                || descriptor.Kind != CommandKind.Action;

        internal MacroValueKind? Infer(Expression expression, IReadOnlyDictionary<string, MacroValueKind?> variables)
        {
            if (expression is LiteralExpression literal) return LiteralType(literal.Value);
            if (expression is ArrayExpression) return MacroValueKind.Array;
            if (expression is DictionaryExpression) return MacroValueKind.Dictionary;
            if (expression is IndexExpression) return null;
            if (expression is NameExpression name)
                return variables.TryGetValue(name.Name, out var kind) ? kind : null;
            if (expression is UnaryExpression unary)
                return unary.Operator == "not" ? MacroValueKind.Bool : MacroValueKind.Number;
            if (expression is BinaryExpression binary) return BinaryType(binary, variables);
            if (expression is CallExpression call) return CallType(call.Name);
            return null;
        }

        private static MacroValueKind? LiteralType(object value)
        {
            if (value is string) return MacroValueKind.String;
            if (value is double) return MacroValueKind.Number;
            if (value is bool) return MacroValueKind.Bool;
            if (value is TimeSpan) return MacroValueKind.Duration;
            return null;
        }

        private MacroValueKind? BinaryType(BinaryExpression expression,
            IReadOnlyDictionary<string, MacroValueKind?> variables)
        {
            switch (expression.Operator)
            {
                case "and":
                case "or":
                case "==":
                case "!=":
                case "<":
                case "<=":
                case ">":
                case ">=": return MacroValueKind.Bool;
                case "+":
                    var left = Infer(expression.Left, variables);
                    var right = Infer(expression.Right, variables);
                    if (left == MacroValueKind.String && right == MacroValueKind.String)
                        return MacroValueKind.String;
                    if (left == MacroValueKind.Duration && right == MacroValueKind.Duration)
                        return MacroValueKind.Duration;
                    return left == MacroValueKind.Number && right == MacroValueKind.Number
                        ? MacroValueKind.Number : null;
                case "-":
                    if (Infer(expression.Left, variables) == MacroValueKind.Duration && Infer(expression.Right, variables) == MacroValueKind.Duration)
                        return MacroValueKind.Duration;
                    return Infer(expression.Left, variables) == MacroValueKind.Number && Infer(expression.Right, variables) == MacroValueKind.Number
                        ? MacroValueKind.Number : null;
                case "*": case "/": case "%": return MacroValueKind.Number;
                default: return null;
            }
        }

        private MacroValueKind? CallType(string name)
        {
            if (_procedureResults != null && _procedureResults.TryGetValue(name, out var result))
                return result;
            if (_catalog.TryGet(name, out var descriptor) && descriptor.Kind == CommandKind.Function)
                return descriptor.ResultKind;
            if (!_allowNextStageBuiltins && SemanticChecker.IsNextStageBuiltin(name))
                return null;
            switch (name)
            {
                case "text":
                case "lower":
                case "upper":
                case "trim":
                case "replace":
                case "join":
                case "format":
                case "regex_extract":
                case "regex_replace":
                case "datetime":
                case "type_of":
                    return MacroValueKind.String;
                case "abs":
                case "number":
                case "min":
                case "max":
                case "round":
                case "length":
                case "random":
                case "floor":
                case "ceil":
                case "clamp":
                case "sqrt":
                case "pow":
                case "sin":
                case "cos":
                case "atan2":
                case "distance":
                case "randomfloat":
                case "sign":
                case "ticks":
                case "hour":
                case "minute":
                case "second":
                case "day":
                case "month":
                case "year":
                case "weekday":
                case "array_indexof":
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_not":
                case "bit_shift_left":
                case "bit_shift_right":
                    return MacroValueKind.Number;
                case "contains":
                case "waituntil":
                case "array_contains":
                case "dict_has":
                case "startswith":
                case "endswith":
                case "isnumber":
                case "isempty":
                case "regex_match":
                    return MacroValueKind.Bool;
                case "array_add":
                case "array_insert":
                case "array_remove":
                case "array_clear":
                case "array_sort":
                case "array_reverse":
                case "array_slice":
                case "dict_keys":
                case "dict_values":
                case "split": return MacroValueKind.Array;
                case "dict_set":
                case "dict_remove":
                case "dict_clear": return MacroValueKind.Dictionary;
                case "dict_get": return null;
                default: return null;
            }
        }
    }
}
