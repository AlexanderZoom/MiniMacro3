using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: minimacro2 <script.mm2> [entryName] [--arg=string:value|number:value|bool:true|duration:250ms] [--max-host-ops=N] [--max-wait-ms=N] [--max-live-bindings=N] [--max-live-bytes=N] [--trace]");
    return 2;
}
// The v2 CLI executes only textual .mm2 input. Historic XML must go through
// the host-owned legacy router; never reinterpret old documents as new syntax.
if (string.Equals(Path.GetExtension(args[0]), ".xml", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("MM2-E-LEGACY-ROUTE: Stored XML must be routed by its owning host");
    return 2;
}
if (!CliRunOptions.TryParse(args.Skip(1).ToArray(), out var options))
{
    Console.Error.WriteLine("MM2-E-CLI-ARG: Invalid entry arguments or execution limits");
    return 2;
}
var runOptions = options!;
var registry = new CommandRegistry();
byte[] sourceBytes;
try
{
    // Do not use ReadAllTextAsync: BOM auto-detection can silently accept UTF-16.
    if (new FileInfo(args[0]).Length > 4 * 1024 * 1024)
    {
        Console.Error.WriteLine("MM2-E-SOURCE-BUDGET: Input exceeds 4 MiB");
        return 2;
    }
    byte[] bytes = await File.ReadAllBytesAsync(args[0]);
    if (bytes.Length > 4 * 1024 * 1024)
    {
        Console.Error.WriteLine("MM2-E-SOURCE-BUDGET: Input exceeds 4 MiB");
        return 2;
    }
    sourceBytes = bytes;
}
catch (IOException)
{
    Console.Error.WriteLine("MM2-E-SOURCE-IO: Unable to read source file");
    return 2;
}
catch (UnauthorizedAccessException)
{
    Console.Error.WriteLine("MM2-E-SOURCE-IO: Source file access denied");
    return 2;
}
var compiled = new MacroCompiler().CompileUtf8(sourceBytes, registry, args[0]);
foreach (var error in compiled.Diagnostics) Console.Error.WriteLine(error);
if (!compiled.Success)
    return compiled.Diagnostics.Any(d => d.Code == "MM2-E-SOURCE-ENCODING"
        || d.Code == "MM2-E-SOURCE-BUDGET"
        || d.Code == "MM2-E-TOKEN-BUDGET"
        || d.Code == "MM2-E-DIAGNOSTIC-BUDGET") ? 2 : 1;
var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new ConsoleHost(),
    runOptions.EntryName, entryArguments: runOptions.EntryArguments,
    maxHostOperations: runOptions.MaxHostOperations, maxRequestedWait: runOptions.MaxRequestedWait,
    captureTrace: runOptions.CaptureTrace,
    maxLiveBindings: runOptions.MaxLiveBindings, maxLiveStringBytes: runOptions.MaxLiveStringBytes);
Console.WriteLine($"{result.Status}: {result.Value} {result.ErrorCode} {result.ErrorMessage} RunId={result.RunId:D}");
if (runOptions.CaptureTrace)
{
    foreach (var entry in result.Trace)
        Console.WriteLine($"TRACE {entry.Kind} {entry.Span?.ToString() ?? "-"} "
            + $"{entry.ProviderId ?? "-"}/{entry.CommandId ?? "-"}");
    Console.WriteLine($"TRACE_SUMMARY events={result.Trace.Count} truncated={result.TraceTruncated} "
        + $"steps={result.Usage.Steps} hostOps={result.Usage.HostOperations} "
        + $"waitTicks={result.Usage.RequestedWait.Ticks} "
        + $"peakBindings={result.Usage.PeakLiveBindings} "
        + $"peakStringBytes={result.Usage.PeakLiveStringBytes} "
        + $"hostCompleted={result.Usage.CompletedHostOperations} "
        + $"actions={result.Usage.ActionAttempts} functions={result.Usage.FunctionAttempts} "
        + $"waits={result.Usage.WaitAttempts} logs={result.Usage.LogAttempts}");
}
return result.Status == MacroRunStatus.Completed ? 0 : 1;

sealed class ConsoleHost : IExecutionHost
{
    public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
    public Task WaitAsync(TimeSpan value, CancellationToken token) => Task.Delay(value, token);
    public Task LogAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Console.WriteLine(text);
        return Task.CompletedTask;
    }
}
