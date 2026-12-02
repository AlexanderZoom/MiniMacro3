using System.Collections.Generic;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Hosting
{
    internal static class CommandContract
    {
        internal static void ValidateArguments(CommandDescriptor command, IReadOnlyList<MacroValue> values, SourceSpan span)
        {
            if (values.Count < command.MinArgs || values.Count > command.MaxArgs)
                throw new MacroFault("MM2-E-ARGCOUNT", "Invalid command argument count", span);
            if (command.ArgumentTypes == null) return;
            for (int i = 0; i < values.Count; i++)
                if (values[i].Kind != command.ArgumentTypes[i])
                    throw new MacroFault("MM2-E-ARGTYPE", "Invalid argument type for " + command.SourceName
                        + " at position " + (i + 1), span);
        }

        internal static void ValidateResult(CommandDescriptor command, MacroValue value, SourceSpan span)
        {
            if (command.Kind == CommandKind.Action && value.Kind != MacroValueKind.Unit)
                throw new MacroFault("MM2-E-RESULTTYPE", "Action returned a value instead of unit", span);
            if (command.Kind == CommandKind.Function && value.Kind == MacroValueKind.Unit)
                throw new MacroFault("MM2-E-NOVALUE", "Function returned no value", span);
            if (command.ResultKind.HasValue && value.Kind != command.ResultKind.Value)
                throw new MacroFault("MM2-E-RESULTTYPE", "Provider returned a value of the wrong type", span);
        }
    }
}
