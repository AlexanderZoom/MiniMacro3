using System;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    /// <summary>Map a strict UTF-8 decoder failure onto a source-oriented diagnostic.
    /// Positions use the same UTF-16 offsets and CR/LF semantics as Lexer.</summary>
    internal static class Utf8SourceLocation
    {
        /// <summary>Locate the first malformed UTF-16 code unit in a string source.</summary>
        internal static SourceSpan AtInvalidUtf16(string source, string file)
        {
            for (int i = 0; i < source.Length; i++)
            {
                if (char.IsHighSurrogate(source[i]))
                {
                    if (i + 1 >= source.Length || !char.IsLowSurrogate(source[i + 1]))
                        return AtUtf16Offset(source, i, file);
                    i++; // A valid pair occupies two UTF-16 columns.
                }
                else if (char.IsLowSurrogate(source[i]))
                    return AtUtf16Offset(source, i, file);
            }
            // The compiler calls this only after a strict encoder failure.
            return new SourceSpan(file, 1, 1, 0, 0);
        }

        internal static SourceSpan AtFailure(byte[] bytes, DecoderFallbackException error, string file)
        {
            // The decoder reports the beginning of its invalid byte sequence.
            // A truncated prefix may be reported after the sequence began; step
            // backwards at most three UTF-8 bytes to a decodable boundary.
            int invalidByte = Math.Max(0, Math.Min(bytes.Length, error.Index));
            int prefixLength = invalidByte;
            string prefix = "";
            for (int retreat = 0; retreat <= 3 && prefixLength >= 0; retreat++, prefixLength--)
            {
                try
                {
                    prefix = new UTF8Encoding(false, true).GetString(bytes, 0, prefixLength);
                    break;
                }
                catch (DecoderFallbackException) { }
            }
            return AtUtf16Offset(prefix, prefix.Length, file);
        }

        /// <summary>Shared location calculation: CRLF is one line break and
        /// columns/offsets count UTF-16 code units, not Unicode scalar values.</summary>
        private static SourceSpan AtUtf16Offset(string source, int offset, string file)
        {
            int line = 1, column = 1;
            for (int i = 0; i < offset; i++)
            {
                char c = source[i];
                if (c == '\r')
                {
                    if (i + 1 < offset && source[i + 1] == '\n') i++;
                    line++;
                    column = 1;
                }
                else if (c == '\n') { line++; column = 1; }
                else column++;
            }
            return new SourceSpan(file, line, column, offset, 1);
        }
    }
}
