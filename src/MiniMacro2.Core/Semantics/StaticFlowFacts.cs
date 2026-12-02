using System;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Conservative flow facts; dynamic expressions are never executed.</summary>
    internal static class StaticFlowFacts
    {
        private const int MaxProofDepth = 64;

        internal static bool TryBoolean(Expression expression, out bool value)
            => TryBoolean(expression, 0, out value);

        private static bool TryBoolean(Expression expression, int depth, out bool value)
        {
            value = false;
            if (depth >= MaxProofDepth) return false;
            if (expression is UnaryExpression unary && unary.Operator == "not"
                && TryBoolean(unary.Operand, depth + 1, out bool operand))
            {
                value = !operand;
                return true;
            }
            if (expression is BinaryExpression binary
                && (binary.Operator == "and" || binary.Operator == "or"))
            {
                bool leftKnown = TryBoolean(binary.Left, depth + 1, out bool left);
                if (leftKnown && (binary.Operator == "and" && !left || binary.Operator == "or" && left))
                {
                    value = left;
                    return true;
                }
                bool rightKnown = TryBoolean(binary.Right, depth + 1, out bool right);
                if (rightKnown && (binary.Operator == "and" && !right || binary.Operator == "or" && right))
                {
                    value = right;
                    return true;
                }
                if (leftKnown && rightKnown)
                {
                    value = right;
                    return true;
                }
                return false;
            }
            return StaticConstantValues.TryBoolean(expression, out value);
        }

        internal static bool NeverEntersLoop(LoopStatement loop)
        {
            if (loop.Kind == "while" && TryBoolean(loop.First, out bool test)) return !test;
            if (loop.Kind == "repeat" && StaticConstantValues.TryNumber(loop.First, out double count))
                return count == 0;
            if (loop.Kind == "foreach" && loop.First is ArrayExpression array)
                return array.Elements.Count == 0;
            return loop.Kind == "for" && StaticConstantValues.TryNumber(loop.First, out double start)
                && loop.Second != null && StaticConstantValues.TryNumber(loop.Second, out double end)
                && start > end;
        }
        /// <summary>
        /// Proof that a loop enters at least once with runtime-valid constant
        /// bounds. Unknown, invalid and faulting expressions are never assumed
        /// to enter. This uses the same bounded, side-effect-free constant
        /// evaluator as all other static flow decisions.
        /// </summary>
        internal static bool EntersLoopAtLeastOnce(LoopStatement loop)
        {
            if (loop.Kind == "while")
                return TryBoolean(loop.First, out bool truth) && truth;
            if (loop.Kind == "repeat")
                return TryLoopInteger(loop.First, allowNegative: false, out long count) && count > 0;
            if (loop.Kind == "foreach" && loop.First is ArrayExpression array)
                return array.Elements.Count > 0;
            return loop.Kind == "for" && loop.Second != null
                && TryLoopInteger(loop.First, allowNegative: true, out long start)
                && TryLoopInteger(loop.Second, allowNegative: true, out long end)
                && start <= end;
        }

        private static bool TryLoopInteger(Expression expression, bool allowNegative, out long value)
        {
            value = 0;
            if (!StaticConstantValues.TryNumber(expression, out double number)
                || number != Math.Truncate(number) || Math.Abs(number) > 1_000_000
                || !allowNegative && number < 0)
                return false;
            value = (long)number;
            return true;
        }
    }
}
