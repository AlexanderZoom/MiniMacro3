using System;

namespace MiniMacro2.Core.Syntax
{
    /// <summary>Exact base-10 duration conversion with bounded memory and no floating-point rounding.</summary>
    internal static class DurationLiteralParser
    {
        private static readonly long MaxWholeMilliseconds = TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond;

        internal static bool TryParseText(string text, out TimeSpan duration)
        {
            duration = default;
            if (string.IsNullOrEmpty(text) ||
                text.Length > SyntaxResourceLimits.MaxNumericLiteralCodeUnits + 3)
                return false;

            int offset = 0;
            while (offset < text.Length && IsAsciiDigit(text[offset])) offset++;
            if (offset == 0) return false;
            if (offset < text.Length && text[offset] == '.')
            {
                int fractionStart = ++offset;
                while (offset < text.Length && IsAsciiDigit(text[offset])) offset++;
                if (offset == fractionStart) return false;
            }

            int numericLength = offset;
            if (numericLength > SyntaxResourceLimits.MaxNumericLiteralCodeUnits)
                return false;

            int factor;
            string unit = text.Substring(offset);
            switch (unit)
            {
                case "ms": factor = 1; break;
                case "s": factor = 1000; break;
                case "min": factor = 60000; break;
                default: return false;
            }

            return TryParse(text.Substring(0, numericLength), factor, out duration);
        }

        private static bool IsAsciiDigit(char value) => value >= '0' && value <= '9';

        internal static bool TryParse(string numeric, int millisecondsPerUnit, out TimeSpan duration)
        {
            duration = default;
            int point = numeric.IndexOf('.');
            int fractionDigits = point < 0 ? 0 : numeric.Length - point - 1;
            // Multiply the literal's decimal coefficient by the integral unit factor.
            // Its decimal scale remains unchanged; the first fractional digit decides
            // half-away-from-zero rounding without a binary or decimal precision cap.
            var product = new char[numeric.Length + 6];
            int write = product.Length - 1;
            int carry = 0;
            for (int i = numeric.Length - 1; i >= 0; i--)
            {
                if (numeric[i] == '.') continue;
                int multiplied = (numeric[i] - '0') * millisecondsPerUnit + carry;
                product[write--] = (char)('0' + multiplied % 10);
                carry = multiplied / 10;
            }
            while (carry > 0)
            {
                product[write--] = (char)('0' + carry % 10);
                carry /= 10;
            }
            int first = write + 1;
            int integerEnd = product.Length - fractionDigits;
            long wholeMilliseconds = 0;
            for (int i = first; i < integerEnd; i++)
            {
                int digit = product[i] - '0';
                if (wholeMilliseconds > (MaxWholeMilliseconds - digit) / 10)
                    return false;
                wholeMilliseconds = wholeMilliseconds * 10 + digit;
            }
            if (fractionDigits > 0 && product[integerEnd] >= '5')
            {
                if (wholeMilliseconds == MaxWholeMilliseconds) return false;
                wholeMilliseconds++;
            }
            duration = TimeSpan.FromTicks(wholeMilliseconds * TimeSpan.TicksPerMillisecond);
            return true;
        }
    }
}
