using System.Collections.Generic;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Automation
{
    internal static class ScreenAndRuleCommands
    {
        internal static void AddScreen(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "pixel",
                "pixel", CommandKind.Function, 2, 2, "screen", async (host, args, token) =>
                    MacroValue.From(await ((IScreenQueryActions)host).PixelAsync(args[0].AsInt32Exact(),
                        args[1].AsInt32Exact(), token).ConfigureAwait(false)),
                "Read #RRGGBB at physical pixel coordinates",
                new[] { MacroValueKind.Number, MacroValueKind.Number }, MacroValueKind.String, false,
                requiredHostInterface: typeof(IScreenQueryActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "window_active",
                "window_active", CommandKind.Function, 1, 1, "windows", async (host, args, token) =>
                    MacroValue.From(await ((IScreenQueryActions)host).WindowActiveAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Check active window according to host matching policy",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IScreenQueryActions)));
        }

        internal static void AddRules(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "sr_execute",
                "sr_execute", CommandKind.Action, 2, 2, "screenrule", async (host, args, token) =>
                {
                    await ((IRuleCommandActions)host).ExecuteRuleAsync(args[0].AsString(), args[1].AsString(), token)
                        .ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Execute an existing host Screen Rule command. Arguments are the host-defined rule name and command name; this action creates no script variables.",
                new[] { MacroValueKind.String, MacroValueKind.String },
                requiredHostInterface: typeof(IRuleCommandActions)));
            exports.Add(new CommandDescriptor("org.minimacro2.automation", "1", "sr_result",
                "sr_result", CommandKind.Function, 3, 3, "screenrule", async (host, args, token) =>
                    MacroValue.From(await ((IRuleCommandActions)host).RuleResultAsync(args[0].AsString(),
                        args[1].AsString(), args[2].AsString(), token).ConfigureAwait(false)),
                "Read a string from an existing host Screen Rule. Arguments are host-defined rule, box/result and command names; assign the returned string explicitly to a script variable.",
                new[] { MacroValueKind.String, MacroValueKind.String, MacroValueKind.String },
                MacroValueKind.String, false,
                requiredHostInterface: typeof(IRuleCommandActions)));
        }
    }
}
