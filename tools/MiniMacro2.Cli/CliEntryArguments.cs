using System.Globalization;
using MiniMacro2.Core.Runtime;

/// <summary>Small headless-only adapter from explicitly typed CLI literals to Core values.</summary>
internal static class CliEntryArguments
{
    internal static bool TryParse(string[] args, out MacroValue[] values)
    {
        values = Array.Empty<MacroValue>();
        if (args.Length > 16) return false;
        var parsed = new List<MacroValue>(args.Length);
        foreach (string arg in args)
        {
            if (!arg.StartsWith("--arg=", StringComparison.Ordinal)) return false;
            string literal = arg.Substring("--arg=".Length);
            int separator = literal.IndexOf(':');
            if (separator <= 0) return false;
            string kind = literal.Substring(0, separator);
            string text = literal.Substring(separator + 1);
            if (!TryValue(kind, text, out var value)) return false;
            parsed.Add(value!);
        }
        values = parsed.ToArray();
        return true;
    }

    private static bool TryValue(string kind, string text, out MacroValue? value)
    {
        value = null;
        try
        {
            switch (kind)
            {
                case "string": value = MacroValue.From(text); return true;
                case "bool":
                    if (text != "true" && text != "false") return false;
                    value = MacroValue.From(text == "true"); return true;
                case "number":
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        return false;
                    value = MacroValue.From(number); return true;
                case "duration":
                    if (!TryDuration(text, out var duration)) return false;
                    value = MacroValue.From(duration); return true;
                default: return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException || ex is ArithmeticException || ex is OverflowException)
        {
            return false;
        }
    }

    private static bool TryDuration(string text, out TimeSpan duration)
    {
        duration = default;
        string suffix = text.EndsWith("min", StringComparison.Ordinal) ? "min"
            : text.EndsWith("ms", StringComparison.Ordinal) ? "ms"
            : text.EndsWith("s", StringComparison.Ordinal) ? "s" : "";
        if (suffix.Length == 0) return false;
        string numeric = text.Substring(0, text.Length - suffix.Length);
        if (!double.TryParse(numeric, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double amount) || amount < 0) return false;
        double milliseconds = amount * (suffix == "min" ? 60_000 : suffix == "s" ? 1_000 : 1);
        if (double.IsInfinity(milliseconds) || milliseconds > TimeSpan.MaxValue.TotalMilliseconds)
            return false;
        duration = TimeSpan.FromMilliseconds(milliseconds);
        return true;
    }
}
