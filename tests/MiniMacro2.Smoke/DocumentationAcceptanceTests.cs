using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class DocumentationAcceptanceTests
{
    private static void Require(bool predicate, string reason)
    {
        if (!predicate) throw new InvalidOperationException(reason);
    }

    private static string Example(string path) => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Examples", path));

    public static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("DOC-01 one-command quickstart source executes exact count trace", async () =>
        {
            var host = new RecordingHost();
            var registry = new CommandRegistry();
            var parsed = new MacroCompiler().Compile(Example("hello.mm2"), registry);
            Require(parsed.Success, "quickstart must compile");
            var result = await new MacroRuntime().RunAsync(parsed.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed, "quickstart status");
            Require(host.Trace.SequenceEqual(new[] { "LOG:Count: 1", "LOG:Count: 2", "LOG:Count: 3" }),
                "quickstart trace differs from guide");
            Require(host.WaitCount == 3, "quickstart uses three waits");
        });
        await check("DOC-04 independent plugin sample and negative catalog binding", async () =>
        {
            var host = new RecordingHost();
            var script = Example("plugin.mm2");
            var registry = new CommandRegistry();
            var absent = new MacroCompiler().Compile(script, registry);
            Require(!absent.Success && absent.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
                "missing provider diagnostic");
            Require(host.Trace.Count == 0, "missing provider has no effects");
            registry.Register(new CommandDescriptor("example.audio", "1", "play", "beep",
                CommandKind.Action, 1, 1, "", (args, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    host.Trace.Add("BEEP:" + args[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }));
            registry.Register(new CommandDescriptor("example.audio", "1", "ready", "audio_ready",
                CommandKind.Function, 1, 1, "", (args, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(MacroValue.From(args[0].AsString() == "Speakers"));
                }, resultKind: MacroValueKind.Bool));
            var compiled = new MacroCompiler().Compile(script, registry);
            Require(compiled.Success, "documented plugin compiles");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] {
                "BEEP:ok", "LOG:External plugin predicate is ready"
            }), "plugin fixture trace");
        });
        await check("DOC-03 cookbook deterministic key screen OCR and rule callbacks", async () =>
        {
            var host = new RecordingHost();
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, host);
            var compiled = new MacroCompiler().Compile(Example("cookbook.mm2"), registry);
            Require(compiled.Success, "cookbook compiles: " + string.Join(";", compiled.Diagnostics));
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed, "cookbook execution: " + result.ErrorCode);
            Require(host.Trace.SequenceEqual(new[] {
                "KEY:F1", "MOVE:-10,20", "CLICK:10,20", "SR:Ready:start",
                "LOG:ready", "LOG:#112233", "LOG:", "LOG:rule-off", "LOG:2"
            }), "cookbook emitted unexpected callbacks: " + string.Join(";", host.Trace));
        });
        await check("DOC-05 diagnostic fixtures reject all external effects", () =>
        {
            var cases = new[] {
                ("negative/unknown_command.mm2", "MM2-E-UNKNOWN-COMMAND"),
                ("negative/invalid_type.mm2", "MM2-E-BINARY-TYPE"),
                ("negative/invalid_syntax.mm2", "MM2-E-PARSE")
            };
            foreach (var (file, code) in cases)
            {
                var registry = new CommandRegistry();
                var bad = new MacroCompiler().Compile(Example(file), registry);
                Require(!bad.Success && bad.Program == null && bad.Diagnostics.Any(d => d.Code == code),
                    "documented negative fixture " + file + ": " + string.Join(";", bad.Diagnostics));
            }
            return Task.CompletedTask;
        });
        await check("DOC-06 all committed positive and negative examples are synchronized", () =>
        {
            var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Examples"),
                "*.mm2", SearchOption.AllDirectories);
            Require(files.Length == 6, "new examples require an explicit executable acceptance fixture");
            Require(files.Any(f => Path.GetFileName(f) == "cookbook.mm2"),
                "cookbook executable example is missing");
            return Task.CompletedTask;
        });
    }
}
