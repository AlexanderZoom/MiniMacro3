using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Core.Syntax;

/// <summary>LEX-07: every token and AST node from a representative grammar fixture
/// must carry bounded, one-based line/column and UTF-16 offset source locations.</summary>
internal static class AstLexicalSpanConformanceTests
{
    internal static Task RunAsync(Func<string, Func<Task>, Task> check)
        => check("LEX-07 token and complete AST source spans across mixed line endings", () =>
        {
            const string file = "nested-source.mm2";
            const string source =
                "local base = 3\r\n" +
                "run M(base)\r\n" +
                "macro M(a, d = 1) {\r\n" +
                "  local b = -a + d * 2\r\n" +
                "  if (b > 0 and true) { log text(b) } else { log 'no' }\r\n" +
                "  for i in 1..2 { continue }\r\n" +
                "  repeat 1 { break }\r\n" +
                "  while false { log 'never' }\r\n" +
                "  return b\r\n" +
                "}\r\n" +
                "proc P() { return 2 }\r\n";
            var lexer = new Lexer(source, file);
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0, "fixture lexes");
            var parsed = new ScriptParser(tokens).Parse();
            Require(parsed.Success, "fixture parses: " +
                string.Join(" | ", parsed.Diagnostics.Select(d => d.Code)));
            int checkedSpans = 0;
            foreach (var token in tokens)
            {
                Check(token.Span);
                if (token.Kind != TokenKind.Eof && token.Kind != TokenKind.NewLine)
                    Require(source.Substring(token.Span.Offset, token.Span.Length) == token.Text,
                        "token span contains exact text: " + token.Text);
            }
            var visited = new HashSet<string>(StringComparer.Ordinal);
            Statement(parsed.Document.Script);
            foreach (var declared in parsed.Document.Declarations)
            {
                Check(declared.Span);
                Check(declared.Extent);
                visited.Add(declared.IsMacro ? "Macro" : "Proc");
                foreach (var parameter in declared.Parameters)
                {
                    Check(parameter.Span);
                    Check(parameter.Extent);
                    if (parameter.DefaultValue != null) Expression(parameter.DefaultValue);
                }
                Statement(declared.Body);
            }
            foreach (var required in new[] { "Macro", "Proc", "BlockStatement", "VariableStatement",
                "ActionStatement", "RunStatement", "ReturnStatement", "IfStatement",
                "LoopStatement", "JumpStatement", "LiteralExpression", "NameExpression",
                "UnaryExpression", "BinaryExpression", "CallExpression" })
                Require(visited.Contains(required), "AST fixture exercises " + required);
            Require(checkedSpans >= 70, "validate source anchors and extents across all nodes");
            return Task.CompletedTask;

            void Check(SourceSpan span)
            {
                Require(span.File == file && span.Offset >= 0 && span.Length >= 0 &&
                    span.Offset <= source.Length && span.Length <= source.Length - span.Offset,
                    "bounded source span for " + span);
                int line = 1, column = 1;
                for (int i = 0; i < span.Offset; i++)
                {
                    if (source[i] == '\r')
                    {
                        if (i + 1 < span.Offset && source[i + 1] == '\n') i++;
                        line++; column = 1;
                    }
                    else if (source[i] == '\n') { line++; column = 1; }
                    else column++;
                }
                Require(span.Line == line && span.Column == column,
                    "one-based line/column at UTF-16 offset " + span.Offset);
                checkedSpans++;
            }

            void Statement(Statement statement)
            {
                visited.Add(statement.GetType().Name);
                Check(statement.Span);
                Check(statement.Extent);
                switch (statement)
                {
                    case BlockStatement block:
                        foreach (var item in block.Statements) Statement(item);
                        break;
                    case VariableStatement variable: Expression(variable.Value); break;
                    case ActionStatement action:
                        foreach (var argument in action.Arguments) Expression(argument);
                        break;
                    case RunStatement run: Expression(run.Call); break;
                    case ReturnStatement returnStatement:
                        if (returnStatement.Value != null) Expression(returnStatement.Value);
                        break;
                    case IfStatement conditional:
                        Expression(conditional.Condition);
                        Statement(conditional.ThenBlock);
                        if (conditional.ElseBranch != null) Statement(conditional.ElseBranch);
                        break;
                    case LoopStatement loop:
                        Expression(loop.First);
                        if (loop.Second != null) Expression(loop.Second);
                        Statement(loop.Body);
                        break;
                }
            }

            void Expression(Expression expression)
            {
                visited.Add(expression.GetType().Name);
                Check(expression.Span);
                Check(expression.Extent);
                switch (expression)
                {
                    case UnaryExpression unary: Expression(unary.Operand); break;
                    case BinaryExpression binary:
                        Expression(binary.Left);
                        Expression(binary.Right);
                        break;
                    case CallExpression call:
                        foreach (var arg in call.Arguments) Expression(arg);
                        break;
                }
            }
        });

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
