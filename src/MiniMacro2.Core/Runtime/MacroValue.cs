using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    public enum MacroValueKind { Unit, Number, String, Bool, Duration, Array, Dictionary }

    public sealed class MacroValue
    {
        private MacroValue(MacroValueKind kind, object? data) { Kind = kind; Data = data; }
        public MacroValueKind Kind { get; }
        public object? Data { get; }
        public static MacroValue Unit { get; } = new MacroValue(MacroValueKind.Unit, null);
        public static MacroValue From(double number)
        {
            if (double.IsNaN(number) || double.IsInfinity(number)) throw new ArithmeticException("Non-finite number");
            return new MacroValue(MacroValueKind.Number, number);
        }
        public static MacroValue From(bool value) => new MacroValue(MacroValueKind.Bool, value);
        public static MacroValue From(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            // Never silently replace malformed surrogate pairs in host-provided text.
            new UTF8Encoding(false, true).GetByteCount(value);
            return new MacroValue(MacroValueKind.String, value);
        }
        public static MacroValue From(TimeSpan duration)
        {
            if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
            return new MacroValue(MacroValueKind.Duration, duration);
        }
        public static MacroValue FromArray(IReadOnlyList<MacroValue> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count;
            try { count = values.Count; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw InvalidArrayCollection();
            }
            if (count < 0 || count > SyntaxResourceLimits.MaxCollectionLiteralElements)
                throw new ArgumentException("Array exceeds element limit", nameof(values));
            var copy = new MacroValue[count];
            for (int i = 0; i < count; i++)
            {
                MacroValue value;
                try { value = values[i]; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw InvalidArrayCollection();
                }
                if (value == null || value.Kind == MacroValueKind.Unit)
                    throw new ArgumentException("Array elements must contain values", nameof(values));
                copy[i] = value;
            }
            return new MacroValue(MacroValueKind.Array, System.Array.AsReadOnly(copy));
        }
        private static ArgumentException InvalidArrayCollection()
            => new ArgumentException("Invalid array value collection", "values");

        public static MacroValue FromDictionary(IReadOnlyDictionary<string, MacroValue> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count;
            try { count = values.Count; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw InvalidDictionaryCollection();
            }
            if (count < 0 || count > SyntaxResourceLimits.MaxCollectionLiteralElements)
                throw new ArgumentException("Dictionary exceeds entry limit", nameof(values));
            var copy = new SortedDictionary<string, MacroValue>(StringComparer.Ordinal);
            try
            {
                int seen = 0;
                foreach (var pair in values)
                {
                    if (++seen > count || pair.Key == null || pair.Value == null
                        || pair.Value.Kind == MacroValueKind.Unit || copy.ContainsKey(pair.Key))
                        throw new InvalidOperationException();
                    From(pair.Key);
                    copy.Add(pair.Key, pair.Value);
                }
                if (seen != count) throw new InvalidOperationException();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw InvalidDictionaryCollection();
            }
            return new MacroValue(MacroValueKind.Dictionary,
                new ReadOnlyDictionary<string, MacroValue>(copy));
        }

        private static ArgumentException InvalidDictionaryCollection()
            => new ArgumentException("Invalid dictionary value collection", "values");
        public double AsNumber() => Kind == MacroValueKind.Number ? (double)Data! : throw new InvalidOperationException("Expected number");
        /// <summary>Convert only exact, representable 32-bit integers; never truncate pixels or random bounds.</summary>
        public int AsInt32Exact()
        {
            double number = AsNumber();
            if (number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                throw new InvalidOperationException("Expected an exact 32-bit integer");
            return (int)number;
        }
        public bool AsBool() => Kind == MacroValueKind.Bool ? (bool)Data! : throw new InvalidOperationException("Expected bool");
        public string AsString() => Kind == MacroValueKind.String ? (string)Data! : throw new InvalidOperationException("Expected string");
        public TimeSpan AsDuration() => Kind == MacroValueKind.Duration ? (TimeSpan)Data! : throw new InvalidOperationException("Expected duration");
        public IReadOnlyList<MacroValue> AsArray() => Kind == MacroValueKind.Array
            ? (IReadOnlyList<MacroValue>)Data! : throw new InvalidOperationException("Expected array");
        public IReadOnlyDictionary<string, MacroValue> AsDictionary() => Kind == MacroValueKind.Dictionary
            ? (IReadOnlyDictionary<string, MacroValue>)Data! : throw new InvalidOperationException("Expected dictionary");
        public static MacroValue Of(object value)
        {
            if (value is double d) return From(d);
            if (value is string s) return From(s);
            if (value is bool b) return From(b);
            if (value is TimeSpan t) return From(t);
            if (value is IReadOnlyList<MacroValue> a) return FromArray(a);
            if (value is IReadOnlyDictionary<string, MacroValue> m) return FromDictionary(m);
            throw new InvalidOperationException("Unsupported constant");
        }
        public override string ToString()
        {
            switch (Kind)
            {
                case MacroValueKind.Number: return AsNumber().ToString("R", CultureInfo.InvariantCulture);
                case MacroValueKind.Bool: return AsBool() ? "true" : "false";
                case MacroValueKind.String: return AsString();
                case MacroValueKind.Duration: return AsDuration().TotalMilliseconds.ToString("R", CultureInfo.InvariantCulture) + "ms";
                case MacroValueKind.Array:
                case MacroValueKind.Dictionary: return CollectionValueOperations.Format(this);
                default: return "unit";
            }
        }
    }
}
