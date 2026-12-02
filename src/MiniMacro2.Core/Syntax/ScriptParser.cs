using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    public sealed class ParseResult
    {
        public ParseResult(ScriptDocument document, IReadOnlyList<Diagnostic> diagnostics)
        {
            Document = document;
            Diagnostics = SyntaxList.Freeze(diagnostics);
        }
        public ScriptDocument Document { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }
        public bool Success => Diagnostics.Count == 0;
    }

    public sealed class ScriptParser
    {
        private readonly List<Diagnostic> _diagnostics = new List<Diagnostic>();
        private readonly TokenCursor _cursor;
        private readonly ExpressionParser _expressions;
        private int _blockDepth;
        private int _conditionalDepth;
        private ParseResult? _cachedResult;

        public ScriptParser(IReadOnlyList<Token> tokens)
        {
            _cursor = new TokenCursor(tokens, _diagnostics);
            _expressions = new ExpressionParser(_cursor);
        }

        public ParseResult Parse()
        {
            // TokenCursor is consumed by parsing: return the first immutable result
            // rather than silently parsing a second, empty document.
            if (_cachedResult != null) return _cachedResult;
            var script = new List<Statement>();
            var named = new List<NamedBlock>();
            _cursor.SkipNewLines();
            while (!_cursor.AtEnd)
            {
                if (TooManyDiagnostics()) break;
                try
                {
                    if (_cursor.Is(TokenKind.RBrace))
                        _cursor.Fail("MM2-E-PARSE",
                            "Unexpected '}' at top level", _cursor.Current.Span);
                    if (_cursor.Is(TokenKind.Name, "macro") || _cursor.Is(TokenKind.Name, "proc"))
                        named.Add(ParseDeclaration());
                    else script.Add(ParseStatement());
                }
                catch (ParseFailedException) { _cursor.Recover(topLevel: true); }
                _cursor.SkipNewLines();
            }
            var start = script.Count > 0 ? script[0].Span : _cursor.Current.Span;
            var topLevel = new BlockStatement(start, script);
            if (script.Count > 0) topLevel.SetExtent(script[0].Extent, script[script.Count - 1].Extent);
            _cachedResult = new ParseResult(new ScriptDocument(topLevel, named), _diagnostics.ToArray());
            return _cachedResult;
        }

        private NamedBlock ParseDeclaration()
        {
            var keyword = _cursor.Take();
            var name = _cursor.Expect(TokenKind.Name, null, "Expected declaration name");
            var parameters = new List<Parameter>();
            if (_cursor.Accept(TokenKind.LParen) && !_cursor.Accept(TokenKind.RParen))
            {
                while (true)
                {
                    if (_cursor.Is(TokenKind.Comma))
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected parameter before ','", _cursor.Current.Span);

                    var param = _cursor.Expect(TokenKind.Name, null,
                        "Expected parameter name");
                    Expression? value = _cursor.Accept(TokenKind.Operator, "=")
                        ? _expressions.Parse() : null;
                    parameters.Add(new Parameter(param.Text, value, param.Span));

                    if (_cursor.Accept(TokenKind.RParen))
                        break;

                    if (!_cursor.Accept(TokenKind.Comma))
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected ',' or ')' after parameter",
                            _cursor.Current.Span);

                    Token comma = _cursor.Previous;
                    if (_cursor.Is(TokenKind.RParen))
                        _cursor.Fail("MM2-E-PARSE",
                            "Trailing comma is not allowed in parameter list",
                            comma.Span);
                }
            }
            var body = ParseBlock();
            return new NamedBlock(keyword.Text == "macro", name.Text, parameters, body, keyword.Span);
        }

        private Statement ParseStatement()
        {
            var token = _cursor.Expect(TokenKind.Name, null, "Expected statement");
            switch (token.Text)
            {
                case "const":
                    if (_cursor.Is(TokenKind.Name)
                        && _cursor.Peek(1).Kind == TokenKind.Operator
                        && _cursor.Peek(1).Text == "=")
                    {
                        var constant = _cursor.Take();
                        _cursor.Take();
                        var constantValue = _expressions.Parse();
                        _cursor.EndStatement();
                        var constantDeclaration = new VariableStatement(
                            token.Span, constant.Text, constantValue, true, true);
                        constantDeclaration.SetExtent(token.Span, constantValue.Extent);
                        return constantDeclaration;
                    }
                    goto default;
                case "local":
                    var variable = _cursor.Expect(TokenKind.Name, null, "Expected variable name");
                    _cursor.Expect(TokenKind.Operator, "=", "Expected '='");
                    var value = _expressions.Parse();
                    _cursor.EndStatement();
                    var declared = new VariableStatement(token.Span, variable.Text, value, true);
                    declared.SetExtent(token.Span, value.Extent);
                    return declared;
                case "return":
                    Expression? returned = _cursor.Is(TokenKind.NewLine) || _cursor.Is(TokenKind.RBrace) || _cursor.AtEnd
                        ? null : _expressions.Parse();
                    _cursor.EndStatement();
                    var returnStatement = new ReturnStatement(token.Span, returned);
                    if (returned != null) returnStatement.SetExtent(token.Span, returned.Extent);
                    return returnStatement;
                case "exit":
                    if (IsAssignmentOperator(_cursor.Current))
                    {
                        var exitOperator = _cursor.Take();
                        Expression exitValue = _expressions.Parse();
                        _cursor.EndStatement();
                        var exitAssignment = new VariableStatement(
                            token.Span, token.Text, exitValue, false, false, exitOperator.Text);
                        exitAssignment.SetExtent(token.Span, exitValue.Extent);
                        return exitAssignment;
                    }
                    if (_cursor.Is(TokenKind.LBracket))
                    {
                        var exitIndices = new List<Expression>();
                        do
                        {
                            _cursor.Take();
                            exitIndices.Add(_expressions.Parse());
                            _cursor.Expect(TokenKind.RBracket, null, "Expected ']' after assignment index");
                        } while (_cursor.Is(TokenKind.LBracket));
                        _cursor.Expect(TokenKind.Operator, "=", "Expected '=' after indexed target");
                        Expression exitIndexedValue = _expressions.Parse();
                        _cursor.EndStatement();
                        var exitIndexed = new IndexedAssignmentStatement(
                            token.Span, token.Text, exitIndices, exitIndexedValue);
                        exitIndexed.SetExtent(token.Span, exitIndexedValue.Extent);
                        return exitIndexed;
                    }
                    bool exitParentheses = _cursor.Accept(TokenKind.LParen);
                    IReadOnlyList<Expression> exitArguments;
                    if (exitParentheses)
                    {
                        exitArguments = _expressions.ParseArgumentsAfterOpen();
                    }
                    else
                    {
                        var bareExitArguments = new List<Expression>();
                        if (!_cursor.Is(TokenKind.NewLine) && !_cursor.Is(TokenKind.RBrace)
                            && !_cursor.AtEnd)
                        {
                            do { bareExitArguments.Add(_expressions.Parse()); }
                            while (_cursor.Accept(TokenKind.Comma));
                        }
                        exitArguments = bareExitArguments;
                    }
                    var exitStatement = new ExitStatement(token.Span, exitArguments);
                    if (exitParentheses)
                        exitStatement.SetExtent(token.Span, _cursor.Previous.Span);
                    else if (exitArguments.Count > 0)
                        exitStatement.SetExtent(token.Span, exitArguments[exitArguments.Count - 1].Extent);
                    _cursor.EndStatement();
                    return exitStatement;
                case "switch":
                    var switchStatement = TryParseSwitch(token);
                    if (switchStatement != null) return switchStatement;
                    goto default;
                case "try":
                    if (_cursor.Is(TokenKind.LBrace)) return ParseTry(token);
                    goto default;
                case "run":
                    var callee = _cursor.Expect(TokenKind.Name, null, "Expected macro/procedure name");
                    bool hasParentheses = _cursor.Accept(TokenKind.LParen);
                    IReadOnlyList<Expression> args = hasParentheses
                        ? _expressions.ParseArgumentsAfterOpen() : new List<Expression>();
                    var call = new CallExpression(callee.Span, callee.Text, args);
                    if (hasParentheses) call.SetExtent(callee.Span, _cursor.Previous.Span);
                    var runStatement = new RunStatement(token.Span, call);
                    runStatement.SetExtent(token.Span, call.Extent);
                    _cursor.EndStatement();
                    return runStatement;
                case "if": return ParseIf(token);
                case "while":
                case "repeat":
                    if (_cursor.Is(TokenKind.LBrace))
                        _cursor.Fail("MM2-E-PARSE",
                            token.Text == "while"
                                ? "Expected condition after 'while'"
                                : "Expected repeat count after 'repeat'",
                            token.Span);
                    var condition = _expressions.Parse();
                    var loopBody = ParseBlock();
                    var loop = new LoopStatement(token.Span, token.Text, null, condition, null, loopBody);
                    loop.SetExtent(token.Span, loopBody.Extent);
                    return loop;
                case "for":
                    var iterationName = _cursor.Expect(TokenKind.Name, null, "Expected for variable");
                    _cursor.Expect(TokenKind.Name, "in", "Expected 'in'");
                    Token inToken = _cursor.Previous;
                    if (_cursor.Is(TokenKind.LBrace))
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected iterable or range expression after 'in'",
                            inToken.Span);
                    var first = _expressions.Parse();
                    Expression? last = null;
                    string forKind = "foreach";
                    if (_cursor.Accept(TokenKind.Range))
                    {
                        Token rangeToken = _cursor.Previous;
                        if (_cursor.Is(TokenKind.LBrace) || _cursor.Is(TokenKind.NewLine)
                            || _cursor.AtEnd)
                            _cursor.Fail("MM2-E-PARSE",
                                "Expected range end expression after '..'",
                                rangeToken.Span);
                        last = _expressions.Parse();
                        forKind = "for";
                    }
                    var forBody = ParseBlock();
                    var forLoop = new LoopStatement(token.Span, forKind, iterationName.Text, first, last, forBody);
                    forLoop.SetExtent(token.Span, forBody.Extent);
                    return forLoop;
                case "break":
                case "continue":
                    _cursor.EndStatement();
                    return new JumpStatement(token.Span, token.Text);
                default:
                    if (_cursor.Is(TokenKind.LBracket))
                    {
                        var indices = new List<Expression>();
                        do
                        {
                            _cursor.Take();
                            indices.Add(_expressions.Parse());
                            _cursor.Expect(TokenKind.RBracket, null, "Expected ']' after assignment index");
                        } while (_cursor.Is(TokenKind.LBracket));
                        _cursor.Expect(TokenKind.Operator, "=", "Expected '=' after indexed target");
                        Expression rhs = _expressions.Parse();
                        _cursor.EndStatement();
                        var indexed = new IndexedAssignmentStatement(token.Span, token.Text, indices, rhs);
                        indexed.SetExtent(token.Span, rhs.Extent);
                        return indexed;
                    }
                    if (IsAssignmentOperator(_cursor.Current))
                    {
                        var assignmentOperator = _cursor.Take();
                        Expression rhs = _expressions.Parse();
                        _cursor.EndStatement();
                        var assignment = new VariableStatement(
                            token.Span, token.Text, rhs, false, false, assignmentOperator.Text);
                        assignment.SetExtent(token.Span, rhs.Extent);
                        return assignment;
                    }
                    if (_cursor.Accept(TokenKind.LParen))
                    {
                        var parenArgs = _expressions.ParseArgumentsAfterOpen();
                        var action = new ActionStatement(token.Span, token.Text, parenArgs);
                        action.SetExtent(token.Span, _cursor.Previous.Span);
                        _cursor.EndStatement();
                        return action;
                    }
                    var arguments = new List<Expression>();
                    if (!_cursor.Is(TokenKind.NewLine) && !_cursor.Is(TokenKind.RBrace) && !_cursor.AtEnd)
                    {
                        do { arguments.Add(_expressions.Parse()); } while (_cursor.Accept(TokenKind.Comma));
                    }
                    var bareAction = new ActionStatement(token.Span, token.Text, arguments);
                    if (arguments.Count > 0)
                        bareAction.SetExtent(token.Span, arguments[arguments.Count - 1].Extent);
                    _cursor.EndStatement();
                    return bareAction;
            }
        }

        private Statement? TryParseSwitch(Token token)
        {
            int position = _cursor.Position;
            int diagnosticCount = _cursor.DiagnosticCount;
            Expression selector;
            try
            {
                selector = _expressions.Parse();
            }
            catch (ParseFailedException)
            {
                _cursor.Restore(position, diagnosticCount);
                return null;
            }
            if (!_cursor.Is(TokenKind.LBrace))
            {
                _cursor.Restore(position, diagnosticCount);
                return null;
            }
            return ParseSwitch(token, selector);
        }

        private Statement ParseSwitch(Token token, Expression selector)
        {
            if (_blockDepth >= SyntaxResourceLimits.MaxNesting)
                _cursor.Fail("MM2-E-SYNTAX-DEPTH", "Switch nesting limit exceeded", token.Span);
            _blockDepth++;
            try
            {
                _cursor.Expect(TokenKind.LBrace, null, "Expected '{' after switch selector");
                _cursor.SkipNewLines();
                var cases = new List<SwitchCaseClause>();
                BlockStatement? defaultBlock = null;
                while (!_cursor.Is(TokenKind.RBrace) && !_cursor.AtEnd)
                {
                    if (TooManyDiagnostics()) throw new ParseFailedException();
                    if (_cursor.Accept(TokenKind.Name, "case"))
                    {
                        var caseToken = _cursor.Previous;
                        Expression value = _expressions.Parse();
                        var body = ParseBlock();
                        cases.Add(new SwitchCaseClause(caseToken.Span, value, body));
                        _cursor.SkipNewLines();
                        continue;
                    }
                    if (_cursor.Accept(TokenKind.Name, "default"))
                    {
                        var defaultToken = _cursor.Previous;
                        if (defaultBlock != null)
                            _cursor.Fail("MM2-E-PARSE", "Duplicate switch default", defaultToken.Span);
                        defaultBlock = ParseBlock();
                        _cursor.SkipNewLines();
                        if (!_cursor.Is(TokenKind.RBrace))
                            _cursor.Fail("MM2-E-PARSE", "switch default must be the final clause",
                                _cursor.Current.Span);
                        continue;
                    }
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected case, default or '}' in switch", _cursor.Current.Span);
                }
                var end = _cursor.Expect(TokenKind.RBrace, null, "Expected '}' after switch");
                var statement = new SwitchStatement(token.Span, selector, cases, defaultBlock);
                statement.SetExtent(token.Span, end.Span);
                return statement;
            }
            finally { _blockDepth--; }
        }

        private Statement ParseTry(Token token)
        {
            var body = ParseBlock();
            _cursor.SkipNewLines();
            BlockStatement? catchBlock = null;
            BlockStatement? finallyBlock = null;
            string? catchCodeName = null;
            string? catchMessageName = null;
            if (_cursor.Accept(TokenKind.Name, "catch"))
            {
                if (_cursor.Accept(TokenKind.LParen))
                {
                    catchCodeName = _cursor.Expect(TokenKind.Name, null,
                        "Expected catch error-code variable").Text;
                    _cursor.Expect(TokenKind.Comma, null,
                        "Expected ',' between catch error variables");
                    Token separator = _cursor.Previous;
                    if (_cursor.Is(TokenKind.RParen))
                        _cursor.Fail("MM2-E-PARSE",
                            "catch requires both code and message variables",
                            separator.Span);
                    catchMessageName = _cursor.Expect(TokenKind.Name, null,
                        "Expected catch error-message variable").Text;
                    if (_cursor.Is(TokenKind.Comma))
                        _cursor.Fail("MM2-E-PARSE",
                            "catch accepts exactly two variables: code, message",
                            _cursor.Current.Span);
                    _cursor.Expect(TokenKind.RParen, null,
                        "Expected ')' after catch error variables");
                }
                catchBlock = ParseBlock();
                _cursor.SkipNewLines();
            }
            if (_cursor.Accept(TokenKind.Name, "finally"))
                finallyBlock = ParseBlock();
            if (catchBlock == null && finallyBlock == null)
                _cursor.Fail("MM2-E-PARSE", "try requires catch and/or finally", token.Span);
            var statement = new TryStatement(token.Span, body, catchBlock, finallyBlock,
                catchCodeName, catchMessageName);
            statement.SetExtent(token.Span, (finallyBlock ?? catchBlock ?? body).Extent);
            return statement;
        }

        private Statement ParseIf(Token token)
        {
            if (_conditionalDepth >= SyntaxResourceLimits.MaxNesting)
                _cursor.Fail("MM2-E-SYNTAX-DEPTH", "Conditional nesting limit exceeded", token.Span);
            _conditionalDepth++;
            try
            {
                if (_cursor.Is(TokenKind.LBrace))
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected condition after 'if'", token.Span);
                var condition = _expressions.Parse();
                var whenTrue = ParseBlock();
                _cursor.SkipNewLines();
                Statement? whenFalse = null;
                if (_cursor.Accept(TokenKind.Name, "else"))
                {
                    if (_cursor.Is(TokenKind.Name, "if")) whenFalse = ParseIf(_cursor.Take());
                    else whenFalse = ParseBlock();
                }
                var branch = new IfStatement(token.Span, condition, whenTrue, whenFalse);
                branch.SetExtent(token.Span, whenFalse?.Extent ?? whenTrue.Extent);
                return branch;
            }
            finally { _conditionalDepth--; }
        }

        private BlockStatement ParseBlock()
        {
            if (_blockDepth >= SyntaxResourceLimits.MaxNesting)
                _cursor.Fail("MM2-E-SYNTAX-DEPTH", "Block nesting limit exceeded", _cursor.Current.Span);
            _blockDepth++;
            try
            {
                var opening = _cursor.Expect(TokenKind.LBrace, null, "Expected '{' to start block");
                _cursor.SkipNewLines();
                var items = new List<Statement>();
                while (!_cursor.Is(TokenKind.RBrace) && !_cursor.AtEnd)
                {
                    if (TooManyDiagnostics()) throw new ParseFailedException();
                    try { items.Add(ParseStatement()); }
                    catch (ParseFailedException) { _cursor.Recover(); }
                    _cursor.SkipNewLines();
                }
                var end = _cursor.Expect(TokenKind.RBrace, null, "Expected '}' to close block");
                var block = new BlockStatement(end.Span, items);
                block.SetExtent(opening.Span, end.Span);
                return block;
            }
            finally { _blockDepth--; }
        }

        private static bool IsAssignmentOperator(Token token)
            => token.Kind == TokenKind.Operator
                && (token.Text == "=" || token.Text == "+=" || token.Text == "-="
                    || token.Text == "*=" || token.Text == "/=" || token.Text == "%=");

        private bool TooManyDiagnostics()
        {
            if (_diagnostics.Count < SyntaxResourceLimits.MaxDiagnostics) return false;
            if (_diagnostics.Count == SyntaxResourceLimits.MaxDiagnostics)
                _diagnostics.Add(new Diagnostic("MM2-E-DIAGNOSTIC-BUDGET",
                    "Too many parser diagnostics", _cursor.Current.Span));
            return true;
        }
    }
}
