using System;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal static class ValueOperations
    {
        internal static MacroValue ApplyBinary(string op, MacroValue left, MacroValue right, SourceSpan span)
        {
            try
            {
                if (op == "==" || op == "!=")
                {
                    if (left.Kind != right.Kind) throw new InvalidOperationException("Mismatched equality types");
                    bool equal = left.Kind == MacroValueKind.Array || left.Kind == MacroValueKind.Dictionary
                        ? CollectionValueOperations.StructuralEquals(left, right)
                        : Equals(left.Data, right.Data);
                    return MacroValue.From(op == "==" ? equal : !equal);
                }
                if (left.Kind == MacroValueKind.Duration && right.Kind == MacroValueKind.Duration)
                    return DurationOperation(op, left.AsDuration(), right.AsDuration());
                if (left.Kind == MacroValueKind.String && right.Kind == MacroValueKind.String && op == "+")
                    return MacroValue.From(left.AsString() + right.AsString());
                double a = left.AsNumber(), b = right.AsNumber();
                switch (op)
                {
                    case "+": return MacroValue.From(a + b);
                    case "-": return MacroValue.From(a - b);
                    case "*": return MacroValue.From(a * b);
                    case "/": if (b == 0) throw new DivideByZeroException(); return MacroValue.From(a / b);
                    case "%": if (b == 0) throw new DivideByZeroException(); return MacroValue.From(a % b);
                    case "<": return MacroValue.From(a < b);
                    case "<=": return MacroValue.From(a <= b);
                    case ">": return MacroValue.From(a > b);
                    case ">=": return MacroValue.From(a >= b);
                    default: throw new InvalidOperationException("Unknown operator");
                }
            }
            catch (Exception ex) { throw new MacroFault("MM2-E-TYPE", "Invalid operands for " + op, span, ex); }
        }
        private static MacroValue DurationOperation(string op, TimeSpan a, TimeSpan b)
        {
            switch (op)
            {
                case "+": return MacroValue.From(a + b);
                case "-":
                    var result = a - b;
                    if (result < TimeSpan.Zero) throw new ArithmeticException("Negative duration");
                    return MacroValue.From(result);
                case "<": return MacroValue.From(a < b);
                case "<=": return MacroValue.From(a <= b);
                case ">": return MacroValue.From(a > b);
                case ">=": return MacroValue.From(a >= b);
                default: throw new InvalidOperationException("Unsupported duration operation");
            }
        }
    }
}
