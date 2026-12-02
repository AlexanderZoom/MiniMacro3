using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class CoreConsumerDiagnosticQualityChecks
{
    internal static Task RunAsync()
    {
        const string arraySource = "local ids = [\n    \"1\",\n]\n";
        var array = new MacroCompiler().Compile(arraySource, new CommandRegistry(),
            "consumer-diagnostic.mm2");
        Diagnostic arrayDiagnostic = array.Diagnostics.Single(d =>
            d.Code == "MM2-E-PARSE" &&
            d.Message.Contains("Trailing comma is not allowed in array literal",
                StringComparison.Ordinal));
        Require(!array.Success && array.Program == null &&
            arraySource[arrayDiagnostic.Span.Offset] == ',' &&
            arrayDiagnostic.Span.Length == 1,
            "Core consumer sees precise trailing-comma span");

        const string assignmentSource = "local value =\n";
        var assignment = new MacroCompiler().Compile(
            assignmentSource, new CommandRegistry(), "consumer-diagnostic.mm2");
        Diagnostic assignmentDiagnostic = assignment.Diagnostics.Single(d =>
            d.Code == "MM2-E-PARSE" &&
            d.Message.Contains("Expected expression after operator '='",
                StringComparison.Ordinal));
        Require(assignmentSource[assignmentDiagnostic.Span.Offset] == '=',
            "Core consumer sees missing-expression anchor");

        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("consumer.diag", "1", "probe", "probe",
            CommandKind.Function, 0, 0, "",
            (args, token) => Task.FromResult(MacroValue.From(true)),
            resultKind: MacroValueKind.Bool));
        var functionAsAction = new MacroCompiler().Compile("probe()\n", registry);
        Require(!functionAsAction.Success &&
            functionAsAction.Diagnostics.Any(d => d.Code == "MM2-E-CALL-KIND" &&
                d.Message.Contains("returns a value", StringComparison.Ordinal)),
            "Core consumer distinguishes function from action");

        var unknown = new MacroCompiler().Compile("missing_command\n", registry);
        Require(!unknown.Success &&
            unknown.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
            "Core consumer preserves unknown-command diagnostic");

        Console.WriteLine("CoreConsumer diagnostic quality PASS");
        return Task.CompletedTask;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
