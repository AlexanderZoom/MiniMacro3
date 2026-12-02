using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    internal sealed class ExpressionParser
    {
        private readonly TokenCursor _cursor;
        private int _depth;
        internal ExpressionParser(TokenCursor cursor) { _cursor = cursor; }

        internal Expression Parse(int minPrecedence = 1)
        {
            if (_depth >= SyntaxResourceLimits.MaxNesting)
                _cursor.Fail("MM2-E-SYNTAX-DEPTH", "Expression nesting limit exceeded", _cursor.Current.Span);
            _depth++;
            try
            {
                Expression left = ParseUnary();
                while (TryPrecedence(_cursor.Current, out int precedence) && precedence >= minPrecedence)
                {
                    if (IsComparison(precedence) && left is BinaryExpression previous
                        && PrecedenceOf(previous.Operator) == precedence)
                        _cursor.Fail("MM2-E-COMPARE-CHAIN", "Comparison chains require 'and' between comparisons",
                            _cursor.Current.Span);
                    Token op = _cursor.Take();
                    var right = Parse(precedence + 1);
                    var binary = new BinaryExpression(op.Span, left, op.Text, right);
                    binary.SetExtent(left.Extent, right.Extent);
                    left = binary;
                }
                return left;
            }
            finally { _depth--; }
        }

        private Expression ParseUnary()
        {
            if (_cursor.Is(TokenKind.Operator, "-") || _cursor.Is(TokenKind.Name, "not"))
            {
                if (_depth >= SyntaxResourceLimits.MaxNesting)
                    _cursor.Fail("MM2-E-SYNTAX-DEPTH", "Unary expression nesting limit exceeded", _cursor.Current.Span);
                _depth++;
                try
                {
                    Token op = _cursor.Take();
                    var operand = ParseUnary();
                    var unary = new UnaryExpression(op.Span, op.Text, operand);
                    unary.SetExtent(op.Span, operand.Extent);
                    return unary;
                }
                finally { _depth--; }
            }
            return ParsePostfix();
        }

        private Expression ParsePostfix()
        {
            Expression expression = ParsePrimary();
            while (_cursor.Accept(TokenKind.LBracket))
            {
                Token opening = _cursor.Previous;
                if (_cursor.Is(TokenKind.RBracket))
                    _cursor.Fail("MM2-E-PARSE",
                        "Index expression cannot be empty", _cursor.Current.Span);
                Expression index = Parse();
                Token closing = _cursor.Expect(TokenKind.RBracket, null,
                    "Expected ']' after index expression");
                var indexed = new IndexExpression(opening.Span, expression, index);
                indexed.SetExtent(expression.Extent, closing.Span);
                expression = indexed;
            }
            return expression;
        }

        private Expression ParsePrimary()
        {
            Token token = _cursor.Current;
            if (_cursor.Accept(TokenKind.LBrace))
            {
                var entries = new List<DictionaryEntrySyntax>();
                var keys = new HashSet<string>(StringComparer.Ordinal);
                _cursor.SkipNewLines();
                if (!_cursor.Accept(TokenKind.RBrace))
                {
                    while (true)
                    {
                        if (entries.Count >= SyntaxResourceLimits.MaxCollectionLiteralElements)
                            _cursor.Fail("MM2-E-COLLECTION-BUDGET",
                                "Dictionary literal exceeds entry limit", _cursor.Current.Span);
                        Token key = _cursor.Expect(TokenKind.String, null,
                            "Expected a string key in dictionary literal");
                        string keyText = (string)key.Literal!;
                        if (!keys.Add(keyText))
                            _cursor.Fail("MM2-E-DICT-DUPLICATE",
                                "Dictionary literal contains a duplicate key", key.Span);
                        _cursor.Expect(TokenKind.Colon, null,
                            "Expected ':' after dictionary key");
                        Expression value = Parse();
                        entries.Add(new DictionaryEntrySyntax(keyText, value, key.Span));
                        _cursor.SkipNewLines();

                        if (_cursor.Accept(TokenKind.RBrace))
                            break;

                        if (!_cursor.Accept(TokenKind.Comma))
                            _cursor.Fail("MM2-E-PARSE",
                                "Expected ',' or '}' after dictionary entry",
                                _cursor.Current.Span);

                        Token comma = _cursor.Previous;
                        _cursor.SkipNewLines();
                        if (_cursor.Is(TokenKind.RBrace))
                            _cursor.Fail("MM2-E-PARSE",
                                "Trailing comma is not allowed in dictionary literal",
                                comma.Span);
                    }
                }
                var dictionary = new DictionaryExpression(token.Span, entries);
                dictionary.SetExtent(token.Span, _cursor.Previous.Span);
                return dictionary;
            }
            if (_cursor.Accept(TokenKind.LBracket))
            {
                var elements = new List<Expression>();
                if (!_cursor.Accept(TokenKind.RBracket))
                {
                    while (true)
                    {
                        if (_cursor.Is(TokenKind.Comma))
                            _cursor.Fail("MM2-E-PARSE",
                                "Expected array element before ','",
                                _cursor.Current.Span);
                        if (elements.Count >= SyntaxResourceLimits.MaxCollectionLiteralElements)
                            _cursor.Fail("MM2-E-COLLECTION-BUDGET",
                                "Array literal exceeds element limit", _cursor.Current.Span);
                        elements.Add(Parse());

                        if (_cursor.Accept(TokenKind.RBracket))
                            break;

                        if (!_cursor.Accept(TokenKind.Comma))
                            _cursor.Fail("MM2-E-PARSE",
                                "Expected ',' or ']' after array element",
                                _cursor.Current.Span);

                        Token comma = _cursor.Previous;
                        if (_cursor.Is(TokenKind.RBracket))
                            _cursor.Fail("MM2-E-PARSE",
                                "Trailing comma is not allowed in array literal",
                                comma.Span);
                    }
                }
                var array = new ArrayExpression(token.Span, elements);
                array.SetExtent(token.Span, _cursor.Previous.Span);
                return array;
            }
            if (_cursor.Accept(TokenKind.Number) || _cursor.Accept(TokenKind.String) || _cursor.Accept(TokenKind.Duration))
                return new LiteralExpression(token.Span, token.Literal!);
            if (_cursor.Accept(TokenKind.LParen))
            {
                if (_cursor.Is(TokenKind.RParen))
                    _cursor.Fail("MM2-E-PARSE",
                        "Parenthesized expression cannot be empty",
                        _cursor.Current.Span);
                Expression expr = Parse();
                Token closing = _cursor.Expect(TokenKind.RParen, null,
                    "Expected ')' after expression");
                expr.SetExtent(token.Span, closing.Span);
                return expr;
            }
            if (_cursor.Accept(TokenKind.Name))
            {
                if (token.Text == "true" || token.Text == "false")
                    return new LiteralExpression(token.Span, token.Text == "true");
                if (_cursor.Accept(TokenKind.LParen))
                {
                    var args = ParseArgumentsAfterOpen();
                    var call = new CallExpression(token.Span, token.Text, args);
                    call.SetExtent(token.Span, _cursor.Previous.Span);
                    return call;
                }
                return new NameExpression(token.Span, token.Text);
            }
            FailExpectedExpression();
            throw new ParseFailedException();
        }

        internal IReadOnlyList<Expression> ParseArgumentsAfterOpen()
        {
            var args = new List<Expression>();
            if (_cursor.Accept(TokenKind.RParen)) return args;

            while (true)
            {
                if (_cursor.Is(TokenKind.Comma))
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected argument before ','", _cursor.Current.Span);

                args.Add(Parse());

                if (_cursor.Accept(TokenKind.RParen))
                    return args;

                if (!_cursor.Accept(TokenKind.Comma))
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected ',' or ')' after argument",
                        _cursor.Current.Span);

                Token comma = _cursor.Previous;
                if (_cursor.Is(TokenKind.RParen))
                    _cursor.Fail("MM2-E-PARSE",
                        "Trailing comma is not allowed in argument list",
                        comma.Span);
            }
        }

        private void FailExpectedExpression()
        {
            Token current = _cursor.Current;
            Token previous = _cursor.Previous;

            if (previous.Kind == TokenKind.Operator)
                _cursor.Fail("MM2-E-PARSE",
                    "Expected expression after operator '" + previous.Text + "'",
                    previous.Span);

            if (previous.Kind == TokenKind.Range)
                _cursor.Fail("MM2-E-PARSE",
                    "Expected range end expression after '..'",
                    previous.Span);

            if (previous.Kind == TokenKind.Colon)
                _cursor.Fail("MM2-E-PARSE",
                    "Expected dictionary value after ':'",
                    previous.Span);

            if (previous.Kind == TokenKind.Comma)
                _cursor.Fail("MM2-E-PARSE",
                    "Expected expression after ','",
                    previous.Span);

            if (previous.Kind == TokenKind.Name)
            {
                switch (previous.Text)
                {
                    case "if":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected condition after 'if'", previous.Span);
                        break;
                    case "while":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected condition after 'while'", previous.Span);
                        break;
                    case "repeat":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected repeat count after 'repeat'", previous.Span);
                        break;
                    case "case":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected case value after 'case'", previous.Span);
                        break;
                    case "in":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected iterable or range expression after 'in'", previous.Span);
                        break;
                    case "not":
                        _cursor.Fail("MM2-E-PARSE",
                            "Expected expression after 'not'", previous.Span);
                        break;
                }
            }

            switch (current.Kind)
            {
                case TokenKind.Operator:
                    _cursor.Fail("MM2-E-PARSE",
                        "Unexpected operator '" + current.Text +
                        "' where an expression was expected", current.Span);
                    break;
                case TokenKind.Range:
                    _cursor.Fail("MM2-E-PARSE",
                        "Unexpected '..' where an expression was expected",
                        current.Span);
                    break;
                case TokenKind.Colon:
                    _cursor.Fail("MM2-E-PARSE",
                        "Unexpected ':' where an expression was expected",
                        current.Span);
                    break;
                case TokenKind.RParen:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before ')'", current.Span);
                    break;
                case TokenKind.RBracket:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before ']'", current.Span);
                    break;
                case TokenKind.RBrace:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before '}'", current.Span);
                    break;
                case TokenKind.Comma:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before ','", current.Span);
                    break;
                case TokenKind.LBrace:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before '{'", current.Span);
                    break;
                case TokenKind.NewLine:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before end of line", current.Span);
                    break;
                case TokenKind.Eof:
                    _cursor.Fail("MM2-E-PARSE",
                        "Expected expression before end of source", current.Span);
                    break;
            }

            _cursor.Fail("MM2-E-PARSE",
                "Unexpected token '" + current.Text +
                "' where an expression was expected", current.Span);
        }

        private static bool IsComparison(int precedence) => precedence == 3 || precedence == 4;

        private static int PrecedenceOf(string op)
            => op == "==" || op == "!=" ? 3
                : op == "<" || op == "<=" || op == ">" || op == ">=" ? 4 : 0;

        private static bool TryPrecedence(Token t, out int precedence)
        {
            precedence = 0;
            switch (t.Text)
            {
                case "or": precedence = 1; break;
                case "and": precedence = 2; break;
                case "==": case "!=": precedence = 3; break;
                case "<": case "<=": case ">": case ">=": precedence = 4; break;
                case "+": case "-": precedence = 5; break;
                case "*": case "/": case "%": precedence = 6; break;
            }
            return precedence != 0 && (t.Kind == TokenKind.Operator || t.Kind == TokenKind.Name);
        }
    }
}
