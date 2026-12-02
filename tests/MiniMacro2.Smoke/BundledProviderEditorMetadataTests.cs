using MiniMacro2.Automation;
using MiniMacro2.Coordination;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Storage;

internal static class BundledProviderEditorMetadataTests
{
    private static readonly string[] ExtensionCapabilities =
    {
        "keyboard.state", "mouse.state", "mouse.relative", "mouse.doubleclick",
        "clipboard.read", "screen.width", "screen.height",
        "windows.exists", "windows.activate", "windows.title"
    };

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("every bundled provider export has exact rich editor metadata", () =>
        {
            using var storageHost = new StorageTestHost();
            var sharedStore = new SharedDataStore("editor-metadata");
            var groups = new[]
            {
                AutomationProvider.CreateDescriptors(),
                AutomationExtensionProvider.CreateDescriptors(),
                SharedDataProvider.CreateDescriptors(sharedStore),
                StorageProvider.CreateDescriptors(storageHost),
                CoordinationProvider.CreateDescriptors(new CoordinationStore("editor-coordination"))
            };
            foreach (var descriptor in groups.SelectMany(x => x))
            {
                Assert(descriptor.EditorMetadata != null,
                    "missing bundled editor metadata: " + descriptor.SourceName);
                Assert(descriptor.EditorMetadata!.Syntax.Length != 0 &&
                    descriptor.EditorMetadata.InsertText.Length != 0 &&
                    descriptor.EditorMetadata.Example.Length != 0,
                    "empty bundled editor metadata: " + descriptor.SourceName);
                Assert(!descriptor.EditorMetadata.Syntax.Contains("arg1", StringComparison.Ordinal),
                    "generic syntax leaked into bundled metadata: " + descriptor.SourceName);
            }
            return Task.CompletedTask;
        });

        await check("Automation metadata examples compile and execute on the real provider surface", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            AutomationExtensionProvider.RegisterAll(registry);
            var host = new RecordingHost();
            host.CapabilitySet.UnionWith(ExtensionCapabilities);
            foreach (var descriptor in AutomationProvider.CreateDescriptors()
                .Concat(AutomationExtensionProvider.CreateDescriptors()))
                await ExecuteExample(descriptor, registry, host);
        });

        await check("shared-data metadata examples compile and execute", async () =>
        {
            var store = new SharedDataStore("editor-shared");
            var registry = new CommandRegistry();
            SharedDataProvider.Register(registry, store);
            var host = new RecordingHost();
            foreach (var descriptor in SharedDataProvider.CreateDescriptors(store))
                await ExecuteExample(descriptor, registry, host);
        });

        await check("storage metadata examples compile and execute against scoped storage", async () =>
        {
            using var host = new StorageTestHost();
            var registry = new CommandRegistry();
            StorageProvider.Register(registry, host);
            foreach (var descriptor in StorageProvider.CreateDescriptors(host))
                await ExecuteExample(descriptor, registry, host);
        });

        await check("coordination metadata examples compile and execute", async () =>
        {
            var store = new CoordinationStore("editor-coordination-examples");
            var registry = new CommandRegistry();
            CoordinationProvider.Register(registry, store);
            var host = new RecordingHost();
            foreach (var descriptor in CoordinationProvider.CreateDescriptors(store))
                await ExecuteExample(descriptor, registry, host);
        });

        await check("editor catalog projects exact bundled metadata without callbacks", () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            AutomationExtensionProvider.RegisterAll(registry);
            SharedDataProvider.Register(registry, new SharedDataStore("editor-catalog"));
            StorageProvider.RegisterAll(registry);
            var snapshot = registry.Snapshot();
            var items = LanguageEditorCatalog.Create(snapshot);
            foreach (var descriptor in snapshot.Commands)
            {
                var item = items.Single(x => x.ProviderId == descriptor.ProviderId
                    && x.Trigger == descriptor.SourceName);
                Assert(descriptor.EditorMetadata != null &&
                    item.Syntax == descriptor.EditorMetadata.Syntax &&
                    item.InsertText == descriptor.EditorMetadata.InsertText &&
                    item.Example == descriptor.EditorMetadata.Example,
                    "catalog/editor projection mismatch: " + descriptor.SourceName);
            }
            return Task.CompletedTask;
        });

        await check("screen-rule help explains host names and explicit result assignment", () =>
        {
            var descriptors = AutomationProvider.CreateDescriptors();
            string execute = descriptors.Single(x => x.SourceName == "sr_execute").Help;
            string result = descriptors.Single(x => x.SourceName == "sr_result").Help;
            Assert(execute.Contains("rule name", StringComparison.OrdinalIgnoreCase) &&
                execute.Contains("command name", StringComparison.OrdinalIgnoreCase) &&
                execute.Contains("no script variables", StringComparison.OrdinalIgnoreCase),
                "sr_execute help is ambiguous");
            Assert(result.Contains("rule", StringComparison.OrdinalIgnoreCase) &&
                result.Contains("box", StringComparison.OrdinalIgnoreCase) &&
                result.Contains("command", StringComparison.OrdinalIgnoreCase) &&
                result.Contains("assign", StringComparison.OrdinalIgnoreCase),
                "sr_result help is ambiguous");
            return Task.CompletedTask;
        });
    }

    private static async Task ExecuteExample(CommandDescriptor descriptor,
        CommandRegistry registry, IExecutionHost host)
    {
        string source = descriptor.EditorMetadata!.Example;
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success && compiled.Program != null,
            "provider metadata example does not compile: " + descriptor.SourceName
            + " / " + string.Join("; ", compiled.Diagnostics));
        var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Assert(run.Status == MacroRunStatus.Completed,
            "provider metadata example does not execute: " + descriptor.SourceName
            + " / " + run.ErrorCode);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
