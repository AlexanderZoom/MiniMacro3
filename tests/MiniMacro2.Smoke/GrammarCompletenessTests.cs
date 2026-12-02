using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>DOC-02: every concrete public grammar AST form must have an exercised example.</summary>
internal static class GrammarCompletenessTests
{
    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    // Keep this independently readable beside docs/52_COMPLETE_GRAMMAR_MATRIX.md.
    private const string Grammar = """
        # implicit script, declarations and both forms of external actions
        local count = 0
        const fixedValue = 2
        local compound = 10
        compound += 2
        compound -= 1
        compound *= 2
        compound /= 2
        compound %= 7
        count = count + 1
        log 'string'
        log(text(count))
        run Work(2)
        run NoArgs
        if not false and (count == 1) or false { log 'then' }
        else if false { log 'elseif' } else { log 'else' }
        while count < 2 { count = count + 1 }
        repeat 2 {
            if count > 0 { continue }
            break
        }
        for index in 1..2 { log text(index) }
        if 2 <= 3 and 3 >= 2 and 2 != 3 and 2 == 2 { log 'comparison' }
        switch count {
            case 2 { log 'switch' }
            default { log 'switch-default' }
        }
        local arithmetic = -(4 / 2) + 3 % 2 * 5 - 2
        local duration = 5ms
        local merged = 'a' + 'b'
        local array = [1, 2]
        array[0] = array[1]
        local nested = [array, [3]]
        local dictionary = {"x": array}
        log text(nested[0][0])
        log text(dictionary["x"][0])
        for item in array { log text(item) }
        proc Work(value, extra = 1) { return value + extra }
        proc NoArgs {}
        macro EmptyMacro() { try { exit } catch {} finally {} }
        macro Named {
            run Work(1)
            return
        }
        """;

    private static void Explore(Expression expr, ISet<string> forms, ISet<string> operators)
    {
        forms.Add(expr.GetType().Name);
        switch (expr)
        {
            case UnaryExpression unary:
                operators.Add(unary.Operator);
                Explore(unary.Operand, forms, operators);
                break;
            case BinaryExpression binary:
                operators.Add(binary.Operator);
                Explore(binary.Left, forms, operators);
                Explore(binary.Right, forms, operators);
                break;
            case CallExpression call:
                foreach (var arg in call.Arguments) Explore(arg, forms, operators);
                break;
            case ArrayExpression array:
                foreach (var element in array.Elements) Explore(element, forms, operators);
                break;
            case DictionaryExpression dictionary:
                foreach (var entry in dictionary.Entries) Explore(entry.Value, forms, operators);
                break;
            case IndexExpression indexed:
                Explore(indexed.Target, forms, operators);
                Explore(indexed.Index, forms, operators);
                break;
        }
    }

    private static void Explore(Statement statement, ISet<string> statements,
        ISet<string> expressions, ISet<string> operators, ISet<string> variants)
    {
        statements.Add(statement.GetType().Name);
        switch (statement)
        {
            case BlockStatement block:
                foreach (var child in block.Statements) Explore(child, statements, expressions, operators, variants);
                break;
            case VariableStatement variable:
                variants.Add(variable.Declare
                    ? variable.ReadOnly ? "const" : "local"
                    : variable.AssignmentOperator == "="
                        ? "assignment" : "compound-assignment");
                Explore(variable.Value, expressions, operators);
                break;
            case IndexedAssignmentStatement indexed:
                variants.Add("indexed-assignment");
                foreach (var index in indexed.Indices) Explore(index, expressions, operators);
                Explore(indexed.Value, expressions, operators);
                break;
            case ActionStatement action:
                foreach (var arg in action.Arguments) Explore(arg, expressions, operators);
                break;
            case RunStatement run:
                Explore(run.Call, expressions, operators);
                break;
            case ReturnStatement returned:
                variants.Add(returned.Value == null ? "unit-return" : "value-return");
                if (returned.Value != null) Explore(returned.Value, expressions, operators);
                break;
            case ExitStatement exit:
                variants.Add("exit");
                foreach (var arg in exit.Arguments) Explore(arg, expressions, operators);
                break;
            case TryStatement guarded:
                variants.Add("try-catch-finally");
                Explore(guarded.TryBlock, statements, expressions, operators, variants);
                if (guarded.CatchBlock != null)
                    Explore(guarded.CatchBlock, statements, expressions, operators, variants);
                if (guarded.FinallyBlock != null)
                    Explore(guarded.FinallyBlock, statements, expressions, operators, variants);
                break;
            case SwitchStatement selection:
                variants.Add("switch");
                Explore(selection.Selector, expressions, operators);
                foreach (var clause in selection.Cases)
                {
                    Explore(clause.Value, expressions, operators);
                    Explore(clause.Body, statements, expressions, operators, variants);
                }
                if (selection.DefaultBlock != null)
                    Explore(selection.DefaultBlock, statements, expressions, operators, variants);
                break;
            case IfStatement conditional:
                variants.Add(conditional.ElseBranch == null ? "if" :
                    conditional.ElseBranch is IfStatement ? "else-if" : "else");
                Explore(conditional.Condition, expressions, operators);
                Explore(conditional.ThenBlock, statements, expressions, operators, variants);
                if (conditional.ElseBranch != null)
                    Explore(conditional.ElseBranch, statements, expressions, operators, variants);
                break;
            case LoopStatement loop:
                variants.Add(loop.Kind);
                Explore(loop.First, expressions, operators);
                if (loop.Second != null) Explore(loop.Second, expressions, operators);
                Explore(loop.Body, statements, expressions, operators, variants);
                break;
            case JumpStatement jump:
                variants.Add(jump.Kind);
                break;
        }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("DOC-02 every concrete AST statement, expression and operator is covered", () =>
        {
            var lex = new Lexer(Grammar);
            var parsed = new ScriptParser(lex.Tokenize()).Parse();
            Require(parsed.Success, "grammar matrix fails parser: " + string.Join(";", parsed.Diagnostics));
            Require(parsed.Document.Declarations.Count == 4 &&
                parsed.Document.Declarations.Any(d => d.IsMacro) &&
                parsed.Document.Declarations.Any(d => !d.IsMacro), "macro and proc declarations");
            var stmts = new HashSet<string>(StringComparer.Ordinal);
            var exprs = new HashSet<string>(StringComparer.Ordinal);
            var ops = new HashSet<string>(StringComparer.Ordinal);
            var forms = new HashSet<string>(StringComparer.Ordinal);
            Explore(parsed.Document.Script, stmts, exprs, ops, forms);
            foreach (var named in parsed.Document.Declarations)
            {
                Explore(named.Body, stmts, exprs, ops, forms);
                foreach (var p in named.Parameters)
                {
                    forms.Add(p.DefaultValue == null ? "required-param" : "default-param");
                    if (p.DefaultValue != null) Explore(p.DefaultValue, exprs, ops);
                }
            }
            var assembly = typeof(Statement).Assembly;
            var requiredStatements = assembly.GetTypes().Where(t => !t.IsAbstract &&
                typeof(Statement).IsAssignableFrom(t)).Select(t => t.Name).ToHashSet();
            var requiredExpressions = assembly.GetTypes().Where(t => !t.IsAbstract &&
                typeof(Expression).IsAssignableFrom(t)).Select(t => t.Name).ToHashSet();
            Require(stmts.SetEquals(requiredStatements), "undocumented AST statement: " +
                string.Join(",", requiredStatements.Except(stmts)));
            Require(exprs.SetEquals(requiredExpressions), "undocumented AST expression: " +
                string.Join(",", requiredExpressions.Except(exprs)));
            var expectedOperators = new[] { "+", "-", "*", "/", "%", "==", "!=", "<", "<=", ">", ">=", "and", "or", "not" };
            Require(ops.SetEquals(expectedOperators), "missing grammar operators: " +
                string.Join(",", expectedOperators.Except(ops)));
            var expectedForms = new[] { "local", "const", "assignment", "compound-assignment",
                "unit-return", "value-return",
                "if", "else-if", "else", "while", "repeat", "for", "foreach", "break", "continue",
                "exit", "try-catch-finally", "switch", "indexed-assignment",
                "required-param", "default-param" };
            Require(forms.SetEquals(expectedForms), "missing grammar form: " +
                string.Join(",", expectedForms.Except(forms)));
            return Task.CompletedTask;
        });
        await check("DOC-02 same documented grammar executes with exact mock trace", async () =>
        {
            var catalog = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(Grammar, catalog);
            Require(compiled.Success, "documented grammar must compile: " + string.Join(";", compiled.Diagnostics));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, catalog, host);
            Require(result.Status == MacroRunStatus.Completed, "documented grammar execution: " + result.ErrorCode);
            Require(host.Trace.SequenceEqual(new[] { "LOG:string", "LOG:1", "LOG:then",
                "LOG:1", "LOG:2", "LOG:comparison", "LOG:switch",
                "LOG:2", "LOG:2", "LOG:2", "LOG:2" }),
                "documented grammar trace: " + string.Join(";", host.Trace));
        });
        await check("DOC-02 forbidden grammar rejects entire program before host effects", () =>
        {
            var negatives = new[] {
                "log 'NEVER-RUN'\ntry { log 'bad' }\n",
                "log 'NEVER-RUN'\nlocal result = null\n",
                "log 'NEVER-RUN'\nif 1 { log 'bad' }\n",
                "log 'NEVER-RUN'\nlocal value = 1 < 2 < 3\n",
                "log 'NEVER-RUN'\nfor index in 1 { log 'bad' }\n",
                "log 'NEVER-RUN'\nproc Outer { proc Inner {} }\n",
                "log 'NEVER-RUN'\nexit 1\n",
                "log 'NEVER-RUN'\nswitch 1 { default {} case 1 {} }\n"
            };
            foreach (var invalid in negatives)
            {
                var registry = new CommandRegistry();
                var result = new MacroCompiler().Compile(invalid, registry);
                Require(!result.Success && result.Program == null && result.Diagnostics.Count > 0,
                    "forbidden construct compiled: " + invalid);
            }
            return Task.CompletedTask;
        });
    }
}
