using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    internal static class SharedDataEditorMetadata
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
                case "shared_get": return M("shared_get(key[, default])", "shared_get(\"ready\", false)", "log text(shared_get(\"ready\", false))\n");
                case "shared_exists": return M("shared_exists(key)", "shared_exists(\"ready\")", "log text(shared_exists(\"ready\"))\n");
                case "shared_has": return M("shared_has(key)  # compatibility alias", "shared_has(\"ready\")", "log text(shared_has(\"ready\"))\n");
                case "shared_set": return M("shared_set key, value", "shared_set \"ready\", true", "shared_set \"ready\", true\n");
                case "shared_remove": return M("shared_remove key", "shared_remove \"ready\"", "shared_remove \"ready\"\n");
                case "shared_clear": return M("shared_clear", "shared_clear", "shared_clear\n");
                case "shared_add": return M("shared_add(key, delta)", "shared_add(\"counter\", 1)", "log text(shared_add(\"counter\", 1))\n");
                case "shared_compare_exchange": return M("shared_compare_exchange(key, expected, replacement)", "shared_compare_exchange(\"ready\", true, false)", "log text(shared_compare_exchange(\"ready\", true, false))\n");
                case "shared_snapshot":
                    return new CommandEditorMetadata(
                    "shared_snapshot(keys)", "shared_snapshot([\"ready\", \"count\"])",
                    "local state = shared_snapshot([\"ready\"])\nlog text(state[\"values\"])\n",
                    "keys: Array of unique String keys, maximum 256",
                    "Dictionary with opaque revision String and values Dictionary",
                    "MM2-E-PROVIDER-SHARED-DATA for invalid keys; MM2-E-PROVIDER-SHARED-BUDGET for limits");
                case "shared_wait_change":
                    return new CommandEditorMetadata(
                    "shared_wait_change(revision, timeout)",
                    "shared_wait_change(state[\"revision\"], 1s)",
                    "local state = shared_snapshot([\"ready\"])\nlog text(shared_wait_change(state[\"revision\"], 1ms))\n",
                    "revision: opaque String from shared_snapshot; timeout: Duration 0..10min",
                    "Bool: true when revision changed, false on timeout",
                    "Cancellation stops the macro; MM2-E-PROVIDER-SHARED-DATA for invalid revision/timeout");
                default: throw new InvalidOperationException("Bundled shared-data command is missing editor metadata: " + name);
            }
        }

        private static CommandEditorMetadata M(string syntax, string insert, string example)
            => new CommandEditorMetadata(syntax, insert, example);
    }
}
