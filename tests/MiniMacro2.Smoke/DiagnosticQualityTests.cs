using System.Text.RegularExpressions;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;
using MiniMacro2.Core.Runtime;

internal static class DiagnosticQualityTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("diagnostics arrays point at the actual separator error", () =>
        {
            const string trailing = "local ids = [\n    \"1\",\n]\n";
            Diagnostic comma = Require(trailing, "MM2-E-PARSE",
                "Trailing comma is not allowed in array literal");
            RequireChar(trailing, comma, ',');

            const string missing = "local x = [1 2]\n";
            Diagnostic missingComma = Require(missing, "MM2-E-PARSE",
                "Expected ',' or ']' after array element");
            RequireChar(missing, missingComma, '2');

            const string doubled = "local x = [1,,2]\n";
            Diagnostic doubledComma = Require(doubled, "MM2-E-PARSE",
                "Expected array element before ','");
            Require(doubledComma.Span.Offset == doubled.IndexOf(",,", StringComparison.Ordinal) + 1,
                "double comma anchor");
            return Task.CompletedTask;
        });

        await check("diagnostics dictionaries distinguish value separator and trailing comma", () =>
        {
            const string trailing = "local x = {\"a\": 1,}\n";
            Diagnostic comma = Require(trailing, "MM2-E-PARSE",
                "Trailing comma is not allowed in dictionary literal");
            RequireChar(trailing, comma, ',');

            const string missing = "local x = {\"a\": 1 \"b\": 2}\n";
            Diagnostic separator = Require(missing, "MM2-E-PARSE",
                "Expected ',' or '}' after dictionary entry");
            Require(separator.Span.Offset == missing.IndexOf("\"b\"", StringComparison.Ordinal),
                "dictionary missing-comma anchor");

            const string missingValue = "local x = {\"a\":}\n";
            Diagnostic value = Require(missingValue, "MM2-E-PARSE",
                "Expected dictionary value after ':'");
            RequireChar(missingValue, value, ':');
            return Task.CompletedTask;
        });

        await check("diagnostics argument and parameter lists identify separators", () =>
        {
            const string argumentTrailing = "local x = max(1,)\n";
            Diagnostic argumentComma = Require(argumentTrailing, "MM2-E-PARSE",
                "Trailing comma is not allowed in argument list");
            RequireChar(argumentTrailing, argumentComma, ',');

            const string argumentMissing = "local x = max(1 2)\n";
            Diagnostic argumentSeparator = Require(argumentMissing, "MM2-E-PARSE",
                "Expected ',' or ')' after argument");
            RequireChar(argumentMissing, argumentSeparator, '2');

            const string parameterTrailing = "proc P(a,) {}\n";
            Diagnostic parameterComma = Require(parameterTrailing, "MM2-E-PARSE",
                "Trailing comma is not allowed in parameter list");
            RequireChar(parameterTrailing, parameterComma, ',');

            const string parameterMissing = "proc P(a b) {}\n";
            Diagnostic parameterSeparator = Require(parameterMissing, "MM2-E-PARSE",
                "Expected ',' or ')' after parameter");
            RequireChar(parameterMissing, parameterSeparator, 'b');
            return Task.CompletedTask;
        });

        await check("diagnostics expression holes anchor the token that caused them", () =>
        {
            const string assignment = "local x =\n";
            Diagnostic assignmentHole = Require(assignment, "MM2-E-PARSE",
                "Expected expression after operator '='");
            RequireChar(assignment, assignmentHole, '=');

            const string binary = "local x = 1 +\n";
            Diagnostic binaryHole = Require(binary, "MM2-E-PARSE",
                "Expected expression after operator '+'");
            RequireChar(binary, binaryHole, '+');

            const string unexpectedOperator = "local x = (* 2)\n";
            Diagnostic badOperator = Require(unexpectedOperator, "MM2-E-PARSE",
                "Unexpected operator '*' where an expression was expected");
            RequireChar(unexpectedOperator, badOperator, '*');

            const string grouping = "local x = ()\n";
            Diagnostic emptyGroup = Require(grouping, "MM2-E-PARSE",
                "Parenthesized expression cannot be empty");
            RequireChar(grouping, emptyGroup, ')');

            const string indexing = "local a = [1]\nlocal x = a[]\n";
            Diagnostic emptyIndex = Require(indexing, "MM2-E-PARSE",
                "Index expression cannot be empty");
            RequireChar(indexing, emptyIndex, ']');

            const string range = "for i in 1..\n";
            Diagnostic rangeEnd = Require(range, "MM2-E-PARSE",
                "Expected range end expression after '..'");
            Require(rangeEnd.Span.Length == 2 &&
                range.Substring(rangeEnd.Span.Offset, rangeEnd.Span.Length) == "..",
                "range operator anchor");

            const string condition = "if {}\n";
            Diagnostic missingCondition = Require(condition, "MM2-E-PARSE",
                "Expected condition after 'if'");
            Require(condition.Substring(missingCondition.Span.Offset,
                missingCondition.Span.Length) == "if", "if keyword anchor");

            const string whileCondition = "while {}\n";
            Diagnostic missingWhile = Require(whileCondition, "MM2-E-PARSE",
                "Expected condition after 'while'");
            Require(whileCondition.Substring(missingWhile.Span.Offset,
                missingWhile.Span.Length) == "while", "while keyword anchor");

            const string repeatCount = "repeat {}\n";
            Diagnostic missingRepeat = Require(repeatCount, "MM2-E-PARSE",
                "Expected repeat count after 'repeat'");
            Require(repeatCount.Substring(missingRepeat.Span.Offset,
                missingRepeat.Span.Length) == "repeat", "repeat keyword anchor");

            const string forIterable = "for i in {}\n";
            Diagnostic missingIterable = Require(forIterable, "MM2-E-PARSE",
                "Expected iterable or range expression after 'in'");
            Require(forIterable.Substring(missingIterable.Span.Offset,
                missingIterable.Span.Length) == "in", "for in keyword anchor");

            const string switchCase = "switch 1 {\ncase\n}\n";
            Diagnostic missingCase = Require(switchCase, "MM2-E-PARSE",
                "Expected case value after 'case'");
            Require(switchCase.Substring(missingCase.Span.Offset,
                missingCase.Span.Length) == "case", "case keyword anchor");
            return Task.CompletedTask;
        });

        await check("diagnostics block recovery says which delimiter is wrong", () =>
        {
            const string extra = "}\n";
            Diagnostic extraBrace = Require(extra, "MM2-E-PARSE",
                "Unexpected '}' at top level");
            RequireChar(extra, extraBrace, '}');

            Require("if true\n", "MM2-E-PARSE",
                "Expected '{' to start block");
            Require("if true { log \"x\"\n", "MM2-E-PARSE",
                "Expected '}' to close block");
            return Task.CompletedTask;
        });

        await check("shipping expression parser has no bare generic expression diagnostic", () =>
        {
            string parserPath = Path.Combine(AppContext.BaseDirectory,
                "CompilerSources", "Syntax", "ExpressionParser.cs");
            Require(File.Exists(parserPath), "ExpressionParser source snapshot missing");
            string parserSource = File.ReadAllText(parserPath);
            Require(parserSource.IndexOf(
                "\"MM2-E-PARSE\", \"Expected expression\"",
                StringComparison.Ordinal) < 0,
                "bare generic Expected expression diagnostic returned");
            return Task.CompletedTask;
        });

        await check("diagnostic reference covers every shipping Core error code", () =>
        {
            string sourceRoot = Path.Combine(AppContext.BaseDirectory, "CompilerSources");
            string referencePath = Path.Combine(AppContext.BaseDirectory,
                "DiagnosticReference", "DIAGNOSTIC_REFERENCE.md");
            Require(Directory.Exists(sourceRoot), "compiler source snapshot missing");
            Require(File.Exists(referencePath), "diagnostic reference snapshot missing");

            var sourceCodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(sourceRoot, "*.cs",
                SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);
                foreach (Match match in Regex.Matches(source, @"MM2-E-[A-Z0-9-]+"))
                    sourceCodes.Add(match.Value);
            }

            string reference = File.ReadAllText(referencePath);
            string[] missing = sourceCodes
                .Where(code => reference.IndexOf(code, StringComparison.Ordinal) < 0)
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Require(missing.Length == 0,
                "undocumented Core diagnostics: " + string.Join(", ", missing));
            return Task.CompletedTask;
        });

        await check("diagnostics distinguish function action and procedure call kinds", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("diag", "1", "send", "telegram_send",
                CommandKind.Function, 1, 1, "",
                (args, token) => Task.FromResult(MacroValue.From(true)),
                resultKind: MacroValueKind.Bool));
            registry.Register(new CommandDescriptor("diag", "1", "notify", "notify",
                CommandKind.Action, 1, 1, "",
                (args, token) => Task.FromResult(MacroValue.Unit)));

            Diagnostic externalFunctionAsAction = Require(
                "telegram_send(\"x\")\n", registry, "MM2-E-CALL-KIND",
                "returns a value and cannot be used as an action");
            Require(externalFunctionAsAction.Span.Column == 1,
                "external function/action mismatch anchor");

            Require("local x = notify(\"x\")\n", registry, "MM2-E-CALL-KIND",
                "does not return a value and cannot be used as an expression");

            Require("lower(\"X\")\n", registry, "MM2-E-CALL-KIND",
                "returns a value and cannot be used as an action");

            Require("local x = log(\"x\")\n", registry, "MM2-E-CALL-KIND",
                "does not return a value and cannot be used as an expression");

            Require("proc P() {}\nP()\n", registry, "MM2-E-CALL-KIND",
                "use run P(...)");

            Require("run lower(\"x\")\n", registry, "MM2-E-CALL-KIND",
                "run requires a macro/procedure");

            Require("actually_missing\n", registry, "MM2-E-UNKNOWN-COMMAND",
                "Unknown action: actually_missing");

            Require("local x = actually_missing()\n", registry,
                "MM2-E-UNKNOWN-FUNCTION", "Unknown function: actually_missing");
            return Task.CompletedTask;
        });
    }

    private static Diagnostic Require(string source, string code, string message)
        => Require(source, new CommandRegistry(), code, message);

    private static Diagnostic Require(string source, CommandRegistry registry,
        string code, string message)
    {
        var compiled = new MacroCompiler().Compile(source, registry, "diagnostic-quality.mm2");
        Require(!compiled.Success && compiled.Program == null,
            "invalid source unexpectedly compiled: " + source);
        Diagnostic? diagnostic = compiled.Diagnostics.FirstOrDefault(d =>
            d.Code == code && d.Message.Contains(message, StringComparison.Ordinal));
        Require(diagnostic != null,
            "missing diagnostic " + code + " / " + message + ": " +
            string.Join("; ", compiled.Diagnostics));
        Require(diagnostic!.Span.File == "diagnostic-quality.mm2",
            "source file attribution");
        return diagnostic;
    }

    private static void RequireChar(string source, Diagnostic diagnostic, char expected)
    {
        Require(diagnostic.Span.Length == 1 &&
            diagnostic.Span.Offset >= 0 &&
            diagnostic.Span.Offset < source.Length &&
            source[diagnostic.Span.Offset] == expected,
            "expected anchor '" + expected + "', got " + diagnostic);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
