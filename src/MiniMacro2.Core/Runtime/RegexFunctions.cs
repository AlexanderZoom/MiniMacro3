using System;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Bounded regular-expression helpers for the optional language built-ins.</summary>
    internal static class RegexFunctions
    {
        internal const int MaxPatternChars = 4096;
        internal const int MaxReplacementMatches = 4096;
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan ReplaceLoopTimeout = TimeSpan.FromMilliseconds(500);

        internal static MacroValue Match(string input, string pattern, SourceSpan span)
        {
            var regex = Create(pattern, span);
            try
            {
                return MacroValue.From(regex.IsMatch(input));
            }
            catch (RegexMatchTimeoutException error)
            {
                throw Timeout(span, error);
            }
        }

        internal static MacroValue Extract(string input, string pattern, SourceSpan span)
        {
            var regex = Create(pattern, span);
            try
            {
                var match = regex.Match(input);
                return MacroValue.From(match.Success ? match.Value : "");
            }
            catch (RegexMatchTimeoutException error)
            {
                throw Timeout(span, error);
            }
        }

        internal static MacroValue Replace(string input, string pattern, string replacement,
            SourceSpan span)
        {
            var regex = Create(pattern, span);
            var builder = new StringBuilder();
            int bytes = 0;
            int replacementBytes = Encoding.UTF8.GetByteCount(replacement);
            int previousEnd = 0;
            int matches = 0;
            long started = Stopwatch.GetTimestamp();
            try
            {
                System.Text.RegularExpressions.Match match = regex.Match(input);
                while (match.Success)
                {
                    EnsureReplaceDeadline(started, span);
                    if (++matches > MaxReplacementMatches)
                        throw new MacroFault("MM2-E-REGEX-BUDGET",
                            "Regular expression replacement match limit exceeded", span);
                    AppendSource(builder, input, previousEnd, match.Index - previousEnd,
                        span, ref bytes);
                    AppendKnownBytes(builder, replacement, replacementBytes, span, ref bytes);
                    previousEnd = match.Index + match.Length;
                    match = match.NextMatch();
                }
                EnsureReplaceDeadline(started, span);
                AppendSource(builder, input, previousEnd, input.Length - previousEnd,
                    span, ref bytes);
                return MacroValue.From(builder.ToString());
            }
            catch (RegexMatchTimeoutException error)
            {
                throw Timeout(span, error);
            }
        }

        private static Regex Create(string pattern, SourceSpan span)
        {
            if (pattern.Length > MaxPatternChars)
                throw new MacroFault("MM2-E-REGEX-BUDGET",
                    "Regular expression pattern exceeds size limit", span);
            try
            {
                return new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException error)
            {
                throw new MacroFault("MM2-E-REGEX", "Invalid regular expression pattern",
                    span, error);
            }
        }

        private static MacroFault Timeout(SourceSpan span, Exception error)
            => new MacroFault("MM2-E-REGEX-TIMEOUT",
                "Regular expression evaluation exceeded its time limit", span, error);

        private static void EnsureReplaceDeadline(long started, SourceSpan span)
        {
            long elapsedTicks = Stopwatch.GetTimestamp() - started;
            double elapsedSeconds = elapsedTicks / (double)Stopwatch.Frequency;
            if (elapsedSeconds > ReplaceLoopTimeout.TotalSeconds)
                throw new MacroFault("MM2-E-REGEX-TIMEOUT",
                    "Regular expression replacement exceeded its total time limit", span);
        }

        private static void AppendSource(StringBuilder builder, string source,
            int start, int count, SourceSpan span, ref int bytes)
        {
            if (count == 0) return;
            string segment = source.Substring(start, count);
            int added = Encoding.UTF8.GetByteCount(segment);
            AppendKnownBytes(builder, segment, added, span, ref bytes);
        }

        private static void AppendKnownBytes(StringBuilder builder, string value, int added,
            SourceSpan span, ref int bytes)
        {
            if (added > ExecutionResourceBudget.DefaultStringBytes - bytes)
                throw new MacroFault("MM2-E-STRING-BUDGET",
                    "String exceeds the execution size limit", span);
            builder.Append(value);
            bytes += added;
        }
    }
}
