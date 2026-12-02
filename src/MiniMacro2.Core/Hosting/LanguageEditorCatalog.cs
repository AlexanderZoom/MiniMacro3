using System;
using System.Collections.Generic;
using System.Linq;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Core.Hosting
{
    public enum EditorCompletionKind
    {
        Syntax,
        BuiltinFunction,
        ProviderAction,
        ProviderFunction
    }

    /// <summary>Callback-free source metadata suitable for help, completion and insertion UI.</summary>
    public sealed class EditorCompletionItem
    {
        internal EditorCompletionItem(string id, string trigger, EditorCompletionKind kind,
            string description, string syntax, string insertText, string example,
            string providerId, bool fallback, string arguments = "", string returns = "",
            string errors = "", IReadOnlyList<string>? capabilities = null)
        {
            Id = id;
            Trigger = trigger;
            Kind = kind;
            Description = description;
            Syntax = syntax;
            InsertText = insertText;
            Example = example;
            ProviderId = providerId;
            IsFallbackBuiltin = fallback;
            Arguments = arguments ?? "";
            Returns = returns ?? "";
            Errors = errors ?? "";
            Capabilities = capabilities == null
                ? Array.AsReadOnly(new string[0])
                : Array.AsReadOnly(capabilities.ToArray());
        }

        public string Id { get; }
        public string Trigger { get; }
        public EditorCompletionKind Kind { get; }
        public string Description { get; }
        public string Syntax { get; }
        public string InsertText { get; }
        public string Example { get; }
        public string ProviderId { get; }
        public bool IsFallbackBuiltin { get; }
        public string Arguments { get; }
        public string Returns { get; }
        public string Errors { get; }
        public IReadOnlyList<string> Capabilities { get; }
    }

    /// <summary>
    /// Editor-facing MiniMacro2 source catalog. Core syntax/built-ins are shipped
    /// here; registered provider commands are merged from the immutable CommandCatalog.
    /// </summary>
    public static class LanguageEditorCatalog
    {
        private static readonly IReadOnlyList<EditorCompletionItem> CoreItems =
            Array.AsReadOnly(BuildCore().OrderBy(x => x.Id, StringComparer.Ordinal).ToArray());

        public static IReadOnlyList<EditorCompletionItem> Core => CoreItems;

        public static IReadOnlyList<EditorCompletionItem> Create(CommandCatalog catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var items = new List<EditorCompletionItem>(CoreItems.Count + catalog.Commands.Count);
            foreach (var item in CoreItems)
            {
                if (item.IsFallbackBuiltin && catalog.TryGet(item.Trigger, out var shadow)
                    && shadow.Kind == CommandKind.Function)
                    continue;
                items.Add(item);
            }
            foreach (var command in catalog.Commands)
                items.Add(Provider(command));
            return Array.AsReadOnly(items.OrderBy(x => x.Trigger, StringComparer.Ordinal)
                .ThenBy(x => x.Id, StringComparer.Ordinal).ToArray());
        }

        private static EditorCompletionItem Provider(CommandDescriptor command)
        {
            CommandEditorMetadata? editor = command.EditorMetadata;
            string syntax = editor?.Syntax ?? GenericSyntax(command);
            string insert = editor?.InsertText ?? GenericInsert(command);
            string example = editor?.Example ?? (command.Kind == CommandKind.Action
                ? insert + "\n" : "log text(" + insert + ")\n");
            return new EditorCompletionItem(
                "provider." + command.ProviderId + "." + command.CommandId,
                command.SourceName,
                command.Kind == CommandKind.Action
                    ? EditorCompletionKind.ProviderAction : EditorCompletionKind.ProviderFunction,
                command.Help.Length == 0 ? "Registered provider command" : command.Help,
                syntax, insert, example, command.ProviderId, false,
                editor?.Arguments ?? "", editor?.Returns ?? "", editor?.Errors ?? "",
                command.Capabilities);
        }

        private static string GenericSyntax(CommandDescriptor command)
        {
            var args = new List<string>();
            for (int i = 0; i < command.MaxArgs; i++)
            {
                string name = "arg" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (i >= command.MinArgs) name = "[" + name + "]";
                args.Add(name);
            }
            return command.Kind == CommandKind.Function
                ? command.SourceName + "(" + string.Join(", ", args) + ")"
                : command.SourceName + (args.Count == 0 ? "" : " " + string.Join(", ", args));
        }

        private static string GenericInsert(CommandDescriptor command)
        {
            var args = new List<string>();
            for (int i = 0; i < command.MinArgs; i++)
                args.Add(Sample(command, i));
            return command.Kind == CommandKind.Function
                ? command.SourceName + "(" + string.Join(", ", args) + ")"
                : command.SourceName + (args.Count == 0 ? "" : " " + string.Join(", ", args));
        }

        private static string Sample(CommandDescriptor command, int index)
        {
            if (command.ArgumentTypes == null || index >= command.ArgumentTypes.Count)
                return "\"value\"";
            switch (command.ArgumentTypes[index])
            {
                case MacroValueKind.Number: return "0";
                case MacroValueKind.Bool: return "false";
                case MacroValueKind.Duration: return "100ms";
                case MacroValueKind.Array: return "[]";
                case MacroValueKind.Dictionary: return "{}";
                default: return "\"value\"";
            }
        }

        private static List<EditorCompletionItem> BuildCore()
        {
            var items = new List<EditorCompletionItem>();
            AddSyntax(items, "macro", "macro", "Runnable named entry point.",
                "macro Name(args) { ... }", "macro Name() {\n    \n}",
                "macro Work() { log \"ok\" }\n");
            AddSyntax(items, "proc", "proc", "Reusable procedure; call it as an expression or with run.",
                "proc Name(args) { ... }", "proc Name() {\n    return true\n}",
                "proc Work() { return 1 }\nlog text(Work())\n");
            AddSyntax(items, "local", "local", "Declare a mutable lexical binding.",
                "local name = expression", "local value = 0",
                "local value = 1\nlog text(value)\n");
            AddSyntax(items, "const", "const", "Declare a read-only lexical binding.",
                "const name = expression", "const value = 0",
                "const value = 1\nlog text(value)\n");
            AddSyntax(items, "assignment", "=", "Replace an existing mutable binding.",
                "name = expression", "value = 1",
                "local value = 1\nvalue = 2\nlog text(value)\n");
            AddSyntax(items, "compound-assignment", "+=", "Update a scalar using +=, -=, *=, /= or %=.",
                "name += expression", "value += 1",
                "local value = 1\nvalue += 2\nlog text(value)\n");
            AddSyntax(items, "if", "if", "Conditional branch; condition must be bool.",
                "if condition { ... } else { ... }",
                "if true {\n    \n} else {\n    \n}",
                "if true { log \"ok\" } else { log \"bad\" }\n");
            AddSyntax(items, "while", "while", "Repeat while a bool condition is true.",
                "while condition { ... }", "while true {\n    break\n}",
                "local n = 0\nwhile n < 1 { n += 1 }\nlog text(n)\n");
            AddSyntax(items, "repeat", "repeat", "Repeat a block a bounded integer number of times.",
                "repeat count { ... }", "repeat 1 {\n    \n}",
                "repeat 1 { log \"ok\" }\n");
            AddSyntax(items, "for-range", "for", "Inclusive numeric range loop.",
                "for name in start..end { ... }", "for i in 1..3 {\n    \n}",
                "for i in 1..2 { log text(i) }\n");
            AddSyntax(items, "for-array", "for", "Iterate array elements in order.",
                "for name in array { ... }", "for item in [1, 2] {\n    \n}",
                "for item in [1, 2] { log text(item) }\n");
            AddSyntax(items, "run", "run", "Call a proc/macro and ignore its return value.",
                "run Name(args)", "run Work()",
                "run Work()\nproc Work() { log \"ok\" }\n");
            AddSyntax(items, "return", "return", "Return from the current script/procedure.",
                "return [expression]", "return true", "return 1\n");
            AddSyntax(items, "exit", "exit", "Normally finish the entire current run; cleanup still executes.",
                "exit", "exit", "exit\n");
            AddSyntax(items, "try-catch-finally", "try",
                "Handle recoverable data/language faults and always run finally.",
                "try { ... } catch (code, message) { ... } finally { ... }",
                "try {\n    \n} catch (code, message) {\n    \n} finally {\n    \n}",
                "try { local x = number(\"bad\") } catch (code, message) { log code } finally { log \"done\" }\n");
            AddSyntax(items, "switch", "switch", "Select the first strictly equal case; there is no fallthrough.",
                "switch expression { case value { ... } default { ... } }",
                "switch value {\n    case 1 {\n        \n    }\n    default {\n        \n    }\n}",
                "switch 2 { case 1 { log \"one\" } case 2 { log \"two\" } default { log \"other\" } }\n");
            AddSyntax(items, "break", "break", "Leave the nearest loop.", "break", "break",
                "repeat 2 { break }\n");
            AddSyntax(items, "continue", "continue", "Continue with the next loop iteration.",
                "continue", "continue", "repeat 1 { continue }\n");
            AddSyntax(items, "wait", "wait", "Cooperatively wait for a duration, duration text, or milliseconds number.",
                "wait duration", "wait 100ms", "wait 0ms\n");
            AddSyntax(items, "waituntil", "waituntil", "Poll a bool expression until true or timeout.",
                "waituntil(condition, timeout[, interval])",
                "waituntil(true, 1ms)", "log text(waituntil(true, 1ms))\n");
            AddSyntax(items, "log", "log", "Write one value to the host log.", "log expression",
                "log \"message\"", "log \"ok\"\n");
            AddSyntax(items, "array", "[", "Create an immutable heterogeneous array value.",
                "[value, ...]", "[1, 2]", "local a = [1, 2]\nlog text(a[0])\n");
            AddSyntax(items, "dictionary", "{", "Create an immutable dictionary with string keys.",
                "{\"key\": value, ...}", "{\"key\": 1}",
                "local d = {\"x\": 1}\nlog text(d[\"x\"])\n");
            AddSyntax(items, "indexed-assignment", "[",
                "Replace an array element or dictionary key by rebuilding the immutable path.",
                "name[index] = value", "values[0] = 1",
                "local values = [1]\nvalues[0] = 2\nlog text(values[0])\n");

            AddFunction(items, "text", "Convert a value to invariant text.", "text(value)",
                "text(42)", "log text(42)\n", false);
            AddFunction(items, "number", "Parse invariant finite numeric text.", "number(text)",
                "number(\"42\")", "log text(number(\"42\"))\n", false);
            AddFunction(items, "abs", "Absolute value.", "abs(number)", "abs(-3)",
                "log text(abs(-3))\n", false);
            AddFunction(items, "min", "Smaller of two numbers.", "min(a, b)", "min(1, 2)",
                "log text(min(1, 2))\n", false);
            AddFunction(items, "max", "Larger of two numbers.", "max(a, b)", "max(1, 2)",
                "log text(max(1, 2))\n", false);
            AddFunction(items, "round", "Round away from zero; optional digits is 0..15.",
                "round(number[, digits])", "round(1.25, 1)",
                "log text(round(1.25, 1))\n", false);
            AddFunction(items, "length", "Length of string, array or dictionary.",
                "length(value)", "length([1, 2])", "log text(length([1, 2]))\n", false);
            AddFunction(items, "lower", "Invariant lowercase.", "lower(text)", "lower(\"ABC\")",
                "log lower(\"ABC\")\n", false);
            AddFunction(items, "upper", "Invariant uppercase.", "upper(text)", "upper(\"abc\")",
                "log upper(\"abc\")\n", false);
            AddFunction(items, "trim", "Trim leading/trailing whitespace.", "trim(text)",
                "trim(\" x \")", "log trim(\" x \")\n", false);
            AddFunction(items, "contains", "Ordinal case-sensitive substring test.",
                "contains(text, fragment)", "contains(\"abc\", \"b\")",
                "log text(contains(\"abc\", \"b\"))\n", false);
            AddFunction(items, "random", "Deterministic-seed integer in [min,max).",
                "random(min, max)", "random(1, 3)", "log text(random(1, 3))\n", false);
            AddFunction(items, "array_add", "Return array with value appended.",
                "array_add(array, value)", "array_add([1], 2)",
                "log text(array_add([1], 2))\n", false);
            AddFunction(items, "array_insert", "Return array with value inserted at index.",
                "array_insert(array, index, value)", "array_insert([1], 1, 2)",
                "log text(array_insert([1], 1, 2))\n", false);
            AddFunction(items, "array_remove", "Return array without the indexed element.",
                "array_remove(array, index)", "array_remove([1, 2], 0)",
                "log text(array_remove([1, 2], 0))\n", false);
            AddFunction(items, "array_clear", "Return an empty array.", "array_clear(array)",
                "array_clear([1])", "log text(array_clear([1]))\n", false);
            AddFunction(items, "array_contains", "Structural membership test.",
                "array_contains(array, value)", "array_contains([1, 2], 2)",
                "log text(array_contains([1, 2], 2))\n", false);
            AddFunction(items, "array_indexof", "Structural index or -1 when missing.",
                "array_indexof(array, value)", "array_indexof([1, 2], 2)",
                "log text(array_indexof([1, 2], 2))\n", false);
            AddFunction(items, "array_sort", "Sort a homogeneous scalar array.",
                "array_sort(array)", "array_sort([2, 1])",
                "log text(array_sort([2, 1]))\n", false);
            AddFunction(items, "array_reverse", "Reverse array order.",
                "array_reverse(array)", "array_reverse([1, 2])",
                "log text(array_reverse([1, 2]))\n", false);
            AddFunction(items, "array_slice", "Return a bounded start/length slice.",
                "array_slice(array, start, length)", "array_slice([1, 2, 3], 1, 2)",
                "log text(array_slice([1, 2, 3], 1, 2))\n", false);
            AddFunction(items, "dict_has", "Check a string key.", "dict_has(dictionary, key)",
                "dict_has({\"x\": 1}, \"x\")",
                "log text(dict_has({\"x\": 1}, \"x\"))\n", false);
            AddFunction(items, "dict_get", "Read key or explicit default.",
                "dict_get(dictionary, key, default)", "dict_get({}, \"x\", 0)",
                "log text(dict_get({}, \"x\", 0))\n", false);
            AddFunction(items, "dict_set", "Return dictionary with key replaced/added.",
                "dict_set(dictionary, key, value)", "dict_set({}, \"x\", 1)",
                "log text(dict_set({}, \"x\", 1))\n", false);
            AddFunction(items, "dict_remove", "Return dictionary without key.",
                "dict_remove(dictionary, key)", "dict_remove({\"x\": 1}, \"x\")",
                "log text(dict_remove({\"x\": 1}, \"x\"))\n", false);
            AddFunction(items, "dict_keys", "Return keys in deterministic ordinal order.",
                "dict_keys(dictionary)", "dict_keys({\"x\": 1})",
                "log text(dict_keys({\"x\": 1}))\n", false);
            AddFunction(items, "dict_values", "Return values in dict_keys order.",
                "dict_values(dictionary)", "dict_values({\"x\": 1})",
                "log text(dict_values({\"x\": 1}))\n", false);
            AddFunction(items, "dict_clear", "Return an empty dictionary.",
                "dict_clear(dictionary)", "dict_clear({\"x\": 1})",
                "log text(dict_clear({\"x\": 1}))\n", false);

            AddFunction(items, "type_of", "Return the MiniMacro2 runtime value kind.",
                "type_of(value)", "type_of(0)", "log type_of({\"x\": 1})\n", true,
                "value: any normal MiniMacro2 value",
                "String: number, string, bool, duration, array or dictionary",
                "No data errors for normal values.");
            AddFunction(items, "bit_and", "Signed 32-bit bitwise AND.",
                "bit_and(a, b)", "bit_and(12, 10)", "log text(bit_and(12, 10))\n", true,
                "a, b: exact signed 32-bit integers represented as Number",
                "Number containing the signed 32-bit result",
                "MM2-E-TYPE for fractional or out-of-range operands.");
            AddFunction(items, "bit_or", "Signed 32-bit bitwise OR.",
                "bit_or(a, b)", "bit_or(4, 8)", "log text(bit_or(4, 8))\n", true,
                "a, b: exact signed 32-bit integers represented as Number",
                "Number containing the signed 32-bit result",
                "MM2-E-TYPE for fractional or out-of-range operands.");
            AddFunction(items, "bit_xor", "Signed 32-bit bitwise XOR.",
                "bit_xor(a, b)", "bit_xor(15, 3)", "log text(bit_xor(15, 3))\n", true,
                "a, b: exact signed 32-bit integers represented as Number",
                "Number containing the signed 32-bit result",
                "MM2-E-TYPE for fractional or out-of-range operands.");
            AddFunction(items, "bit_not", "Signed 32-bit bitwise complement.",
                "bit_not(value)", "bit_not(0)", "log text(bit_not(0))\n", true,
                "value: exact signed 32-bit integer represented as Number",
                "Number containing the signed 32-bit result",
                "MM2-E-TYPE for a fractional or out-of-range operand.");
            AddFunction(items, "bit_shift_left", "Signed 32-bit left shift; high bits are discarded.",
                "bit_shift_left(value, count)", "bit_shift_left(1, 3)",
                "log text(bit_shift_left(1, 3))\n", true,
                "value: exact Int32; count: exact integer 0..31",
                "Number containing the signed 32-bit two's-complement result",
                "MM2-E-TYPE for invalid value or shift count.");
            AddFunction(items, "bit_shift_right", "Signed arithmetic 32-bit right shift.",
                "bit_shift_right(value, count)", "bit_shift_right(-8, 1)",
                "log text(bit_shift_right(-8, 1))\n", true,
                "value: exact Int32; count: exact integer 0..31",
                "Number containing the signed arithmetic-shift result",
                "MM2-E-TYPE for invalid value or shift count.");

            AddFunction(items, "floor", "Round down.", "floor(number)", "floor(1.8)",
                "log text(floor(1.8))\n", true);
            AddFunction(items, "ceil", "Round up.", "ceil(number)", "ceil(1.2)",
                "log text(ceil(1.2))\n", true);
            AddFunction(items, "clamp", "Clamp value to inclusive min/max.",
                "clamp(value, min, max)", "clamp(5, 0, 10)",
                "log text(clamp(5, 0, 10))\n", true);
            AddFunction(items, "sqrt", "Square root of a nonnegative number.",
                "sqrt(number)", "sqrt(9)", "log text(sqrt(9))\n", true);
            AddFunction(items, "pow", "Raise base to exponent.", "pow(base, exponent)",
                "pow(2, 3)", "log text(pow(2, 3))\n", true);
            AddFunction(items, "sin", "Sine in radians.", "sin(radians)", "sin(0)",
                "log text(sin(0))\n", true);
            AddFunction(items, "cos", "Cosine in radians.", "cos(radians)", "cos(0)",
                "log text(cos(0))\n", true);
            AddFunction(items, "atan2", "Two-argument arctangent.", "atan2(y, x)",
                "atan2(0, 1)", "log text(atan2(0, 1))\n", true);
            AddFunction(items, "distance", "Euclidean distance between two points.",
                "distance(x1, y1, x2, y2)", "distance(0, 0, 3, 4)",
                "log text(distance(0, 0, 3, 4))\n", true);
            AddFunction(items, "randomfloat", "Seeded floating value in [min,max).",
                "randomfloat(min, max)", "randomfloat(0, 1)",
                "log text(randomfloat(0, 1))\n", true);
            AddFunction(items, "sign", "Return -1, 0 or 1.", "sign(number)", "sign(-2)",
                "log text(sign(-2))\n", true);
            AddFunction(items, "replace", "Ordinal literal string replacement.",
                "replace(text, old, new)", "replace(\"abc\", \"b\", \"x\")",
                "log replace(\"abc\", \"b\", \"x\")\n", true);
            AddFunction(items, "split", "Split by a nonempty literal separator.",
                "split(text, separator)", "split(\"a,b\", \",\")",
                "log text(split(\"a,b\", \",\"))\n", true);
            AddFunction(items, "join", "Join an array of strings.",
                "join(array, separator)", "join([\"a\", \"b\"], \",\")",
                "log join([\"a\", \"b\"], \",\")\n", true);
            AddFunction(items, "startswith", "Ordinal case-sensitive prefix test.",
                "startswith(text, prefix)", "startswith(\"abc\", \"a\")",
                "log text(startswith(\"abc\", \"a\"))\n", true);
            AddFunction(items, "endswith", "Ordinal case-sensitive suffix test.",
                "endswith(text, suffix)", "endswith(\"abc\", \"c\")",
                "log text(endswith(\"abc\", \"c\"))\n", true);
            AddFunction(items, "isnumber", "Test invariant finite numeric text.",
                "isnumber(text)", "isnumber(\"42\")",
                "log text(isnumber(\"42\"))\n", true);
            AddFunction(items, "isempty", "Test whether a string has zero length.",
                "isempty(text)", "isempty(\"\")",
                "log text(isempty(\"\"))\n", true);
            AddFunction(items, "format", "Replace {n} placeholders; {{ and }} escape braces.",
                "format(template, ...)", "format(\"{0}-{1}\", \"a\", 2)",
                "log format(\"{0}-{1}\", \"a\", 2)\n", true);
            AddFunction(items, "regex_match", "Bounded CultureInvariant regex match.",
                "regex_match(text, pattern)", "regex_match(\"abc\", \"^a\")",
                "log text(regex_match(\"abc\", \"^a\"))\n", true);
            AddFunction(items, "regex_extract", "Return the full first regex match or empty text.",
                "regex_extract(text, pattern)", "regex_extract(\"abc\", \"b\")",
                "log regex_extract(\"abc\", \"b\")\n", true);
            AddFunction(items, "regex_replace", "Bounded regex replace with literal replacement.",
                "regex_replace(text, pattern, replacement)",
                "regex_replace(\"aba\", \"a\", \"x\")",
                "log regex_replace(\"aba\", \"a\", \"x\")\n", true);
            AddFunction(items, "ticks", "Monotonic milliseconds for the current execution clock.",
                "ticks()", "ticks()", "log text(ticks())\n", true);
            AddFunction(items, "hour", "Current wall-clock hour.", "hour()", "hour()",
                "log text(hour())\n", true);
            AddFunction(items, "minute", "Current wall-clock minute.", "minute()", "minute()",
                "log text(minute())\n", true);
            AddFunction(items, "second", "Current wall-clock second.", "second()", "second()",
                "log text(second())\n", true);
            AddFunction(items, "day", "Current wall-clock day of month.", "day()", "day()",
                "log text(day())\n", true);
            AddFunction(items, "month", "Current wall-clock month.", "month()", "month()",
                "log text(month())\n", true);
            AddFunction(items, "year", "Current wall-clock year.", "year()", "year()",
                "log text(year())\n", true);
            AddFunction(items, "weekday", "ISO weekday: Monday=1 ... Sunday=7.",
                "weekday()", "weekday()", "log text(weekday())\n", true);
            AddFunction(items, "datetime", "Invariant DateTimeOffset formatting using host wall clock or UTC fallback.",
                "datetime(format)", "datetime(\"yyyy-MM-dd HH:mm:ss zzz\")",
                "log datetime(\"yyyy-MM-dd\")\n", true);
            return items;
        }

        private static void AddSyntax(List<EditorCompletionItem> items, string id,
            string trigger, string description, string syntax, string insertText, string example)
            => items.Add(new EditorCompletionItem("core.syntax." + id, trigger,
                EditorCompletionKind.Syntax, description, syntax, insertText, example, "", false));

        private static void AddFunction(List<EditorCompletionItem> items, string name,
            string description, string syntax, string insertText, string example, bool fallback,
            string arguments = "", string returns = "", string errors = "")
            => items.Add(new EditorCompletionItem("core.function." + name, name,
                EditorCompletionKind.BuiltinFunction, description, syntax, insertText,
                example, "", fallback, arguments, returns, errors));
    }
}
