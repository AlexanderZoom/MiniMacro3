using System.Collections.Generic;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Shared indexing and structural equality for immutable collections.</summary>
    internal static class CollectionValueOperations
    {
        internal static MacroValue Get(MacroValue source, MacroValue index, SourceSpan span)
        {
            if (source.Kind == MacroValueKind.Array)
                return ArrayValueOperations.Get(source, index, span);
            if (source.Kind == MacroValueKind.Dictionary)
                return DictionaryValueOperations.Get(source, index, span);
            throw new MacroFault("MM2-E-INDEX-TYPE",
                "Indexed value must be an array or dictionary", span);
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
            if (source.Kind == MacroValueKind.Array)
            {
                if (depth + 1 == indices.Count)
                    return ArrayValueOperations.ReplacePath(source,
                        new[] { indices[depth] }, value, span);
                var child = ArrayValueOperations.Get(source, indices[depth], span);
                var replacement = ReplacePathCore(child, indices, depth + 1, value, span);
                return ArrayValueOperations.ReplacePath(source,
                    new[] { indices[depth] }, replacement, span);
            }
            if (source.Kind == MacroValueKind.Dictionary)
            {
                if (depth + 1 == indices.Count)
                    return DictionaryValueOperations.Set(source, indices[depth], value, span);
                var child = DictionaryValueOperations.Get(source, indices[depth], span);
                var replacement = ReplacePathCore(child, indices, depth + 1, value, span);
                return DictionaryValueOperations.Set(source, indices[depth], replacement, span);
            }
            throw new MacroFault("MM2-E-INDEX-TYPE",
                "Nested indexed assignment requires an array or dictionary", span);
        }

        internal static bool StructuralEquals(MacroValue left, MacroValue right)
        {
            if (left.Kind != right.Kind) return false;
            if (left.Kind == MacroValueKind.Array)
            {
                var a = left.AsArray();
                var b = right.AsArray();
                if (a.Count != b.Count) return false;
                for (int i = 0; i < a.Count; i++)
                    if (!StructuralEquals(a[i], b[i])) return false;
                return true;
            }
            if (left.Kind == MacroValueKind.Dictionary)
            {
                var a = left.AsDictionary();
                var b = right.AsDictionary();
                if (a.Count != b.Count) return false;
                foreach (var pair in a)
                    if (!b.TryGetValue(pair.Key, out var other)
                        || !StructuralEquals(pair.Value, other)) return false;
                return true;
            }
            return Equals(left.Data, right.Data);
        }

        internal static string Format(MacroValue value)
        {
            var builder = new StringBuilder();
            AppendFormatted(builder, value, 0);
            return builder.ToString();
        }

        private static void AppendFormatted(StringBuilder builder, MacroValue value, int depth)
        {
            if ((value.Kind == MacroValueKind.Array || value.Kind == MacroValueKind.Dictionary)
                && depth >= ExecutionResourceBudget.DefaultValueCollectionDepth)
            {
                builder.Append(value.Kind == MacroValueKind.Array ? "[...]" : "{...}");
                return;
            }
            if (value.Kind == MacroValueKind.String)
            {
                builder.Append('"');
                AppendEscaped(builder, value.AsString());
                builder.Append('"');
                return;
            }
            if (value.Kind == MacroValueKind.Array)
            {
                builder.Append('[');
                var items = value.AsArray();
                for (int i = 0; i < items.Count; i++)
                {
                    if (i != 0) builder.Append(", ");
                    AppendFormatted(builder, items[i], depth + 1);
                }
                builder.Append(']');
                return;
            }
            if (value.Kind == MacroValueKind.Dictionary)
            {
                builder.Append('{');
                bool first = true;
                foreach (var pair in value.AsDictionary())
                {
                    if (!first) builder.Append(", ");
                    first = false;
                    builder.Append('"');
                    AppendEscaped(builder, pair.Key);
                    builder.Append("\": ");
                    AppendFormatted(builder, pair.Value, depth + 1);
                }
                builder.Append('}');
                return;
            }
            builder.Append(value.ToString());
        }

        private static void AppendEscaped(StringBuilder builder, string value)
            => builder.Append(value.Replace("\\", "\\\\").Replace("\"", "\\\""));
    }
}
