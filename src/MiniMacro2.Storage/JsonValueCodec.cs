using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Storage
{
    internal static class JsonValueCodec
    {
        internal static MacroValue Parse(string text)
        {
            if (text == null) throw StorageValueLimits.Json("JSON text is missing");
            if (StorageValueLimits.Utf8Bytes(text) > StorageValueLimits.MaximumTextBytes)
                throw StorageValueLimits.Budget("JSON input exceeds its resource limit");
            try
            {
                var parser = new Parser(text);
                return parser.ParseDocument();
            }
            catch (MiniMacro2.Core.Hosting.ProviderCommandException) { throw; }
            catch (Exception error) when (error is FormatException || error is OverflowException
                || error is ArgumentException || error is InvalidOperationException)
            {
                throw StorageValueLimits.Json("Invalid JSON value");
            }
        }

        internal static string Stringify(MacroValue value)
        {
            if (value == null) throw StorageValueLimits.Json("JSON value is missing");
            var writer = new Writer();
            writer.AppendValue(value, 0);
            return writer.Finish();
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _index;
            private int _elements;

            internal Parser(string text) { _text = text; }

            internal MacroValue ParseDocument()
            {
                SkipWhite();
                MacroValue value = ParseValue(0);
                SkipWhite();
                if (_index != _text.Length) Fail();
                return value;
            }

            private MacroValue ParseValue(int depth)
            {
                SkipWhite();
                if (_index >= _text.Length) Fail();
                char c = _text[_index];
                if (c == '"') return MacroValue.From(ParseString());
                if (c == '{') return ParseObject(depth);
                if (c == '[') return ParseArray(depth);
                if (c == 't') { ExpectWord("true"); return MacroValue.From(true); }
                if (c == 'f') { ExpectWord("false"); return MacroValue.From(false); }
                if (c == 'n') throw StorageValueLimits.Json("JSON null is not a MiniMacro2 value");
                if (c == '-' || c >= '0' && c <= '9') return ParseNumber();
                Fail();
                return MacroValue.Unit;
            }

            private MacroValue ParseArray(int depth)
            {
                RequireDepth(depth);
                _index++;
                SkipWhite();
                var values = new List<MacroValue>();
                if (Take(']')) return MacroValue.FromArray(values);
                while (true)
                {
                    AddElement();
                    values.Add(ParseValue(depth + 1));
                    SkipWhite();
                    if (Take(']')) break;
                    Expect(',');
                    SkipWhite();
                }
                return MacroValue.FromArray(values);
            }

            private MacroValue ParseObject(int depth)
            {
                RequireDepth(depth);
                _index++;
                SkipWhite();
                var values = new SortedDictionary<string, MacroValue>(StringComparer.Ordinal);
                if (Take('}')) return MacroValue.FromDictionary(values);
                while (true)
                {
                    if (_index >= _text.Length || _text[_index] != '"') Fail();
                    string key = ParseString();
                    if (values.ContainsKey(key))
                        throw StorageValueLimits.Json("JSON object contains a duplicate key");
                    SkipWhite();
                    Expect(':');
                    AddElement();
                    values.Add(key, ParseValue(depth + 1));
                    SkipWhite();
                    if (Take('}')) break;
                    Expect(',');
                    SkipWhite();
                }
                return MacroValue.FromDictionary(values);
            }

            private MacroValue ParseNumber()
            {
                int start = _index;
                if (Take('-') && _index >= _text.Length) Fail();
                if (Take('0'))
                {
                    if (_index < _text.Length && IsDigit(_text[_index])) Fail();
                }
                else
                {
                    if (_index >= _text.Length || _text[_index] < '1' || _text[_index] > '9') Fail();
                    while (_index < _text.Length && IsDigit(_text[_index])) _index++;
                }
                if (Take('.'))
                {
                    if (_index >= _text.Length || !IsDigit(_text[_index])) Fail();
                    while (_index < _text.Length && IsDigit(_text[_index])) _index++;
                }
                if (_index < _text.Length && (_text[_index] == 'e' || _text[_index] == 'E'))
                {
                    _index++;
                    if (_index < _text.Length && (_text[_index] == '+' || _text[_index] == '-')) _index++;
                    if (_index >= _text.Length || !IsDigit(_text[_index])) Fail();
                    while (_index < _text.Length && IsDigit(_text[_index])) _index++;
                }
                string token = _text.Substring(start, _index - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double value) || double.IsNaN(value) || double.IsInfinity(value))
                    Fail();
                return MacroValue.From(value);
            }

            private string ParseString()
            {
                Expect('"');
                var builder = new StringBuilder();
                while (_index < _text.Length)
                {
                    char c = _text[_index++];
                    if (c == '"') return builder.ToString();
                    if (c < 0x20) Fail();
                    if (c != '\\')
                    {
                        if (char.IsHighSurrogate(c))
                        {
                            if (_index >= _text.Length || !char.IsLowSurrogate(_text[_index])) Fail();
                            builder.Append(c);
                            builder.Append(_text[_index++]);
                        }
                        else
                        {
                            if (char.IsLowSurrogate(c)) Fail();
                            builder.Append(c);
                        }
                        continue;
                    }
                    if (_index >= _text.Length) Fail();
                    char escape = _text[_index++];
                    switch (escape)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u':
                            AppendUnicodeEscape(builder);
                            break;
                        default:
                            Fail();
                            break;
                    }
                }
                Fail();
                return "";
            }

            private void AppendUnicodeEscape(StringBuilder builder)
            {
                int first = ReadHex4();
                char high = (char)first;
                if (char.IsHighSurrogate(high))
                {
                    if (_index + 6 > _text.Length || _text[_index] != '\\'
                        || _text[_index + 1] != 'u') Fail();
                    _index += 2;
                    char low = (char)ReadHex4();
                    if (!char.IsLowSurrogate(low)) Fail();
                    builder.Append(high);
                    builder.Append(low);
                }
                else
                {
                    if (char.IsLowSurrogate(high)) Fail();
                    builder.Append(high);
                }
            }

            private int ReadHex4()
            {
                if (_index + 4 > _text.Length) Fail();
                int value = 0;
                for (int i = 0; i < 4; i++)
                {
                    int digit = Hex(_text[_index++]);
                    if (digit < 0) Fail();
                    value = value * 16 + digit;
                }
                return value;
            }

            private void RequireDepth(int depth)
            {
                if (depth >= StorageValueLimits.MaximumValueDepth)
                    throw StorageValueLimits.Budget("JSON nesting exceeds its resource limit");
            }

            private void AddElement()
            {
                if (++_elements > StorageValueLimits.MaximumValueElements)
                    throw StorageValueLimits.Budget("JSON element count exceeds its resource limit");
            }

            private void ExpectWord(string word)
            {
                if (_index + word.Length > _text.Length ||
                    !string.Equals(_text.Substring(_index, word.Length), word,
                        StringComparison.Ordinal)) Fail();
                _index += word.Length;
            }

            private void SkipWhite()
            {
                while (_index < _text.Length)
                {
                    char c = _text[_index];
                    if (c != ' ' && c != '\t' && c != '\r' && c != '\n') break;
                    _index++;
                }
            }

            private bool Take(char c)
            {
                if (_index < _text.Length && _text[_index] == c)
                {
                    _index++;
                    return true;
                }
                return false;
            }

            private void Expect(char c)
            {
                if (!Take(c)) Fail();
            }

            private static bool IsDigit(char c) => c >= '0' && c <= '9';

            private static int Hex(char c)
            {
                if (c >= '0' && c <= '9') return c - '0';
                if (c >= 'a' && c <= 'f') return c - 'a' + 10;
                if (c >= 'A' && c <= 'F') return c - 'A' + 10;
                return -1;
            }

            private static void Fail() => throw StorageValueLimits.Json("Invalid JSON syntax");
        }

        private sealed class Writer
        {
            private readonly StringBuilder _builder = new StringBuilder();
            private int _utf8Bytes;
            private int _elements;

            internal string Finish() => _builder.ToString();

            internal void AppendValue(MacroValue value, int depth)
            {
                switch (value.Kind)
                {
                    case MacroValueKind.Number:
                        AppendAscii(value.AsNumber().ToString("R", CultureInfo.InvariantCulture));
                        break;
                    case MacroValueKind.Bool:
                        AppendAscii(value.AsBool() ? "true" : "false");
                        break;
                    case MacroValueKind.String:
                        AppendString(value.AsString());
                        break;
                    case MacroValueKind.Array:
                        RequireDepth(depth);
                        AppendAscii("[");
                        var array = value.AsArray();
                        for (int i = 0; i < array.Count; i++)
                        {
                            AddElement();
                            if (i != 0) AppendAscii(",");
                            AppendValue(array[i], depth + 1);
                        }
                        AppendAscii("]");
                        break;
                    case MacroValueKind.Dictionary:
                        RequireDepth(depth);
                        AppendAscii("{");
                        bool first = true;
                        foreach (var pair in value.AsDictionary())
                        {
                            AddElement();
                            if (!first) AppendAscii(",");
                            first = false;
                            AppendString(pair.Key);
                            AppendAscii(":");
                            AppendValue(pair.Value, depth + 1);
                        }
                        AppendAscii("}");
                        break;
                    default:
                        throw StorageValueLimits.Json(
                            "JSON supports number, bool, string, array and dictionary values");
                }
            }

            private void AppendString(string text)
            {
                AppendAscii("\"");
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    switch (c)
                    {
                        case '"': AppendAscii("\\\""); break;
                        case '\\': AppendAscii("\\\\"); break;
                        case '\b': AppendAscii("\\b"); break;
                        case '\f': AppendAscii("\\f"); break;
                        case '\n': AppendAscii("\\n"); break;
                        case '\r': AppendAscii("\\r"); break;
                        case '\t': AppendAscii("\\t"); break;
                        default:
                            if (c < 0x20)
                            {
                                AppendAscii("\\u" + ((int)c).ToString("x4",
                                    CultureInfo.InvariantCulture));
                            }
                            else if (char.IsHighSurrogate(c))
                            {
                                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                                    throw StorageValueLimits.Json("JSON string contains invalid Unicode");
                                AppendUnicode(new string(new[] { c, text[++i] }));
                            }
                            else
                            {
                                if (char.IsLowSurrogate(c))
                                    throw StorageValueLimits.Json("JSON string contains invalid Unicode");
                                AppendUnicode(c.ToString());
                            }
                            break;
                    }
                }
                AppendAscii("\"");
            }

            private void AppendAscii(string text)
            {
                checked { _utf8Bytes += text.Length; }
                if (_utf8Bytes > StorageValueLimits.MaximumTextBytes)
                    throw StorageValueLimits.Budget("JSON output exceeds its resource limit");
                _builder.Append(text);
            }

            private void AppendUnicode(string text)
            {
                int bytes = StorageValueLimits.Utf8Bytes(text);
                checked { _utf8Bytes += bytes; }
                if (_utf8Bytes > StorageValueLimits.MaximumTextBytes)
                    throw StorageValueLimits.Budget("JSON output exceeds its resource limit");
                _builder.Append(text);
            }

            private void RequireDepth(int depth)
            {
                if (depth >= StorageValueLimits.MaximumValueDepth)
                    throw StorageValueLimits.Budget("JSON nesting exceeds its resource limit");
            }

            private void AddElement()
            {
                if (++_elements > StorageValueLimits.MaximumValueElements)
                    throw StorageValueLimits.Budget("JSON element count exceeds its resource limit");
            }
        }
    }
}
