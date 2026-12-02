using System;
using System.Collections.Generic;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Pure operations over immutable string-keyed dictionary values.</summary>
    internal static class DictionaryValueOperations
    {
        internal static MacroValue Get(MacroValue source, MacroValue keyValue, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            string key = Key(keyValue, span);
            if (!dictionary.TryGetValue(key, out var value))
                throw new MacroFault("MM2-E-KEY", "Dictionary key was not found", span);
            return value;
        }

        internal static MacroValue GetOrDefault(MacroValue source, MacroValue keyValue,
            MacroValue defaultValue, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            string key = Key(keyValue, span);
            return dictionary.TryGetValue(key, out var value) ? value : defaultValue;
        }

        internal static MacroValue Set(MacroValue source, MacroValue keyValue,
            MacroValue value, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            string key = Key(keyValue, span);
            if (!dictionary.ContainsKey(key) &&
                dictionary.Count >= SyntaxResourceLimits.MaxCollectionLiteralElements)
                throw new MacroFault("MM2-E-COLLECTION-BUDGET", "Dictionary entry limit exceeded", span);
            var copy = Copy(dictionary);
            copy[key] = value;
            return MacroValue.FromDictionary(copy);
        }

        internal static MacroValue Remove(MacroValue source, MacroValue keyValue, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            string key = Key(keyValue, span);
            if (!dictionary.ContainsKey(key)) return source;
            var copy = Copy(dictionary);
            copy.Remove(key);
            return MacroValue.FromDictionary(copy);
        }

        internal static MacroValue Clear(MacroValue source, SourceSpan span)
        {
            RequireDictionary(source, span);
            return MacroValue.FromDictionary(new Dictionary<string, MacroValue>(StringComparer.Ordinal));
        }

        internal static bool Has(MacroValue source, MacroValue keyValue, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            return dictionary.ContainsKey(Key(keyValue, span));
        }

        internal static MacroValue Keys(MacroValue source, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            var values = new MacroValue[dictionary.Count];
            int index = 0;
            foreach (var pair in dictionary) values[index++] = MacroValue.From(pair.Key);
            return MacroValue.FromArray(values);
        }

        internal static MacroValue Values(MacroValue source, SourceSpan span)
        {
            var dictionary = RequireDictionary(source, span);
            var values = new MacroValue[dictionary.Count];
            int index = 0;
            foreach (var pair in dictionary) values[index++] = pair.Value;
            return MacroValue.FromArray(values);
        }

        internal static string Format(IReadOnlyDictionary<string, MacroValue> dictionary)
        {
            var builder = new StringBuilder();
            builder.Append('{');
            bool first = true;
            foreach (var pair in dictionary)
            {
                if (!first) builder.Append(", ");
                first = false;
                builder.Append('"');
                builder.Append(pair.Key.Replace("\\", "\\\\").Replace("\"", "\\\""));
                builder.Append("\": ");
                if (pair.Value.Kind == MacroValueKind.String)
                {
                    builder.Append('"');
                    builder.Append(pair.Value.AsString().Replace("\\", "\\\\").Replace("\"", "\\\""));
                    builder.Append('"');
                }
                else builder.Append(pair.Value.ToString());
            }
            builder.Append('}');
            return builder.ToString();
        }

        private static SortedDictionary<string, MacroValue> Copy(
            IReadOnlyDictionary<string, MacroValue> dictionary)
        {
            var copy = new SortedDictionary<string, MacroValue>(StringComparer.Ordinal);
            foreach (var pair in dictionary) copy.Add(pair.Key, pair.Value);
            return copy;
        }

        private static IReadOnlyDictionary<string, MacroValue> RequireDictionary(
            MacroValue value, SourceSpan span)
        {
            if (value.Kind != MacroValueKind.Dictionary)
                throw new MacroFault("MM2-E-DICT-TYPE", "Expected dictionary value", span);
            return value.AsDictionary();
        }

        internal static string Key(MacroValue value, SourceSpan span)
        {
            if (value.Kind != MacroValueKind.String)
                throw new MacroFault("MM2-E-INDEX-TYPE", "Dictionary key must be a string", span);
            return value.AsString();
        }
    }
}
