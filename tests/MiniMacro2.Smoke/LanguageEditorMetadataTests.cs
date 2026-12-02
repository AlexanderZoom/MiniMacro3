using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class LanguageEditorMetadataTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("core editor metadata is immutable complete and examples execute", async () =>
        {
            var items = LanguageEditorCatalog.Core;
            Assert(items.Count >= 70, "unexpectedly small core editor catalog");
            Assert(items.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == items.Count,
                "duplicate core editor metadata ID");
            foreach (var item in items)
            {
                Assert(item.Id.Length != 0 && item.Trigger.Length != 0 &&
                    item.Description.Length != 0 && item.Syntax.Length != 0 &&
                    item.InsertText.Length != 0 && item.Example.Length != 0,
                    "empty editor metadata field: " + item.Id);
                var registry = new CommandRegistry();
                var result = new MacroCompiler().Compile(item.Example, registry);
                Assert(result.Success && result.Program != null,
                    "metadata example does not compile: " + item.Id + " / "
                    + string.Join("; ", result.Diagnostics));
                var run = await new MacroRuntime().RunAsync(result.Program!, registry,
                    new RecordingHost());
                Assert(run.Status == MacroRunStatus.Completed,
                    "metadata example does not execute: " + item.Id + " / " + run.ErrorCode);
            }
        });

        await check("registered provider commands merge into editor metadata without callbacks", () =>
        {
            int callbacks = 0;
            var registry = new CommandRegistry();
            var descriptor = new CommandDescriptor("editor.provider", "1", "send",
                "editor_send", CommandKind.Action, 1, 1, "audio", (args, token) =>
                {
                    callbacks++;
                    return Task.FromResult(MacroValue.Unit);
                }, "Send editor payload", new[] { MacroValueKind.String })
                .WithEditorMetadata(new CommandEditorMetadata(
                    "editor_send text", "editor_send \"hello\"",
                    "editor_send \"hello\"\n"));
            registry.Register(descriptor);
            var catalog = LanguageEditorCatalog.Create(registry.Snapshot());
            var item = catalog.Single(x => x.Trigger == "editor_send");
            Assert(item.Kind == EditorCompletionKind.ProviderAction &&
                item.ProviderId == "editor.provider" &&
                item.Syntax == "editor_send text" &&
                item.InsertText == "editor_send \"hello\"" &&
                item.Example == "editor_send \"hello\"\n" &&
                callbacks == 0, "provider editor metadata projection");
            return Task.CompletedTask;
        });

        await check("provider without rich metadata gets bounded syntactically valid fallback", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("editor.legacy", "1", "check",
                "editor_check", CommandKind.Function, 2, 2, "",
                (args, token) => Task.FromResult(MacroValue.From(true)),
                "Legacy metadata function",
                new[] { MacroValueKind.String, MacroValueKind.Number },
                MacroValueKind.Bool, false));
            var item = LanguageEditorCatalog.Create(registry.Snapshot())
                .Single(x => x.Trigger == "editor_check");
            Assert(item.Syntax == "editor_check(arg1, arg2)" &&
                item.InsertText == "editor_check(\"value\", 0)" &&
                item.Example == "log text(editor_check(\"value\", 0))\n",
                "generic provider editor fallback");
            var compiled = new MacroCompiler().Compile(item.Example, registry);
            Assert(compiled.Success, "generic provider example syntax");
            return Task.CompletedTask;
        });

        await check("fallback core builtin is hidden when external function has precedence", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("editor.override", "1", "floor",
                "floor", CommandKind.Function, 1, 1, "",
                (args, token) => Task.FromResult(MacroValue.From("provider")),
                "Provider-defined floor", new[] { MacroValueKind.Number },
                MacroValueKind.String, false));
            var items = LanguageEditorCatalog.Create(registry.Snapshot())
                .Where(x => x.Trigger == "floor").ToArray();
            Assert(items.Length == 1 &&
                items[0].Kind == EditorCompletionKind.ProviderFunction &&
                items[0].ProviderId == "editor.override",
                "fallback builtin/provider precedence metadata");
            return Task.CompletedTask;
        });

        await check("editor metadata validates bounds without changing old constructor API", () =>
        {
            try
            {
                _ = new CommandEditorMetadata("", "x", "x");
                throw new InvalidOperationException("empty syntax accepted");
            }
            catch (ArgumentException) { }

            var legacy = new CommandDescriptor("editor.old", "1", "ping", "editor_ping",
                CommandKind.Action, 0, 0, "",
                (args, token) => Task.FromResult(MacroValue.Unit));
            Assert(legacy.EditorMetadata == null, "legacy descriptor unexpectedly has metadata");
            return Task.CompletedTask;
        });
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
