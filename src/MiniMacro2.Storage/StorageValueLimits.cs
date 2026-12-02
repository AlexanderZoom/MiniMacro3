using System;
using System.Collections.Generic;
using System.Text;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Storage
{
    internal static class StorageValueLimits
    {
        internal const int MaximumPathChars = 1024;
        internal const int MaximumPathBytes = 4096;
        internal const int MaximumNameChars = 256;
        internal const int MaximumNameBytes = 1024;
        internal const int MaximumTextBytes = 1024 * 1024;
        internal const int MaximumListEntries = 4096;
        internal const int MaximumListBytes = 1024 * 1024;
        internal const int MaximumValueBytes = 1024 * 1024;
        internal const int MaximumValueDepth = 64;
        internal const int MaximumValueElements = 65_536;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static string Path(MacroValue value)
            => ValidateString(value, MaximumPathChars, MaximumPathBytes,
                "Storage path is invalid", "Storage path exceeds its resource limit");

        internal static string PathResult(string? text)
        {
            if (text == null) throw Data("Storage host returned no path");
            return ValidateText(text, MaximumPathChars, MaximumPathBytes, false,
                "Storage host returned an invalid path",
                "Storage host path exceeds its resource limit");
        }

        internal static string PathFragmentResult(string? text)
        {
            if (text == null) throw Data("Storage host returned no path fragment");
            return ValidateText(text, MaximumPathChars, MaximumPathBytes, true,
                "Storage host returned an invalid path fragment",
                "Storage host path fragment exceeds its resource limit");
        }

        internal static MacroValue PathList(IReadOnlyList<string>? paths)
        {
            if (paths == null) throw Data("Storage host returned no path list");
            int count;
            try { count = paths.Count; }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                throw Data("Storage host returned an invalid path list");
            }
            if (count < 0 || count > MaximumListEntries)
                throw Budget("Storage path list exceeds its entry limit");
            var values = new string[count];
            int bytes = 0;
            for (int i = 0; i < count; i++)
            {
                string value;
                try { value = paths[i]; }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    throw Data("Storage host returned an invalid path list");
                }
                value = PathResult(value);
                int added = Utf8Bytes(value);
                if (added > MaximumListBytes - bytes)
                    throw Budget("Storage path list exceeds its text limit");
                bytes += added;
                values[i] = value;
            }
            Array.Sort(values, StringComparer.Ordinal);
            var result = new MacroValue[values.Length];
            for (int i = 0; i < values.Length; i++) result[i] = MacroValue.From(values[i]);
            return MacroValue.FromArray(result);
        }

        internal static string Name(MacroValue value)
            => ValidateString(value, MaximumNameChars, MaximumNameBytes,
                "Persistent value name is invalid", "Persistent value name exceeds its resource limit");

        internal static string InputText(MacroValue value)
        {
            string text;
            try { text = value.AsString(); }
            catch (InvalidOperationException) { throw Data("Storage text must be a string"); }
            EnsureUtf8Text(text);
            return text;
        }

        internal static string ResultText(string? text)
        {
            if (text == null) throw Data("Storage host returned no text");
            EnsureUtf8Text(text);
            return text;
        }

        internal static void PersistentValue(MacroValue? value)
        {
            if (value == null || value.Kind == MacroValueKind.Unit)
                throw Data("Persistent storage requires a normal value");
            int elements = 0;
            long size;
            try { size = Measure(value, 0, ref elements); }
            catch (EncoderFallbackException) { throw Data("Persistent value contains invalid Unicode"); }
            if (size < 0 || size > MaximumValueBytes)
                throw Budget("Persistent value exceeds its resource limit");
        }

        internal static int Utf8Bytes(string text)
        {
            try { return StrictUtf8.GetByteCount(text); }
            catch (EncoderFallbackException) { throw Data("Text contains invalid Unicode"); }
        }

        private static string ValidateString(MacroValue value, int maxChars, int maxBytes,
            string invalidMessage, string budgetMessage)
        {
            string text;
            try { text = value.AsString(); }
            catch (InvalidOperationException) { throw Data(invalidMessage); }
            return ValidateText(text, maxChars, maxBytes, false, invalidMessage, budgetMessage);
        }

        private static string ValidateText(string text, int maxChars, int maxBytes,
            bool allowEmpty, string invalidMessage, string budgetMessage)
        {
            if (!allowEmpty && text.Length == 0) throw Data(invalidMessage);
            int bytes;
            try { bytes = StrictUtf8.GetByteCount(text); }
            catch (EncoderFallbackException) { throw Data(invalidMessage); }
            if (text.Length > maxChars || bytes > maxBytes) throw Budget(budgetMessage);
            return text;
        }

        private static void EnsureUtf8Text(string text)
        {
            int bytes;
            try { bytes = StrictUtf8.GetByteCount(text); }
            catch (EncoderFallbackException) { throw Data("Storage text contains invalid Unicode"); }
            if (bytes > MaximumTextBytes)
                throw Budget("Storage text exceeds its resource limit");
        }

        private static long Measure(MacroValue value, int depth, ref int elements)
        {
            if (depth > MaximumValueDepth) return -1;
            switch (value.Kind)
            {
                case MacroValueKind.Number:
                case MacroValueKind.Bool:
                case MacroValueKind.Duration:
                    return 16;
                case MacroValueKind.String:
                    return 16L + StrictUtf8.GetByteCount(value.AsString());
                case MacroValueKind.Array:
                    {
                        var items = value.AsArray();
                        if (items.Count > MaximumValueElements - elements) return -1;
                        elements += items.Count;
                        long total = 16L + 8L * items.Count;
                        foreach (var item in items)
                        {
                            long child = Measure(item, depth + 1, ref elements);
                            if (child < 0 || (total += child) > MaximumValueBytes) return -1;
                        }
                        return total;
                    }
                case MacroValueKind.Dictionary:
                    {
                        var map = value.AsDictionary();
                        if (map.Count > MaximumValueElements - elements) return -1;
                        elements += map.Count;
                        long total = 16L + 16L * map.Count;
                        foreach (var pair in map)
                        {
                            long child = Measure(pair.Value, depth + 1, ref elements);
                            if (child < 0) return -1;
                            total += StrictUtf8.GetByteCount(pair.Key) + child;
                            if (total > MaximumValueBytes) return -1;
                        }
                        return total;
                    }
                default:
                    return -1;
            }
        }

        internal static ProviderCommandException Data(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-STORAGE-DATA", message);

        internal static ProviderCommandException Json(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-STORAGE-JSON", message);

        internal static ProviderCommandException Budget(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-STORAGE-BUDGET", message);
    }
}
