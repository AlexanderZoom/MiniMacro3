using System;
using System.Collections.Generic;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Pure operations over immutable array values.</summary>
    internal static class ArrayValueOperations
    {
        internal static MacroValue Get(MacroValue source, MacroValue index, SourceSpan span)
        {
            var items = RequireArray(source, span);
            int i = Index(index, span);
            if (i < 0 || i >= items.Count)
                throw new MacroFault("MM2-E-INDEX", "Array index is outside 0..length-1", span);
            return items[i];
        }

        internal static MacroValue ReplacePath(MacroValue source, IReadOnlyList<MacroValue> indices,
            MacroValue value, SourceSpan span)
        {
            if (indices == null || indices.Count == 0)
                throw new MacroFault("MM2-E-INDEX", "Indexed assignment requires an index", span);
            return ReplacePathCore(source, indices, 0, value, span);
        }

        private static MacroValue ReplacePathCore(MacroValue source, IReadOnlyList<MacroValue> indices,
            int depth, MacroValue value, SourceSpan span)
        {
            var items = RequireArray(source, span);
            int index = Index(indices[depth], span);
            if (index < 0 || index >= items.Count)
                throw new MacroFault("MM2-E-INDEX", "Array index is outside 0..length-1", span);
            var copy = new MacroValue[items.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
            copy[index] = depth + 1 == indices.Count
                ? value : ReplacePathCore(copy[index], indices, depth + 1, value, span);
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Append(MacroValue source, MacroValue value, SourceSpan span)
        {
            var items = RequireArray(source, span);
            EnsureCanGrow(items.Count, span);
            var copy = new MacroValue[items.Count + 1];
            for (int i = 0; i < items.Count; i++) copy[i] = items[i];
            copy[items.Count] = value;
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Insert(MacroValue source, MacroValue indexValue,
            MacroValue value, SourceSpan span)
        {
            var items = RequireArray(source, span);
            EnsureCanGrow(items.Count, span);
            int index = Index(indexValue, span);
            if (index < 0 || index > items.Count)
                throw new MacroFault("MM2-E-INDEX", "Array insert index is outside 0..length", span);
            var copy = new MacroValue[items.Count + 1];
            for (int i = 0; i < index; i++) copy[i] = items[i];
            copy[index] = value;
            for (int i = index; i < items.Count; i++) copy[i + 1] = items[i];
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Remove(MacroValue source, MacroValue indexValue, SourceSpan span)
        {
            var items = RequireArray(source, span);
            int index = Index(indexValue, span);
            if (index < 0 || index >= items.Count)
                throw new MacroFault("MM2-E-INDEX", "Array remove index is outside 0..length-1", span);
            var copy = new MacroValue[items.Count - 1];
            for (int i = 0; i < index; i++) copy[i] = items[i];
            for (int i = index + 1; i < items.Count; i++) copy[i - 1] = items[i];
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Clear(MacroValue source, SourceSpan span)
        {
            RequireArray(source, span);
            return MacroValue.FromArray(System.Array.Empty<MacroValue>());
        }

        internal static MacroValue Reverse(MacroValue source, SourceSpan span)
        {
            var items = RequireArray(source, span);
            var copy = new MacroValue[items.Count];
            for (int i = 0; i < items.Count; i++) copy[items.Count - i - 1] = items[i];
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Slice(MacroValue source, MacroValue startValue,
            MacroValue lengthValue, SourceSpan span)
        {
            var items = RequireArray(source, span);
            int start = Index(startValue, span);
            int length = Index(lengthValue, span);
            if (start < 0 || length < 0 || start > items.Count || length > items.Count - start)
                throw new MacroFault("MM2-E-INDEX", "Array slice is outside the available range", span);
            var copy = new MacroValue[length];
            for (int i = 0; i < length; i++) copy[i] = items[start + i];
            return MacroValue.FromArray(copy);
        }

        internal static MacroValue Sort(MacroValue source, SourceSpan span)
        {
            var items = RequireArray(source, span);
            if (items.Count < 2) return MacroValue.FromArray(items);
            MacroValueKind kind = items[0].Kind;
            if (kind == MacroValueKind.Array || kind == MacroValueKind.Dictionary
                || kind == MacroValueKind.Unit)
                throw new MacroFault("MM2-E-ARRAY-SORT", "array_sort requires homogeneous scalar values", span);
            var copy = new List<MacroValue>(items.Count);
            foreach (var item in items)
            {
                if (item.Kind != kind)
                    throw new MacroFault("MM2-E-ARRAY-SORT", "array_sort requires homogeneous scalar values", span);
                copy.Add(item);
            }
            copy.Sort(CompareScalar);
            return MacroValue.FromArray(copy);
        }

        internal static bool Contains(MacroValue source, MacroValue value, SourceSpan span)
            => IndexOf(source, value, span) >= 0;

        internal static int IndexOf(MacroValue source, MacroValue value, SourceSpan span)
        {
            var items = RequireArray(source, span);
            for (int i = 0; i < items.Count; i++)
                if (CollectionValueOperations.StructuralEquals(items[i], value)) return i;
            return -1;
        }

        internal static bool StructuralEquals(MacroValue left, MacroValue right)
        {
            if (left.Kind != right.Kind) return false;
            if (left.Kind != MacroValueKind.Array) return Equals(left.Data, right.Data);
            var a = left.AsArray();
            var b = right.AsArray();
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!StructuralEquals(a[i], b[i])) return false;
            return true;
        }

        internal static string Format(IReadOnlyList<MacroValue> values)
        {
            var builder = new StringBuilder();
            AppendFormat(builder, values, 0);
            return builder.ToString();
        }

        private static void AppendFormat(StringBuilder builder, IReadOnlyList<MacroValue> values, int depth)
        {
            if (depth >= ExecutionResourceBudget.DefaultValueCollectionDepth) { builder.Append("[...]"); return; }
            builder.Append('[');
            for (int i = 0; i < values.Count; i++)
            {
                if (i != 0) builder.Append(", ");
                var value = values[i];
                if (value.Kind == MacroValueKind.String)
                {
                    builder.Append('"');
                    builder.Append(value.AsString().Replace("\\", "\\\\").Replace("\"", "\\\""));
                    builder.Append('"');
                }
                else if (value.Kind == MacroValueKind.Array) AppendFormat(builder, value.AsArray(), depth + 1);
                else builder.Append(value.ToString());
            }
            builder.Append(']');
        }

        private static IReadOnlyList<MacroValue> RequireArray(MacroValue value, SourceSpan span)
        {
            if (value.Kind != MacroValueKind.Array)
                throw new MacroFault("MM2-E-ARRAY-TYPE", "Expected array value", span);
            return value.AsArray();
        }

        private static int Index(MacroValue value, SourceSpan span)
        {
            try { return value.AsInt32Exact(); }
            catch (InvalidOperationException error)
            {
                throw new MacroFault("MM2-E-INDEX-TYPE",
                    "Array index must be an exact 32-bit integer", span, error);
            }
        }

        private static void EnsureCanGrow(int count, SourceSpan span)
        {
            if (count >= SyntaxResourceLimits.MaxCollectionLiteralElements)
                throw new MacroFault("MM2-E-COLLECTION-BUDGET", "Array element limit exceeded", span);
        }

        private static int CompareScalar(MacroValue left, MacroValue right)
        {
            switch (left.Kind)
            {
                case MacroValueKind.Number: return left.AsNumber().CompareTo(right.AsNumber());
                case MacroValueKind.String: return string.Compare(left.AsString(), right.AsString(), StringComparison.Ordinal);
                case MacroValueKind.Bool: return left.AsBool().CompareTo(right.AsBool());
                case MacroValueKind.Duration: return left.AsDuration().CompareTo(right.AsDuration());
                default: throw new InvalidOperationException("Unsupported array sort kind");
            }
        }
    }
}
