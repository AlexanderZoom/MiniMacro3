using System.Collections.Generic;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Reject invalid known operands even when the other operand is dynamic.
    /// Cross-operand compatibility is checked only when both types are known.
    /// </summary>
    internal static class BinaryOperatorValidation
    {
        internal static Diagnostic? Check(BinaryExpression expression, ExpressionTypeInference types,
            IReadOnlyDictionary<string, MacroValueKind?> variables)
        {
            var left = types.Infer(expression.Left, variables);
            var right = types.Infer(expression.Right, variables);
            string code = expression.Operator == "and" || expression.Operator == "or"
                ? "MM2-E-BOOL-TYPE" : "MM2-E-BINARY-TYPE";
            bool valid;
            switch (expression.Operator)
            {
                case "and":
                case "or":
                    valid = Allowed(left, MacroValueKind.Bool) && Allowed(right, MacroValueKind.Bool);
                    break;
                case "*":
                case "/":
                case "%":
                    valid = Allowed(left, MacroValueKind.Number) && Allowed(right, MacroValueKind.Number);
                    break;
                case "+":
                    valid = Allowed(left, MacroValueKind.Number, MacroValueKind.String, MacroValueKind.Duration)
                        && Allowed(right, MacroValueKind.Number, MacroValueKind.String, MacroValueKind.Duration)
                        && Compatible(left, right);
                    break;
                case "-":
                    valid = Allowed(left, MacroValueKind.Number, MacroValueKind.Duration)
                        && Allowed(right, MacroValueKind.Number, MacroValueKind.Duration)
                        && Compatible(left, right);
                    break;
                case "<":
                case "<=":
                case ">":
                case ">=":
                    valid = Allowed(left, MacroValueKind.Number, MacroValueKind.Duration)
                        && Allowed(right, MacroValueKind.Number, MacroValueKind.Duration)
                        && Compatible(left, right);
                    break;
                case "==":
                case "!=":
                    valid = Compatible(left, right);
                    break;
                default: return null;
            }
            return valid ? null : new Diagnostic(code,
                "Incompatible operands for '" + expression.Operator + "': " + left + " and " + right,
                expression.Span);
        }

        private static bool Allowed(MacroValueKind? actual, params MacroValueKind[] allowed)
        {
            if (!actual.HasValue) return true;
            foreach (var kind in allowed)
                if (actual.Value == kind) return true;
            return false;
        }

        private static bool Compatible(MacroValueKind? left, MacroValueKind? right)
            => !left.HasValue || !right.HasValue || left.Value == right.Value;
    }
}
