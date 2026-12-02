using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    internal sealed class TokenCursor
    {
        private readonly IReadOnlyList<Token> _tokens;
        private readonly List<Diagnostic> _diagnostics;
        private int _position;

        internal TokenCursor(IReadOnlyList<Token> tokens, List<Diagnostic> diagnostics)
        {
            if (tokens == null) throw new ArgumentNullException(nameof(tokens));
            // Snapshot exactly once before validating EOF. A caller-owned
            // IReadOnlyList may have an unbounded or inconsistent enumerator.
            // Keep the public parser's parameter contract stable even if the
            // generic collection snapshot detects a broken Count/indexer.
            // Never expose an external collection exception or its details.
            try { _tokens = SyntaxList.Freeze(tokens, SyntaxResourceLimits.MaxTokens + 1); }
            catch (ArgumentException) { throw InvalidTokens(); }
            if (_tokens.Count == 0 || !ValidToken(_tokens[_tokens.Count - 1])
                || _tokens[_tokens.Count - 1].Kind != TokenKind.Eof)
                throw InvalidTokens();
            int sourceUnits = 0;
            for (int i = 0; i < _tokens.Count - 1; i++)
            {
                var token = _tokens[i];
                if (!ValidToken(token) || token.Kind == TokenKind.Eof
                    || token.Text.Length > SyntaxResourceLimits.MaxSourceCodeUnits - sourceUnits)
                    throw InvalidTokens();
                sourceUnits += token.Text.Length;
            }
            _diagnostics = diagnostics;
        }
        private static bool ValidToken(Token? token)
            => token != null && token.Kind >= TokenKind.Name && token.Kind <= TokenKind.Eof
                && token.Text != null && token.Span != null && token.Span.File != null
                && token.Span.Line >= 1 && token.Span.Column >= 1
                && token.Span.Offset >= 0 && token.Span.Length >= 0
                && token.Span.Offset <= int.MaxValue - token.Span.Length
                && (token.Kind != TokenKind.Name || token.Text.Length <= SyntaxResourceLimits.MaxIdentifierCodeUnits)
                && (token.Kind != TokenKind.Number || token.Text.Length <= SyntaxResourceLimits.MaxNumericLiteralCodeUnits)
                && (token.Kind != TokenKind.Number || token.Literal is double number
                    && !double.IsNaN(number) && !double.IsInfinity(number))
                && (token.Kind != TokenKind.String || token.Text.Length <= SyntaxResourceLimits.MaxSourceCodeUnits)
                && (token.Kind != TokenKind.String || token.Literal is string value
                    && value.Length <= SyntaxResourceLimits.MaxStringLiteralCodeUnits
                    && value.Length <= token.Text.Length - 2)
                && (token.Kind != TokenKind.Duration || token.Text.Length <=
                    SyntaxResourceLimits.MaxNumericLiteralCodeUnits + 3)
                && (token.Kind != TokenKind.Duration || token.Literal is TimeSpan duration
                    && duration >= TimeSpan.Zero);

        private static ArgumentException InvalidTokens()
            => new ArgumentException("Invalid token stream", "tokens");

        internal int Position => _position;
        internal int DiagnosticCount => _diagnostics.Count;
        internal void Restore(int position, int diagnosticCount)
        {
            if (position < 0 || position > _tokens.Count - 1
                || diagnosticCount < 0 || diagnosticCount > _diagnostics.Count)
                throw new ArgumentOutOfRangeException();
            _position = position;
            if (_diagnostics.Count > diagnosticCount)
                _diagnostics.RemoveRange(diagnosticCount, _diagnostics.Count - diagnosticCount);
        }

        internal Token Current => _tokens[Math.Min(_position, _tokens.Count - 1)];
        internal Token Previous => _tokens[Math.Max(0, _position - 1)];
        internal Token Peek(int distance) => _tokens[Math.Min(_position + distance, _tokens.Count - 1)];
        internal bool AtEnd => Current.Kind == TokenKind.Eof;
        internal Token Take()
        {
            var token = Current;
            if (!AtEnd) _position++;
            return token;
        }
        internal bool Is(TokenKind kind, string? text = null) => Current.Kind == kind && (text == null || Current.Text == text);
        internal bool Accept(TokenKind kind, string? text = null)
        {
            if (!Is(kind, text)) return false;
            Take();
            return true;
        }
        internal Token Expect(TokenKind kind, string? text, string message)
        {
            if (Is(kind, text)) return Take();
            _diagnostics.Add(new Diagnostic("MM2-E-PARSE", message, Current.Span));
            throw new ParseFailedException();
        }
        internal void SkipNewLines() { while (Accept(TokenKind.NewLine)) { } }
        internal void EndStatement()
        {
            if (Accept(TokenKind.NewLine) || Is(TokenKind.RBrace) || AtEnd) return;
            _diagnostics.Add(new Diagnostic("MM2-E-PARSE", "Expected end of line", Current.Span));
            throw new ParseFailedException();
        }
        internal void Fail(string code, string message, SourceSpan span)
        {
            _diagnostics.Add(new Diagnostic(code, message, span));
            throw new ParseFailedException();
        }
        internal void Recover(bool topLevel = false)
        {
            // Do not leak statements from a malformed nested construct into its owner.
            // A closing brace at depth zero belongs to the enclosing parser frame.
            int nestedBraces = 0;
            while (!AtEnd)
            {
                if (Is(TokenKind.LBrace)) { nestedBraces++; Take(); continue; }
                if (Is(TokenKind.RBrace))
                {
                    if (nestedBraces == 0)
                    {
                        if (topLevel) Take();
                        return;
                    }
                    nestedBraces--;
                    Take();
                    if (nestedBraces == 0) { Accept(TokenKind.NewLine); return; }
                    continue;
                }
                if (nestedBraces == 0 && Accept(TokenKind.NewLine)) return;
                Take();
            }
        }
    }
    internal sealed class ParseFailedException : Exception { }
}
