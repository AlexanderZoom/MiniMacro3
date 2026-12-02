using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal static class BuiltinFunctions
    {
        internal static bool IsBuiltin(string name)
        {
            switch (name)
            {
                case "text":
                case "number":
                case "abs":
                case "min":
                case "max":
                case "round":
                case "length":
                case "lower":
                case "upper":
                case "trim":
                case "contains":
                case "random":
                case "array_add":
                case "array_insert":
                case "array_remove":
                case "array_clear":
                case "array_contains":
                case "array_indexof":
                case "array_sort":
                case "array_reverse":
                case "array_slice":
                case "dict_has":
                case "dict_get":
                case "dict_set":
                case "dict_remove":
                case "dict_keys":
                case "dict_values":
                case "dict_clear":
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
                case "replace":
                case "split":
                case "join":
                case "startswith":
                case "endswith":
                case "isnumber":
                case "isempty":
                case "format":
                case "regex_match":
                case "regex_extract":
                case "regex_replace":
                case "ticks":
                case "hour":
                case "minute":
                case "second":
                case "day":
                case "month":
                case "year":
                case "weekday":
                case "datetime":
                case "type_of":
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_not":
                case "bit_shift_left":
                case "bit_shift_right": return true;
                default: return false;
            }
        }

        internal static bool IsExtensionBuiltin(string name)
        {
            switch (name)
            {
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
                case "replace":
                case "split":
                case "join":
                case "startswith":
                case "endswith":
                case "isnumber":
                case "isempty":
                case "format":
                case "regex_match":
                case "regex_extract":
                case "regex_replace":
                case "ticks":
                case "hour":
                case "minute":
                case "second":
                case "day":
                case "month":
                case "year":
                case "weekday":
                case "datetime":
                case "type_of":
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_not":
                case "bit_shift_left":
                case "bit_shift_right": return true;
                default: return false;
            }
        }

        internal static void ArgumentRange(string name, out int min, out int max)
        {
            if (TimeFunctions.IsBuiltin(name))
            {
                TimeFunctions.ArgumentRange(name, out min, out max);
                return;
            }
            if (name == "round")
            {
                min = 1;
                max = 2;
                return;
            }
            if (name == "format")
            {
                min = 1;
                max = 16;
                return;
            }
            int expected = ExpectedArguments(name);
            min = expected;
            max = expected;
        }

        internal static MacroValue Invoke(string name, IReadOnlyList<MacroValue> args, Random random, SourceSpan span)
        {
            ArgumentRange(name, out int minArgs, out int maxArgs);
            if (args.Count < minArgs || args.Count > maxArgs)
                throw new MacroFault("MM2-E-ARGCOUNT", "Invalid built-in arguments", span);
            try
            {
                switch (name)
                {
                    case "text": return MacroValue.From(args[0].ToString());
                    case "number": return MacroValue.From(double.Parse(args[0].AsString(), CultureInfo.InvariantCulture));
                    case "abs": return MacroValue.From(Math.Abs(args[0].AsNumber()));
                    case "round":
                        if (args.Count == 1)
                            return MacroValue.From(Math.Round(args[0].AsNumber(),
                                MidpointRounding.AwayFromZero));
                        int digits = args[1].AsInt32Exact();
                        if (digits < 0 || digits > 15)
                            throw new ArgumentOutOfRangeException("digits");
                        return MacroValue.From(Math.Round(args[0].AsNumber(), digits,
                            MidpointRounding.AwayFromZero));
                    case "min": return MacroValue.From(Math.Min(args[0].AsNumber(), args[1].AsNumber()));
                    case "max": return MacroValue.From(Math.Max(args[0].AsNumber(), args[1].AsNumber()));
                    case "length":
                        if (args[0].Kind == MacroValueKind.String)
                            return MacroValue.From((double)args[0].AsString().Length);
                        if (args[0].Kind == MacroValueKind.Array)
                            return MacroValue.From((double)args[0].AsArray().Count);
                        return MacroValue.From((double)args[0].AsDictionary().Count);
                    case "lower": return MacroValue.From(args[0].AsString().ToLowerInvariant());
                    case "upper": return MacroValue.From(args[0].AsString().ToUpperInvariant());
                    case "trim": return MacroValue.From(args[0].AsString().Trim());
                    case "contains": return MacroValue.From(args[0].AsString().Contains(args[1].AsString()));
                    case "random":
                        int lower = args[0].AsInt32Exact();
                        int upper = args[1].AsInt32Exact();
                        if (lower >= upper) throw new ArgumentException("Empty random interval");
                        return MacroValue.From((double)random.Next(lower, upper));
                    case "floor": return MacroValue.From(Math.Floor(args[0].AsNumber()));
                    case "ceil": return MacroValue.From(Math.Ceiling(args[0].AsNumber()));
                    case "clamp":
                        double clampValue = args[0].AsNumber();
                        double clampMin = args[1].AsNumber();
                        double clampMax = args[2].AsNumber();
                        if (clampMin > clampMax) throw new ArgumentException("Invalid clamp interval");
                        return MacroValue.From(Math.Max(clampMin, Math.Min(clampMax, clampValue)));
                    case "sqrt":
                        double root = args[0].AsNumber();
                        if (root < 0) throw new ArgumentOutOfRangeException("x");
                        return MacroValue.From(Math.Sqrt(root));
                    case "pow":
                        return MacroValue.From(Math.Pow(args[0].AsNumber(), args[1].AsNumber()));
                    case "sin": return MacroValue.From(Math.Sin(args[0].AsNumber()));
                    case "cos": return MacroValue.From(Math.Cos(args[0].AsNumber()));
                    case "atan2":
                        return MacroValue.From(Math.Atan2(args[0].AsNumber(), args[1].AsNumber()));
                    case "distance":
                        return MacroValue.From(Distance(args[0].AsNumber(), args[1].AsNumber(),
                            args[2].AsNumber(), args[3].AsNumber()));
                    case "randomfloat":
                        return MacroValue.From(RandomFloat(args[0].AsNumber(),
                            args[1].AsNumber(), random));
                    case "sign": return MacroValue.From((double)Math.Sign(args[0].AsNumber()));
                    case "type_of": return MacroValue.From(TypeName(args[0].Kind));
                    case "bit_and": return MacroValue.From((double)(args[0].AsInt32Exact() & args[1].AsInt32Exact()));
                    case "bit_or": return MacroValue.From((double)(args[0].AsInt32Exact() | args[1].AsInt32Exact()));
                    case "bit_xor": return MacroValue.From((double)(args[0].AsInt32Exact() ^ args[1].AsInt32Exact()));
                    case "bit_not": return MacroValue.From((double)(~args[0].AsInt32Exact()));
                    case "bit_shift_left":
                        return MacroValue.From((double)unchecked(args[0].AsInt32Exact()
                            << ShiftCount(args[1])));
                    case "bit_shift_right":
                        return MacroValue.From((double)(args[0].AsInt32Exact() >> ShiftCount(args[1])));
                    case "replace":
                        return BoundedReplace(args[0].AsString(), args[1].AsString(),
                            args[2].AsString(), span);
                    case "split":
                        return Split(args[0].AsString(), args[1].AsString(), span);
                    case "join":
                        return Join(args[0], args[1].AsString(), span);
                    case "startswith":
                        return MacroValue.From(args[0].AsString().StartsWith(
                            args[1].AsString(), StringComparison.Ordinal));
                    case "endswith":
                        return MacroValue.From(args[0].AsString().EndsWith(
                            args[1].AsString(), StringComparison.Ordinal));
                    case "isnumber":
                        return MacroValue.From(IsFiniteNumber(args[0].AsString()));
                    case "isempty":
                        return MacroValue.From(args[0].AsString().Length == 0);
                    case "format":
                        return Format(args, span);
                    case "regex_match":
                        return RegexFunctions.Match(args[0].AsString(), args[1].AsString(), span);
                    case "regex_extract":
                        return RegexFunctions.Extract(args[0].AsString(), args[1].AsString(), span);
                    case "regex_replace":
                        return RegexFunctions.Replace(args[0].AsString(), args[1].AsString(),
                            args[2].AsString(), span);
                    case "array_add": return ArrayValueOperations.Append(args[0], args[1], span);
                    case "array_insert": return ArrayValueOperations.Insert(args[0], args[1], args[2], span);
                    case "array_remove": return ArrayValueOperations.Remove(args[0], args[1], span);
                    case "array_clear": return ArrayValueOperations.Clear(args[0], span);
                    case "array_contains": return MacroValue.From(ArrayValueOperations.Contains(args[0], args[1], span));
                    case "array_indexof": return MacroValue.From((double)ArrayValueOperations.IndexOf(args[0], args[1], span));
                    case "array_sort": return ArrayValueOperations.Sort(args[0], span);
                    case "array_reverse": return ArrayValueOperations.Reverse(args[0], span);
                    case "array_slice": return ArrayValueOperations.Slice(args[0], args[1], args[2], span);
                    case "dict_has": return MacroValue.From(DictionaryValueOperations.Has(args[0], args[1], span));
                    case "dict_get": return DictionaryValueOperations.GetOrDefault(args[0], args[1], args[2], span);
                    case "dict_set": return DictionaryValueOperations.Set(args[0], args[1], args[2], span);
                    case "dict_remove": return DictionaryValueOperations.Remove(args[0], args[1], span);
                    case "dict_keys": return DictionaryValueOperations.Keys(args[0], span);
                    case "dict_values": return DictionaryValueOperations.Values(args[0], span);
                    case "dict_clear": return DictionaryValueOperations.Clear(args[0], span);
                    default: throw new ArgumentException("Unknown built-in");
                }
            }
            catch (MacroFault) { throw; }
            catch (Exception ex) { throw new MacroFault("MM2-E-TYPE", "Invalid built-in values: " + name, span, ex); }
        }

        private static int ExpectedArguments(string name)
        {
            switch (name)
            {
                case "min":
                case "max":
                case "contains":
                case "random":
                case "array_add":
                case "array_remove":
                case "array_contains":
                case "array_indexof":
                case "dict_has":
                case "dict_remove":
                case "pow":
                case "atan2":
                case "randomfloat":
                case "split":
                case "join":
                case "startswith":
                case "endswith":
                case "regex_match":
                case "regex_extract":
                case "bit_and":
                case "bit_or":
                case "bit_xor":
                case "bit_shift_left":
                case "bit_shift_right": return 2;
                case "array_insert":
                case "array_slice":
                case "dict_get":
                case "dict_set":
                case "clamp":
                case "replace":
                case "regex_replace": return 3;
                case "distance": return 4;
                default: return 1;
            }
        }

        private static int ShiftCount(MacroValue value)
        {
            int count = value.AsInt32Exact();
            if (count < 0 || count > 31)
                throw new ArgumentOutOfRangeException(nameof(value));
            return count;
        }

        private static string TypeName(MacroValueKind kind)
        {
            switch (kind)
            {
                case MacroValueKind.Number: return "number";
                case MacroValueKind.String: return "string";
                case MacroValueKind.Bool: return "bool";
                case MacroValueKind.Duration: return "duration";
                case MacroValueKind.Array: return "array";
                case MacroValueKind.Dictionary: return "dictionary";
                default: throw new InvalidOperationException("Normal value expected");
            }
        }

        private static MacroValue BoundedReplace(string source, string oldValue,
            string newValue, SourceSpan span)
        {
            if (oldValue.Length == 0)
                throw new ArgumentException("replace old value cannot be empty");
            int occurrences = 0;
            int offset = 0;
            while (true)
            {
                int found = source.IndexOf(oldValue, offset, StringComparison.Ordinal);
                if (found < 0) break;
                occurrences++;
                offset = found + oldValue.Length;
            }
            if (occurrences == 0) return MacroValue.From(source);
            long resultBytes = Encoding.UTF8.GetByteCount(source)
                + (long)occurrences * (Encoding.UTF8.GetByteCount(newValue)
                    - Encoding.UTF8.GetByteCount(oldValue));
            if (resultBytes > ExecutionResourceBudget.DefaultStringBytes)
                throw new MacroFault("MM2-E-STRING-BUDGET",
                    "String exceeds the execution size limit", span);
            return MacroValue.From(source.Replace(oldValue, newValue));
        }

        private static MacroValue Split(string source, string separator, SourceSpan span)
        {
            if (separator.Length == 0)
                throw new ArgumentException("split separator cannot be empty");
            var values = new List<MacroValue>();
            int start = 0;
            while (true)
            {
                int found = source.IndexOf(separator, start, StringComparison.Ordinal);
                if (values.Count >= SyntaxResourceLimits.MaxCollectionLiteralElements)
                    throw new MacroFault("MM2-E-COLLECTION-BUDGET",
                        "split result exceeds collection element limit", span);
                if (found < 0)
                {
                    values.Add(MacroValue.From(source.Substring(start)));
                    break;
                }
                values.Add(MacroValue.From(source.Substring(start, found - start)));
                start = found + separator.Length;
            }
            return MacroValue.FromArray(values);
        }

        private static MacroValue Join(MacroValue array, string separator, SourceSpan span)
        {
            var values = array.AsArray();
            var parts = new string[values.Count];
            long bytes = values.Count <= 1 ? 0
                : (long)(values.Count - 1) * Encoding.UTF8.GetByteCount(separator);
            for (int i = 0; i < values.Count; i++)
            {
                parts[i] = values[i].AsString();
                bytes += Encoding.UTF8.GetByteCount(parts[i]);
                if (bytes > ExecutionResourceBudget.DefaultStringBytes)
                    throw new MacroFault("MM2-E-STRING-BUDGET",
                        "String exceeds the execution size limit", span);
            }
            return MacroValue.From(string.Join(separator, parts));
        }

        private static bool IsFiniteNumber(string text)
        {
            if (!double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out double value))
                return false;
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static MacroValue Format(IReadOnlyList<MacroValue> args, SourceSpan span)
        {
            string template = args[0].AsString();
            var builder = new StringBuilder();
            int bytes = 0;
            int position = 0;
            while (position < template.Length)
            {
                int open = template.IndexOf('{', position);
                int close = template.IndexOf('}', position);
                int next = open < 0 ? close : close < 0 ? open : Math.Min(open, close);
                if (next < 0)
                {
                    AppendBounded(builder, template.Substring(position), span, ref bytes);
                    break;
                }
                if (next > position)
                    AppendBounded(builder, template.Substring(position, next - position),
                        span, ref bytes);
                char brace = template[next];
                if (next + 1 < template.Length && template[next + 1] == brace)
                {
                    if (bytes >= ExecutionResourceBudget.DefaultStringBytes)
                        throw new MacroFault("MM2-E-STRING-BUDGET",
                            "String exceeds the execution size limit", span);
                    builder.Append(brace);
                    bytes++;
                    position = next + 2;
                    continue;
                }
                if (brace == '}')
                    throw new FormatException("Unescaped '}' in format template");

                int cursor = next + 1;
                if (cursor >= template.Length || template[cursor] < '0' || template[cursor] > '9')
                    throw new FormatException("Expected numeric format placeholder");
                int index = 0;
                while (cursor < template.Length
                    && template[cursor] >= '0' && template[cursor] <= '9')
                {
                    if (index > 1000)
                        throw new FormatException("Format placeholder is too large");
                    index = checked(index * 10 + template[cursor] - '0');
                    cursor++;
                }
                if (cursor >= template.Length || template[cursor] != '}')
                    throw new FormatException("Only {n} placeholders are supported");
                if (index >= args.Count - 1)
                    throw new FormatException("Format placeholder has no argument");
                AppendBounded(builder, args[index + 1].ToString(), span, ref bytes);
                position = cursor + 1;
            }
            return MacroValue.From(builder.ToString());
        }

        private static void AppendBounded(StringBuilder builder, string text,
            SourceSpan span, ref int bytes)
        {
            int added = Encoding.UTF8.GetByteCount(text);
            if (added > ExecutionResourceBudget.DefaultStringBytes - bytes)
                throw new MacroFault("MM2-E-STRING-BUDGET",
                    "String exceeds the execution size limit", span);
            builder.Append(text);
            bytes += added;
        }

        private static double Distance(double x1, double y1, double x2, double y2)
        {
            double dx = Math.Abs(x1 - x2);
            double dy = Math.Abs(y1 - y2);
            if (double.IsInfinity(dx) || double.IsInfinity(dy))
                throw new ArithmeticException("Distance overflow");
            double max = Math.Max(dx, dy);
            if (max == 0) return 0;
            double ratio = Math.Min(dx, dy) / max;
            return max * Math.Sqrt(1 + ratio * ratio);
        }

        private static double RandomFloat(double lower, double upper, Random random)
        {
            if (lower >= upper) throw new ArgumentException("Empty random interval");
            double t = random.NextDouble();
            double value = lower * (1 - t) + upper * t;
            // Rounding at an interval endpoint must not violate the documented
            // half-open range; returning lower is always representable and valid.
            if (value < lower || value >= upper || double.IsNaN(value)
                || double.IsInfinity(value))
                return lower;
            return value;
        }
    }
}
