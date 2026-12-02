using System;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>
    /// Bounded evaluation of literal-only, side-effect-free expressions for flow proofs.
    /// Never calls user procedures, host functions or the runtime execution session.
    /// Failure to prove a value is not a compile-time diagnostic.
    /// </summary>
    internal static class StaticConstantValues
    {
        private const int MaxDepth = 64;

        internal static bool TryNumber(Expression expression, out double number)
        {
            if (TryValue(expression, 0, out var value) && value.Kind == MacroValueKind.Number)
            {
                number = value.AsNumber();
                return true;
            }
            number = 0;
            return false;
        }

        internal static bool TryBoolean(Expression expression, out bool boolean)
        {
            if (TryValue(expression, 0, out var value) && value.Kind == MacroValueKind.Bool)
            {
                boolean = value.AsBool();
                return true;
            }
            boolean = false;
            return false;
        }

        private static bool TryValue(Expression expression, int depth, out MacroValue value)
        {
            value = MacroValue.Unit;
            if (depth >= MaxDepth) return false;
            try
            {
                if (expression is LiteralExpression literal)
                {
                    value = MacroValue.Of(literal.Value);
                    return true;
                }
                if (expression is UnaryExpression unary && TryValue(unary.Operand, depth + 1, out var operand))
                    return TryUnary(unary, operand, out value);
                if (expression is BinaryExpression binary)
                    return TryBinary(binary, depth + 1, out value);
            }
            // A failed arithmetic operation must remain unknown: runtime would fault,
            // not evaluate a branch or loop body. Never mask the compiler's diagnostics.
            catch (MacroFault) { return false; }
            catch (ArithmeticException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            return false;
        }

        private static bool TryUnary(UnaryExpression unary, MacroValue operand, out MacroValue value)
        {
            value = MacroValue.Unit;
            if (unary.Operator == "not" && operand.Kind == MacroValueKind.Bool)
                value = MacroValue.From(!operand.AsBool());
            else if (unary.Operator == "-" && operand.Kind == MacroValueKind.Number)
                value = MacroValue.From(-operand.AsNumber());
            return value.Kind != MacroValueKind.Unit;
        }

        private static bool TryBinary(BinaryExpression binary, int depth, out MacroValue value)
        {
            value = MacroValue.Unit;
            if (!TryValue(binary.Left, depth, out var left)) return false;
            if (binary.Operator == "and" || binary.Operator == "or")
            {
                if (left.Kind != MacroValueKind.Bool) return false;
                bool leftBool = left.AsBool();
                if (binary.Operator == "and" && !leftBool || binary.Operator == "or" && leftBool)
                {
                    value = MacroValue.From(leftBool);
                    return true;
                }
                if (!TryValue(binary.Right, depth, out var right) || right.Kind != MacroValueKind.Bool)
                    return false;
                value = MacroValue.From(right.AsBool());
                return true;
            }
            if (!TryValue(binary.Right, depth, out var rhs)) return false;
            // String concatenation can grow without a runtime budget. Do not
            // materialize it during preflight; equality of literals is safe.
            if (binary.Operator == "+" && left.Kind == MacroValueKind.String) return false;
            value = ValueOperations.ApplyBinary(binary.Operator, left, rhs, binary.Span);
            return value.Kind != MacroValueKind.Unit;
        }
    }
}
