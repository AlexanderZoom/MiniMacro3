using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Automation
{
    internal static class ExtendedInputCommands
    {
        internal static void Add(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "keydown",
                "keydown", CommandKind.Action, 1, 1, "keyboard", async (host, args, token) =>
                {
                    await ((IExtendedInputActions)host).KeyDownAsync(args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Hold a key; host must release on cleanup", new[] { MacroValueKind.String },
                requiresCleanup: true, requiredHostInterface: typeof(IExtendedInputActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "keyup",
                "keyup", CommandKind.Action, 1, 1, "keyboard", async (host, args, token) =>
                {
                    await ((IExtendedInputActions)host).KeyUpAsync(args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Release a held key", new[] { MacroValueKind.String }, requiresCleanup: true,
                requiredHostInterface: typeof(IExtendedInputActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "type",
                "type", CommandKind.Action, 1, 1, "keyboard", async (host, args, token) =>
                {
                    await ((IExtendedInputActions)host).TypeAsync(args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Type text using host input policy", new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IExtendedInputActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "move",
                "move", CommandKind.Action, 2, 2, "mouse", async (host, args, token) =>
                {
                    await ((IExtendedInputActions)host).MoveAsync(args[0].AsInt32Exact(),
                        args[1].AsInt32Exact(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Move cursor in physical pixels", new[] { MacroValueKind.Number, MacroValueKind.Number },
                requiredHostInterface: typeof(IExtendedInputActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "scroll",
                "scroll", CommandKind.Action, 1, 1, "mouse", async (host, args, token) =>
                {
                    await ((IExtendedInputActions)host).ScrollAsync(args[0].AsInt32Exact(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Scroll using host-defined delta units", new[] { MacroValueKind.Number },
                requiredHostInterface: typeof(IExtendedInputActions)));
        }
    }
}
