using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Static signatures of pure built-ins; dynamic values remain runtime-checked.</summary>
    internal static class BuiltinArgumentTypes
    {
        internal static bool TryGet(string name, out MacroValueKind kind)
        {
            switch (name)
            {
                case "number":
                case "lower":
                case "upper":
                case "trim":
                case "contains":
                case "replace":
                case "split":
                case "startswith":
                case "endswith":
                case "isnumber":
                case "isempty":
                case "regex_match":
                case "regex_extract":
                case "regex_replace":
                case "datetime":
                    kind = MacroValueKind.String;
                    return true;
                case "abs":
                case "round":
                case "min":
                case "max":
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
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_not":
                case "bit_shift_left":
                case "bit_shift_right":
                    kind = MacroValueKind.Number;
                    return true;
                default:
                    kind = default;
                    return false;
            }
        }
    }
}
