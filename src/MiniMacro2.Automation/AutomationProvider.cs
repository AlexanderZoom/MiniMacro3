using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Automation
{
    public interface IAutomationActions
    {
        Task KeyAsync(string name, CancellationToken token);
        Task MouseClickAsync(int x, int y, CancellationToken token);
        Task<bool> RuleStateAsync(string name, CancellationToken token);
        Task<string> ReadOcrAsync(string area, CancellationToken token);
    }

    public static class AutomationProvider
    {
        /// <summary>
        /// Produce a complete, immutable Automation export batch for atomic
        /// host catalog reconciliation. Runtime host capabilities remain mandatory.
        /// No service instance is captured by any callback.
        /// </summary>
        public static IReadOnlyList<CommandDescriptor> CreateDescriptors()
        {
            var exports = BasicExports();
            ExtendedInputCommands.Add(exports);
            ScreenAndRuleCommands.AddScreen(exports);
            ScreenAndRuleCommands.AddRules(exports);
            AutomationEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        /// <summary>
        /// Produce only the command groups supported by this host's interfaces,
        /// without registering or retaining the host. Callbacks bind at run time.
        /// </summary>
        public static IReadOnlyList<CommandDescriptor> CreateDescriptors(IAutomationActions service)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            var exports = BasicExports();
            if (service is IExtendedInputActions) ExtendedInputCommands.Add(exports);
            if (service is IScreenQueryActions) ScreenAndRuleCommands.AddScreen(exports);
            if (service is IRuleCommandActions) ScreenAndRuleCommands.AddRules(exports);
            AutomationEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        /// <summary>Install the full Automation command pack atomically.</summary>
        public static void RegisterAll(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors());
        }

        /// <summary>Install the command groups supported by a host's interfaces.</summary>
        public static void Register(CommandRegistry registry, IAutomationActions service)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors(service));
        }

        private static List<CommandDescriptor> BasicExports()
        {
            var exports = new List<CommandDescriptor>();
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "key",
                "key", CommandKind.Action, 1, 1, "keyboard", async (host, args, token) =>
                {
                    await ((IAutomationActions)host).KeyAsync(args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Press and release a key", new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IAutomationActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "click",
                "click", CommandKind.Action, 2, 2, "mouse", async (host, args, token) =>
                {
                    await ((IAutomationActions)host).MouseClickAsync(args[0].AsInt32Exact(),
                        args[1].AsInt32Exact(), token)
                        .ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Click in screen pixel coordinates", new[] { MacroValueKind.Number, MacroValueKind.Number },
                requiredHostInterface: typeof(IAutomationActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "rule",
                "rule", CommandKind.Function, 1, 1, "screenrule",
                async (host, args, token) => MacroValue.From(await ((IAutomationActions)host)
                    .RuleStateAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Read named screen rule state", new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IAutomationActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "ocr",
                "ocr", CommandKind.Function, 1, 1, "ocr",
                async (host, args, token) => MacroValue.From(await ((IAutomationActions)host)
                    .ReadOcrAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Read OCR from named region", new[] { MacroValueKind.String }, MacroValueKind.String, false,
                requiredHostInterface: typeof(IAutomationActions)));
            return exports;
        }
    }
}
