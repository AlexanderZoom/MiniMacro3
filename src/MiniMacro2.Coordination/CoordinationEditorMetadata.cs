using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Coordination
{
    internal static class CoordinationEditorMetadata
    {
        internal static void Apply(List<CommandDescriptor> exports)
        {
            for (int i = 0; i < exports.Count; i++)
                exports[i] = exports[i].WithEditorMetadata(Create(exports[i].SourceName));
        }

        private static CommandEditorMetadata Create(string name)
        {
            switch (name)
            {
                case "message_send":
                    return M("message_send queue, value",
                    "message_send \"workers\", {\"action\": \"run\"}",
                    "message_send \"workers\", {\"action\": \"run\", \"id\": 1}\n",
                    "queue: String; value: any normal MiniMacro2 value",
                    "unit", "MM2-E-PROVIDER-COORD-DATA/BUDGET; cancellation stops the macro");
                case "message_receive":
                    return M("message_receive(queue)",
                    "message_receive(\"workers\")",
                    "local result = message_receive(\"workers\")\nlog text(result[\"received\"])\n",
                    "queue: String", "Dictionary {received: Bool[, value: value]}",
                    "MM2-E-PROVIDER-COORD-DATA/BUDGET");
                case "message_wait":
                    return M("message_wait(queue, timeout)",
                    "message_wait(\"workers\", 1s)",
                    "local result = message_wait(\"workers\", 1ms)\nlog text(result[\"received\"])\n",
                    "queue: String; timeout: Duration 0..10min",
                    "Dictionary {received: Bool[, value: value]}",
                    "Timeout is received=false; cancellation stops the macro; DATA/BUDGET on invalid input/limits");
                case "signal_set":
                    return M("signal_set name", "signal_set \"ready_meta_set\"",
                    "signal_set \"ready_meta_set\"\n", "name: String", "unit",
                    "MM2-E-PROVIDER-COORD-DATA/BUDGET");
                case "signal_reset":
                    return M("signal_reset name", "signal_reset \"ready_meta_reset\"",
                    "signal_reset \"ready_meta_reset\"\n", "name: String", "unit",
                    "MM2-E-PROVIDER-COORD-DATA/BUDGET");
                case "signal_is_set":
                    return M("signal_is_set(name)",
                    "signal_is_set(\"ready_meta_query\")",
                    "log text(signal_is_set(\"ready_meta_query\"))\n", "name: String",
                    "Bool", "MM2-E-PROVIDER-COORD-DATA/BUDGET");
                case "signal_wait":
                    return M("signal_wait(name, timeout)",
                    "signal_wait(\"ready_meta_wait\", 1ms)",
                    "log text(signal_wait(\"ready_meta_wait\", 1ms))\n",
                    "name: String; timeout: Duration 0..10min", "Bool: true=set, false=timeout",
                    "Cancellation stops the macro; DATA/BUDGET on invalid input/limits");
                default:
                    throw new InvalidOperationException(
                        "Bundled coordination command is missing editor metadata: " + name);
            }
        }

        private static CommandEditorMetadata M(string syntax, string insert, string example,
            string arguments, string returns, string errors)
            => new CommandEditorMetadata(syntax, insert, example, arguments, returns, errors);
    }
}
