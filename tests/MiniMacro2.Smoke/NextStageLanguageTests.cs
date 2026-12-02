using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class NextStageLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("next-stage type_of and bit functions execute exact semantics", async () =>
        {
            const string source = """
                log type_of(1)
                log type_of("x")
                log type_of(true)
                log type_of(1s)
                log type_of([1])
                log type_of({"x": 1})
                log text(bit_and(12, 10))
                log text(bit_or(4, 8))
                log text(bit_xor(15, 3))
                log text(bit_not(0))
                log text(bit_shift_left(1, 3))
                log text(bit_shift_right(-8, 1))
                """;
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(source, registry);
            Assert(compiled.Success && compiled.Program != null, "compile next-stage builtins");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "next-stage builtin runtime");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:number", "LOG:string", "LOG:bool", "LOG:duration", "LOG:array",
                "LOG:dictionary", "LOG:8", "LOG:12", "LOG:12", "LOG:-1", "LOG:8", "LOG:-4"
            }), "next-stage builtin trace: " + string.Join("|", host.Trace));
        });

        await check("bit functions preserve signed Int32 edge semantics", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("""
                log text(bit_shift_left(1073741824, 1))
                log text(bit_shift_right(-1, 31))
                log text(bit_and(-2147483648, -1))
                log text(bit_xor(-1, 2147483647))
                """, registry);
            Assert(compiled.Success && compiled.Program != null, "compile Int32 bit edges");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] {
                    "LOG:-2147483648", "LOG:-1", "LOG:-2147483648", "LOG:-2147483648"
                }), "signed Int32 edge trace: " + string.Join("|", host.Trace));
        });

        await check("bit functions reject non-Int32 values and invalid shifts", async () =>
        {
            foreach (string expression in new[] {
                "bit_and(1.5, 1)", "bit_not(2147483648)",
                "bit_shift_left(1, -1)", "bit_shift_right(1, 32)"
            })
            {
                var registry = new CommandRegistry();
                var compiled = new MacroCompiler().Compile("log text(" + expression + ")\n", registry);
                Assert(compiled.Success && compiled.Program != null, "dynamic numeric compile: " + expression);
                var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
                Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-TYPE",
                    "invalid bit operand status: " + expression);
            }
        });

        await check("next-stage fallback builtin can be shadowed by provider function", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("test.shadow", "1", "type", "type_of",
                CommandKind.Function, 1, 1, "", (args, token) =>
                    Task.FromResult(MacroValue.From("shadow")),
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = new MacroCompiler().Compile("log type_of(1)\n", registry);
            Assert(compiled.Success && compiled.Program != null, "compile shadowed type_of");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:shadow" }), "provider shadow precedence");
        });

        await check("FF4 compatibility mode hides only next-stage fallback builtins", async () =>
        {
            var registry = new CommandRegistry();
            var compiler = new MacroCompiler(allowNextStageBuiltins: false);
            foreach (string expression in new[] {
                "type_of(1)", "bit_and(1, 1)", "bit_or(1, 1)", "bit_xor(1, 1)",
                "bit_not(1)", "bit_shift_left(1, 1)", "bit_shift_right(1, 1)"
            })
            {
                var compiled = compiler.Compile("log " + expression + "\n", registry);
                Assert(!compiled.Success && compiled.Diagnostics.Any(
                    d => d.Code == "MM2-E-UNKNOWN-FUNCTION"),
                    "compatibility expression must stay unknown: " + expression);
            }

            var action = compiler.Compile("type_of 1\n", registry);
            Assert(!action.Success && action.Diagnostics.Any(
                d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
                "compatibility action classification");

            var run = compiler.Compile("run type_of(1)\n", registry);
            Assert(!run.Success && run.Diagnostics.Any(
                d => d.Code == "MM2-E-UNKNOWN-MACRO"),
                "compatibility run classification");

            var stringCascade = compiler.Compile(
                "log text(type_of(1) - 1)\n", registry);
            Assert(!stringCascade.Success &&
                stringCascade.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-FUNCTION") &&
                !stringCascade.Diagnostics.Any(d => d.Code == "MM2-E-BINARY-TYPE"),
                "compatibility unknown string builtin must not leak static type");

            var numberCascade = compiler.Compile(
                "if bit_and(1, 1) { log \"x\" }\n", registry);
            Assert(!numberCascade.Success &&
                numberCascade.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-FUNCTION") &&
                !numberCascade.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
                "compatibility unknown numeric builtin must not leak static type");

            var existingExtension = compiler.Compile("log text(floor(1.5))\n", registry);
            Assert(existingExtension.Success && existingExtension.Program != null,
                "pre-existing extension builtin remains available");

            registry.Register(new CommandDescriptor("test.compat", "1", "type", "type_of",
                CommandKind.Function, 1, 1, "", (args, token) =>
                    Task.FromResult(MacroValue.From("provider")),
                resultKind: MacroValueKind.String, hasEffects: false));
            var provider = compiler.Compile("log type_of(1)\n", registry);
            Assert(provider.Success && provider.Program != null,
                "provider function keeps precedence in compatibility mode");
            var host = new RecordingHost();
            var providerRun = await new MacroRuntime().RunAsync(provider.Program!, registry, host);
            Assert(providerRun.Status == MacroRunStatus.Completed &&
                host.Trace.SequenceEqual(new[] { "LOG:provider" }),
                "compatibility provider dispatch");
        });

        await check("next-stage core metadata exposes arguments returns and errors", () =>
        {
            foreach (string name in new[] {
                "type_of", "bit_and", "bit_or", "bit_xor", "bit_not",
                "bit_shift_left", "bit_shift_right"
            })
            {
                var item = LanguageEditorCatalog.Core.Single(x => x.Trigger == name);
                Assert(item.Arguments.Length != 0 && item.Returns.Length != 0 &&
                    item.Errors.Length != 0 && item.Capabilities.Count == 0,
                    "rich core metadata: " + name);
            }
            return Task.CompletedTask;
        });

        await check("rich provider metadata projects without breaking legacy constructor", () =>
        {
            var registry = new CommandRegistry();
            var rich = new CommandDescriptor("test.meta", "1", "rich", "rich",
                CommandKind.Function, 1, 1, "meta.read",
                (args, token) => Task.FromResult(args[0]), "Rich metadata",
                resultKind: MacroValueKind.String, hasEffects: false)
                .WithEditorMetadata(new CommandEditorMetadata(
                    "rich(value)", "rich(\"x\")", "log rich(\"x\")\n",
                    "value: String", "String", "MM2-E-PROVIDER-TEST on provider data failure"));
            var legacy = new CommandDescriptor("test.meta", "1", "legacy", "legacy",
                CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));
            registry.RegisterProvider(new[] { rich, legacy });
            var items = LanguageEditorCatalog.Create(registry.Snapshot());
            var richItem = items.Single(x => x.Trigger == "rich");
            Assert(richItem.Arguments == "value: String" && richItem.Returns == "String" &&
                richItem.Errors.Contains("MM2-E-PROVIDER-TEST", StringComparison.Ordinal) &&
                richItem.Capabilities.SequenceEqual(new[] { "meta.read" }), "rich provider projection");
            var legacyItem = items.Single(x => x.Trigger == "legacy");
            Assert(legacyItem.Arguments == "" && legacyItem.Returns == "" &&
                legacyItem.Errors == "", "legacy metadata compatibility");
            return Task.CompletedTask;
        });
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
