using System.Globalization;
using MiniMacro2.Core.Runtime;

/// <summary>Strict, side-effect-free CLI validation of per-run host quotas.</summary>
internal sealed class CliRunOptions
{
    private CliRunOptions(string? entryName, MacroValue[] entryArguments,
        int maxHostOperations, TimeSpan maxRequestedWait, bool captureTrace,
        int maxLiveBindings, int maxLiveStringBytes)
    {
        EntryName = entryName;
        EntryArguments = entryArguments;
        MaxHostOperations = maxHostOperations;
        MaxRequestedWait = maxRequestedWait;
        CaptureTrace = captureTrace;
        MaxLiveBindings = maxLiveBindings;
        MaxLiveStringBytes = maxLiveStringBytes;
    }

    internal string? EntryName { get; }
    internal MacroValue[] EntryArguments { get; }
    internal int MaxHostOperations { get; }
    internal TimeSpan MaxRequestedWait { get; }
    internal bool CaptureTrace { get; }
    internal int MaxLiveBindings { get; }
    internal int MaxLiveStringBytes { get; }

    internal static bool TryParse(string[] args, out CliRunOptions? options)
    {
        options = null;
        string? entryName = null;
        int index = 0;
        if (args.Length != 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
        {
            entryName = args[0];
            index = 1;
        }
        var entryArgs = new List<string>();
        int hostOperations = 10_000;
        int waitMilliseconds = 600_000;
        int liveBindings = 4096, liveBytes = 8_388_608;
        bool hostSpecified = false, waitSpecified = false, traceSpecified = false;
        bool bindingsSpecified = false, bytesSpecified = false;
        for (; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg.StartsWith("--arg=", StringComparison.Ordinal))
            {
                if (entryName == null) return false;
                entryArgs.Add(arg);
            }
            else if (arg.StartsWith("--max-host-ops=", StringComparison.Ordinal))
            {
                if (hostSpecified || !TryLimit(arg.Substring("--max-host-ops=".Length), 10_000,
                    out hostOperations)) return false;
                hostSpecified = true;
            }
            else if (arg.StartsWith("--max-wait-ms=", StringComparison.Ordinal))
            {
                if (waitSpecified || !TryLimit(arg.Substring("--max-wait-ms=".Length), 600_000,
                    out waitMilliseconds)) return false;
                waitSpecified = true;
            }
            else if (arg.StartsWith("--max-live-bindings=", StringComparison.Ordinal))
            {
                if (bindingsSpecified || !TryLimit(arg.Substring("--max-live-bindings=".Length),
                    4096, out liveBindings)) return false;
                bindingsSpecified = true;
            }
            else if (arg.StartsWith("--max-live-bytes=", StringComparison.Ordinal))
            {
                if (bytesSpecified || !TryLimit(arg.Substring("--max-live-bytes=".Length),
                    8_388_608, out liveBytes)) return false;
                bytesSpecified = true;
            }
            else if (arg == "--trace")
            {
                if (traceSpecified) return false;
                traceSpecified = true;
            }
            else return false;
        }
        if (!CliEntryArguments.TryParse(entryArgs.ToArray(), out var values)) return false;
        options = new CliRunOptions(entryName, values, hostOperations,
            TimeSpan.FromMilliseconds(waitMilliseconds), traceSpecified, liveBindings, liveBytes);
        return true;
    }

    private static bool TryLimit(string text, int maximum, out int value)
    {
        value = 0;
        if (text.Length == 0 || text.Any(c => c < '0' || c > '9')) return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 1 && value <= maximum;
    }
}
