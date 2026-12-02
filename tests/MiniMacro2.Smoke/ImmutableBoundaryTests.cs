using System.Collections.Generic;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class ImmutableBoundaryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await RunAstAsync(check);
        await RunLexingAsync(check);
        await RunParserAsync(check);
        await RunCompiledAsync(check);
        await RunHostAsync(check);
    }

    private static async Task RunAstAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Caller-owned AST statement list cannot retarget a block", () =>
        {
            var span = At(1);
            var source = new List<Statement> { new ReturnStatement(span, null) };
            var block = new BlockStatement(span, source);
            source[0] = new JumpStatement(span, "break");
            Assert(block.Statements[0] is ReturnStatement, "defensive statement copy");
            RejectChange(block.Statements, new JumpStatement(span, "continue"));
            return Task.CompletedTask;
        });
        await check("Caller-owned action arguments cannot change after construction", () =>
        {
            var span = At(1);
            var args = new List<Expression> { new LiteralExpression(span, "safe") };
            var action = new ActionStatement(span, "log", args);
            args[0] = new LiteralExpression(span, "unsafe");
            Assert(((LiteralExpression)action.Arguments[0]).Value.Equals("safe"), "action copy");
            RejectChange(action.Arguments, new LiteralExpression(span, "replacement"));
            return Task.CompletedTask;
        });
        await check("Caller-owned function arguments cannot change after construction", () =>
        {
            var span = At(1);
            var args = new List<Expression> { new LiteralExpression(span, "safe") };
            var call = new CallExpression(span, "text", args);
            args.Clear();
            Assert(call.Arguments.Count == 1, "call copy");
            RejectChange(call.Arguments, new LiteralExpression(span, 3.0));
            return Task.CompletedTask;
        });
        await check("Procedure parameters and document declarations are frozen", () =>
        {
            var span = At(1);
            var parameters = new List<Parameter> { new Parameter("a", null, span) };
            var body = new BlockStatement(span, new List<Statement>());
            var procedure = new NamedBlock(false, "P", parameters, body, span);
            parameters.Clear();
            Assert(procedure.Parameters.Count == 1, "parameter copy");
            RejectChange(procedure.Parameters, new Parameter("b", null, span));
            var declarations = new List<NamedBlock> { procedure };
            var document = new ScriptDocument(body, declarations);
            declarations.Clear();
            Assert(document.Declarations.Count == 1, "declaration copy");
            RejectChange(document.Declarations, procedure);
            return Task.CompletedTask;
        });
        await check("Empty AST lists reject additions", () =>
        {
            var block = new BlockStatement(At(1), new List<Statement>());
            RejectChange(block.Statements, new ReturnStatement(At(1), null));
            return Task.CompletedTask;
        });
    }

    private static async Task RunLexingAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Lexer tokens are stable and immutable on repeat access", () =>
        {
            var lexer = new Lexer("log \"safe\"\n");
            var tokens = lexer.Tokenize();
            Assert(ReferenceEquals(tokens, lexer.Tokenize()), "same snapshot");
            RejectChange(tokens, new Token(TokenKind.Eof, "", null, At(1)));
            Assert(tokens[0].Text == "log", "original token intact");
            return Task.CompletedTask;
        });
        await check("Lexer diagnostics cannot be overwritten", () =>
        {
            var lexer = new Lexer("@\n");
            lexer.Tokenize();
            Assert(lexer.Diagnostics.Count != 0, "lexical diagnostic");
            RejectChange(lexer.Diagnostics, new Diagnostic("fake", "fake", At(1)));
            Assert(lexer.Diagnostics[0].Code == "MM2-E-LEX", "original diagnostic");
            return Task.CompletedTask;
        });
    }

    private static async Task RunParserAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Parse diagnostics cannot be overwritten", () =>
        {
            var parsed = new ScriptParser(new Lexer("local = 1\n").Tokenize()).Parse();
            Assert(!parsed.Success, "parse rejected");
            RejectChange(parsed.Diagnostics, new Diagnostic("fake", "fake", At(1)));
            return Task.CompletedTask;
        });
        await check("Compile diagnostics cannot be overwritten", () =>
        {
            var result = new MacroCompiler().Compile("if 1 { log \"bad\" }\n", new CommandRegistry());
            Assert(!result.Success && result.Diagnostics.Count != 0, "semantic rejection");
            RejectChange(result.Diagnostics, new Diagnostic("fake", "fake", At(1)));
            return Task.CompletedTask;
        });
        await check("Public command catalog is immutable and repeatable", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Descriptor());
            var catalog = registry.Snapshot();
            Assert(ReferenceEquals(catalog.Commands, catalog.Commands), "stable metadata view");
            RejectChange(catalog.Commands, Descriptor());
            Assert(catalog.TryGet("beep", out var descriptor) && descriptor.CommandId == "beep", "catalog intact");
            return Task.CompletedTask;
        });
        await check("Parser rejects an empty token stream explicitly", () =>
        {
            RejectParser(new List<Token>());
            return Task.CompletedTask;
        });
        await check("Parser rejects a stream without final EOF", () =>
        {
            RejectParser(new List<Token> { new Token(TokenKind.Name, "log", null, At(1)) });
            return Task.CompletedTask;
        });
        await check("Parser rejects early EOF tokens", () =>
        {
            RejectParser(new List<Token> { new Token(TokenKind.Eof, "", null, At(1)),
                new Token(TokenKind.Eof, "", null, At(1)) });
            return Task.CompletedTask;
        });
        await check("Parser snapshots a caller-owned token stream", () =>
        {
            var tokens = new Lexer("log \"safe\"\n").Tokenize().ToList();
            var parser = new ScriptParser(tokens);
            tokens.Clear();
            var result = parser.Parse();
            Assert(result.Success && result.Document.Script.Statements.Count == 1, "parser token snapshot");
            return Task.CompletedTask;
        });
        await check("Unicode digits cannot enter ASCII identifiers", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("local a\u0661 = 3\nlog \"never\"\n", registry);
            Assert(!compiled.Success && compiled.Program == null, "compile rejected");
            Assert(compiled.Diagnostics.Any(d => d.Code == "MM2-E-LEX" && d.Span.Line == 1),
                "non-ASCII identifier diagnostic");
            var valid = new MacroCompiler().Compile("local a1 = 3\nlog text(a1)\n", registry);
            Assert(valid.Success, "ASCII identifier accepted");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(valid.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:3" }),
                "ASCII identifier E2E");
        });
    }

    private static async Task RunCompiledAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Compiled AST cannot be modified before execution", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"safe\"\n", registry);
            Assert(compiled.Success, "compile");
            RejectChange(compiled.Program!.Ast.Script.Statements, new ActionStatement(At(1), "log",
                new Expression[] { new LiteralExpression(At(1), "injected") }));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:safe" }),
                "compiled program unchanged");
        });
        await check("Nested compiled function arguments resist mutation", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log upper(\"safe\")\n", registry);
            Assert(compiled.Success, "compile");
            var action = (ActionStatement)compiled.Program!.Ast.Script.Statements[0];
            var call = (CallExpression)action.Arguments[0];
            RejectChange(call.Arguments, new LiteralExpression(At(1), "injected"));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:SAFE" }),
                "function argument unchanged");
        });
    }

    private static async Task RunHostAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host callback receives read-only validated arguments", async () =>
        {
            var registry = new CommandRegistry();
            var received = new List<string>();
            registry.Register(new CommandDescriptor("plugin", "1", "echo", "plugin_echo",
                CommandKind.Action, 1, 1, "", (args, token) =>
                {
                    RejectChange(args, MacroValue.From("injected"));
                    received.Add(args[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }));
            var compiled = new MacroCompiler().Compile("plugin_echo upper(\"safe\")\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && received.SequenceEqual(new[] { "SAFE" }),
                "immutable host argument E2E");
        });
        await check("Concurrent executions isolate host argument snapshots", async () =>
        {
            var registry = new CommandRegistry();
            var seen = new List<string>();
            var gate = new object();
            registry.Register(new CommandDescriptor("plugin", "1", "echo", "plugin_echo",
                CommandKind.Action, 1, 1, "", async (args, token) =>
                {
                    RejectChange(args, MacroValue.From("injected"));
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    lock (gate) seen.Add(args[0].AsString());
                    return MacroValue.Unit;
                }, argumentTypes: new[] { MacroValueKind.String }));
            var compiled = new MacroCompiler().Compile("plugin_echo \"same\"\n", registry);
            Assert(compiled.Success, "compile");
            var runtime = new MacroRuntime();
            var outcomes = await Task.WhenAll(
                runtime.RunAsync(compiled.Program!, registry, new RecordingHost()),
                runtime.RunAsync(compiled.Program!, registry, new RecordingHost()));
            Assert(outcomes.All(o => o.Status == MacroRunStatus.Completed)
                && seen.Count == 2 && seen.All(v => v == "same"), "isolated callbacks");
        });
        await check("Runtime fault call stack cannot be overwritten", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("proc P() { return 1 / 0 }\nlog text(P())\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Faulted && result.CallStack.Count != 0, "fault stack");
            string first = result.CallStack[0];
            RejectChange(result.CallStack, "injected");
            Assert(result.CallStack[0] == first, "fault stack intact");
        });
    }

    private static CommandDescriptor Descriptor() => new CommandDescriptor("example", "1", "beep", "beep",
        CommandKind.Action, 0, 0, "", (a, t) => Task.FromResult(MacroValue.Unit));
    private static SourceSpan At(int line) => new SourceSpan("test.mm2", line, 1, 0, 1);
    private static void RejectParser(IReadOnlyList<Token> tokens)
    {
        try { _ = new ScriptParser(tokens); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid token stream accepted");
    }
    private static void RejectChange<T>(IReadOnlyList<T> items, T replacement)
    {
        if (!(items is IList<T> writable)) throw new InvalidOperationException("No list mutation probe");
        try
        {
            if (writable.Count == 0) writable.Add(replacement);
            else writable[0] = replacement;
        }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Public collection is writable");
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
