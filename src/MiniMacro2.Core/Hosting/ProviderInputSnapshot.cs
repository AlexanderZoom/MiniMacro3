using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Captures plugin-owned metadata without trusting collection callbacks or
    /// exposing their exception text. Validations use only the owned array.
    /// </summary>
    internal static class ProviderInputSnapshot
    {
        internal static T[] Indexed<T>(IReadOnlyList<T> input, int maximum, string parameter)
        {
            if (input == null) throw new ArgumentNullException(parameter);
            try
            {
                int count = input.Count;
                if (count < 0 || count > maximum)
                    throw new ArgumentException("Plugin metadata collection exceeds its limit", parameter);
                var values = new T[count];
                for (int i = 0; i < count; i++) values[i] = input[i];
                return values;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new ArgumentException("Invalid plugin metadata collection", parameter);
            }
        }

        internal static T[] Enumerated<T>(IEnumerable<T> input, int maximum, string parameter)
        {
            if (input == null) throw new ArgumentNullException(parameter);
            var items = new List<T>();
            try
            {
                foreach (T item in input)
                {
                    if (items.Count >= maximum)
                        throw new ArgumentException("Plugin metadata collection exceeds its limit", parameter);
                    items.Add(item);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // GetEnumerator, MoveNext, Current and Dispose are all plugin-owned.
                throw new ArgumentException("Invalid plugin metadata enumeration", parameter);
            }
            return items.ToArray();
        }
    }
}
