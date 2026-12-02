using System;
using System.Collections.Generic;
using System.Globalization;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Session-aware time functions layered over the existing clocks.</summary>
    internal static class TimeFunctions
    {
        private const int MaxDateTimeFormatChars = 4096;

        internal static bool IsBuiltin(string name)
        {
            switch (name)
            {
                case "ticks":
                case "hour":
                case "minute":
                case "second":
                case "day":
                case "month":
                case "year":
                case "weekday":
                case "datetime":
                    return true;
                default:
                    return false;
            }
        }

        internal static void ArgumentRange(string name, out int min, out int max)
        {
            if (name == "datetime")
            {
                min = 1;
                max = 1;
                return;
            }
            min = 0;
            max = 0;
        }

        internal static MacroValue Invoke(string name, IReadOnlyList<MacroValue> args,
            ExecutionClock monotonicClock, IExecutionHost host, SourceSpan span)
        {
            ArgumentRange(name, out int min, out int max);
            if (args.Count < min || args.Count > max)
                throw new MacroFault("MM2-E-ARGCOUNT", "Invalid time function arguments", span);
            if (name == "ticks")
                return MacroValue.From(monotonicClock.Read(span).TotalMilliseconds);

            DateTimeOffset now = ReadWallClock(host, span);
            switch (name)
            {
                case "hour": return MacroValue.From((double)now.Hour);
                case "minute": return MacroValue.From((double)now.Minute);
                case "second": return MacroValue.From((double)now.Second);
                case "day": return MacroValue.From((double)now.Day);
                case "month": return MacroValue.From((double)now.Month);
                case "year": return MacroValue.From((double)now.Year);
                case "weekday":
                    int dayOfWeek = (int)now.DayOfWeek;
                    return MacroValue.From((double)(dayOfWeek == 0 ? 7 : dayOfWeek));
                case "datetime":
                    return FormatDateTime(now, args[0].AsString(), span);
                default:
                    throw new MacroFault("MM2-E-TYPE", "Unknown time function", span);
            }
        }

        private static DateTimeOffset ReadWallClock(IExecutionHost host, SourceSpan span)
        {
            try
            {
                return host is IWallClock wallClock
                    ? wallClock.CurrentTime
                    : DateTimeOffset.UtcNow;
            }
            catch (Exception error)
            {
                throw new MacroFault("MM2-E-CLOCK", "Host wall clock failed", span, error);
            }
        }

        private static MacroValue FormatDateTime(DateTimeOffset value, string format,
            SourceSpan span)
        {
            if (format.Length > MaxDateTimeFormatChars)
                throw new MacroFault("MM2-E-STRING-BUDGET",
                    "Date/time format exceeds the size limit", span);
            try
            {
                return MacroValue.From(value.ToString(format, CultureInfo.InvariantCulture));
            }
            catch (FormatException error)
            {
                throw new MacroFault("MM2-E-TIME-FORMAT",
                    "Invalid date/time format", span, error);
            }
        }
    }
}
