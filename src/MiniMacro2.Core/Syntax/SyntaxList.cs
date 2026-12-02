using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    /// <summary>
    /// Make a bounded, index-based snapshot of caller-owned syntax collections.
    /// Never trust external enumerators or retain a mutable list past validation.
    /// </summary>
    internal static class SyntaxList
    {
        internal static IReadOnlyList<T> Freeze<T>(IReadOnlyList<T> values,
            int maxItems = SyntaxResourceLimits.MaxTokens)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count;
            try { count = values.Count; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw InvalidCollection(); }
            if (count < 0 || count > maxItems) throw InvalidCollection();
            var snapshot = new T[count];
            try
            {
                for (int index = 0; index < count; index++)
                {
                    var item = values[index];
                    if (item is null) throw InvalidCollection();
                    snapshot[index] = item;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw InvalidCollection(); }
            return Array.AsReadOnly(snapshot);
        }

        private static ArgumentException InvalidCollection()
            => new ArgumentException("Invalid or oversized syntax collection", "values");
    }
}
