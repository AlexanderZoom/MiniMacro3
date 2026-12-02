using System;
using System.Collections.Generic;
using System.Globalization;

namespace MiniMacro2.Core.Syntax
{
    public sealed class Lexer
    {
        private readonly string _source;
        private readonly string _file;
        private readonly List<Diagnostic> _errors = new List<Diagnostic>();
        private readonly List<Token> _tokens = new List<Token>();
        private int _offset;
        private int _line = 1;
        private int _column = 1;
        private readonly Stack<SourceSpan> _openParentheses = new Stack<SourceSpan>();
        private readonly Stack<SourceSpan> _openBrackets = new Stack<SourceSpan>();
        private bool _tokenized;
        private bool _stop;
        private IReadOnlyList<Token>? _frozenTokens;
        private static readonly HashSet<string> LanguageKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "macro", "proc", "local", "run", "return", "if", "else", "while", "repeat",
            "for", "in", "break", "continue",
            "true", "false", "and", "or", "not", "wait", "waituntil"
        };

        public Lexer(string source, string file = "<memory>")
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _file = file;
        }

        public IReadOnlyList<Diagnostic> Diagnostics => _errors.AsReadOnly();

        public IReadOnlyList<Token> Tokenize()
        {
            if (_tokenized) return _frozenTokens!;
            _tokenized = true;
            if (_source.Length > SyntaxResourceLimits.MaxSourceCodeUnits)
            {
                ErrorAtSpan("MM2-E-SOURCE-BUDGET", "Source exceeds lexer size limit",
                    new SourceSpan(_file, 1, 1, 0, 0));
                _stop = true;
            }
            while (!AtEnd && !_stop)
            {
                int start = _offset, line = _line, column = _column;
                char c = Current;
                if (c == '\uFEFF' && _offset == 0) { Advance(); continue; }
                if (c == ' ' || c == '\t' || c == '\f') { Advance(); continue; }
                if (c == '\r' || c == '\n')
                {
                    Advance();
                    if (_openParentheses.Count == 0 && _openBrackets.Count == 0)
                        Emit(TokenKind.NewLine, "\n", null, start, line, column);
                    continue;
                }
                if (c == '#' || (c == '/' && Peek() == '/'))
                {
                    while (!AtEnd && Current != '\r' && Current != '\n') Advance();
                    continue;
                }
                if (IsLetter(c) || c == '_') { ScanName(start, line, column); continue; }
                if (IsAsciiDigit(c)) { ScanNumber(start, line, column); continue; }
                if (c == '\'' || c == '"') { ScanString(start, line, column); continue; }
                switch (c)
                {
                    case '(':
                        _openParentheses.Push(new SourceSpan(_file, line, column, start, 1));
                        Advance(); Emit(TokenKind.LParen, "(", null, start, line, column);
                        break;
                    case ')':
                        if (_openParentheses.Count == 0)
                            Error("MM2-E-LEX-PAREN", "Unexpected ')'", start, line, column);
                        else _openParentheses.Pop();
                        Advance(); Emit(TokenKind.RParen, ")", null, start, line, column);
                        break;
                    case '{': Advance(); Emit(TokenKind.LBrace, "{", null, start, line, column); break;
                    case '}': Advance(); Emit(TokenKind.RBrace, "}", null, start, line, column); break;
                    case '[':
                        _openBrackets.Push(new SourceSpan(_file, line, column, start, 1));
                        Advance(); Emit(TokenKind.LBracket, "[", null, start, line, column);
                        break;
                    case ']':
                        if (_openBrackets.Count == 0)
                            Error("MM2-E-LEX-BRACKET", "Unexpected ']'", start, line, column);
                        else _openBrackets.Pop();
                        Advance(); Emit(TokenKind.RBracket, "]", null, start, line, column);
                        break;
                    case ',': Advance(); Emit(TokenKind.Comma, ",", null, start, line, column); break;
                    case ':': Advance(); Emit(TokenKind.Colon, ":", null, start, line, column); break;
                    case '.':
                        if (Peek() == '.') { Advance(); Advance(); Emit(TokenKind.Range, "..", null, start, line, column); }
                        else { Error("MM2-E-LEX", "Unexpected '.'", start, line, column); Advance(); }
                        break;
                    case '+':
                    case '-':
                    case '*':
                    case '/':
                    case '%':
                    case '=':
                    case '!':
                    case '<':
                    case '>':
                        Advance();
                        if ((c == '=' || c == '!' || c == '<' || c == '>'
                            || c == '+' || c == '-' || c == '*' || c == '/' || c == '%')
                            && Current == '=') Advance();
                        string op = _source.Substring(start, _offset - start);
                        if (op == "!") Error("MM2-E-LEX", "Use 'not' instead of '!'", start, line, column);
                        else Emit(TokenKind.Operator, op, null, start, line, column);
                        break;
                    default:
                        Error("MM2-E-LEX", "Unexpected character U+" +
                            ((int)c).ToString("X4", CultureInfo.InvariantCulture), start, line, column);
                        Advance();
                        break;
                }
            }
            if (!_stop && _openParentheses.Count != 0)
            {
                var opening = _openParentheses.Peek();
                ErrorAtSpan("MM2-E-LEX-PAREN", "Unclosed '(' at opening delimiter", opening);
            }
            if (!_stop && _openBrackets.Count != 0)
            {
                var opening = _openBrackets.Peek();
                ErrorAtSpan("MM2-E-LEX-BRACKET", "Unclosed '[' at opening delimiter", opening);
            }
            _tokens.Add(new Token(TokenKind.Eof, "", null, new SourceSpan(_file, _line, _column, _offset, 0)));
            _frozenTokens = _tokens.AsReadOnly();
            return _frozenTokens;
        }

        private void ScanName(int start, int line, int column)
        {
            while (!AtEnd && (IsLetter(Current) || IsAsciiDigit(Current) || Current == '_')) Advance();
            if (_offset - start > SyntaxResourceLimits.MaxIdentifierCodeUnits)
            {
                Error("MM2-E-IDENTIFIER-BUDGET", "Identifier exceeds compiler length limit",
                    start, line, column);
                return;
            }
            string name = _source.Substring(start, _offset - start);
            if (!LanguageKeywords.Contains(name) && LanguageKeywords.Contains(name.ToLowerInvariant()))
                Error("MM2-E-KEYWORD-CASE", "Language keyword must be lowercase: "
                    + name.ToLowerInvariant(), start, line, column);
            Emit(TokenKind.Name, name, null, start, line, column);
        }

        private void ScanNumber(int start, int line, int column)
        {
            while (IsAsciiDigit(Current)) Advance();
            if (Current == '.' && Peek() != '.' && IsAsciiDigit(Peek()))
            {
                Advance();
                while (IsAsciiDigit(Current)) Advance();
            }
            if (_offset - start > SyntaxResourceLimits.MaxNumericLiteralCodeUnits)
            {
                // Consume any duration unit as part of the same rejected token,
                // without allocating or parsing its oversized coefficient.
                while (IsLetter(Current)) Advance();
                Error("MM2-E-LITERAL-BUDGET", "Numeric literal exceeds compiler length limit",
                    start, line, column);
                return;
            }
            string numeric = _source.Substring(start, _offset - start);
            if (IsLetter(Current))
            {
                ScanDuration(numeric, start, line, column);
                return;
            }
            if (!double.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                || double.IsInfinity(number) || double.IsNaN(number))
            {
                Error("MM2-E-NUMBER", "Invalid number or overflow", start, line, column);
                return;
            }
            Emit(TokenKind.Number, numeric, number, start, line, column);
        }

        private void ScanDuration(string numeric, int start, int line, int column)
        {
            // Recognized units are at most three ASCII letters. Scan the whole
            // malformed token for recovery, but never allocate or echo an
            // attacker-sized suffix into an error message.
            int unitStart = _offset;
            while (IsLetter(Current)) Advance();
            int unitLength = _offset - unitStart;
            if (unitLength > 3)
            {
                Error("MM2-E-DURATION", "Unknown duration suffix", start, line, column);
                return;
            }
            string unit = _source.Substring(unitStart, unitLength);
            int factor;
            switch (unit)
            {
                case "ms": factor = 1; break;
                case "s": factor = 1000; break;
                case "min": factor = 60000; break;
                default:
                    Error("MM2-E-DURATION", "Unknown duration suffix", start, line, column);
                    return;
            }
            if (!DurationLiteralParser.TryParse(numeric, factor, out var duration))
            {
                Error("MM2-E-DURATION", "Duration overflow", start, line, column);
                return;
            }
            Emit(TokenKind.Duration, _source.Substring(start, _offset - start), duration,
                start, line, column);
        }

        private void ScanString(int start, int line, int column)
        {
            char quote = Current;
            Advance();
            var buffer = new StringLiteralBuffer();
            while (!AtEnd && Current != quote && Current != '\r' && Current != '\n')
            {
                int originOffset = _offset, originColumn = _column;
                if (Current != '\\')
                {
                    if (!AppendStringCodeUnit(buffer, Current, originOffset, line, originColumn, 1, quote)) return;
                    Advance();
                    continue;
                }
                Advance();
                if (AtEnd) break;
                char escaped = Current;
                if (escaped == 'u')
                {
                    Advance();
                    if (_offset + 4 > _source.Length || !int.TryParse(_source.Substring(_offset, 4),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                    {
                        Error("MM2-E-STRING", "Invalid Unicode escape", originOffset, line, originColumn);
                        RecoverString(quote); return;
                    }
                    if (!AppendStringCodeUnit(buffer, (char)code, originOffset, line, originColumn, 6, quote)) return;
                    for (int i = 0; i < 4; i++) Advance();
                    continue;
                }
                char decoded;
                switch (escaped)
                {
                    case 'n': decoded = '\n'; break;
                    case 'r': decoded = '\r'; break;
                    case 't': decoded = '\t'; break;
                    case '\\': decoded = '\\'; break;
                    case '\'': decoded = '\''; break;
                    case '"': decoded = '"'; break;
                    default:
                        Error("MM2-E-STRING", "Invalid string escape", originOffset, line, originColumn);
                        RecoverString(quote); return;
                }
                if (!AppendStringCodeUnit(buffer, decoded, originOffset, line, originColumn, 2, quote)) return;
                Advance();
            }
            if (AtEnd || Current != quote) { Error("MM2-E-STRING", "Unclosed string", start, line, column); return; }
            if (!buffer.TryFinish(out var invalid))
            {
                ErrorAtSpan("MM2-E-STRING", "Invalid Unicode surrogate in string", invalid!);
                Advance(); return;
            }
            Advance();
            Emit(TokenKind.String, _source.Substring(start, _offset - start), buffer.Value, start, line, column);
        }

        private bool AppendStringCodeUnit(StringLiteralBuffer buffer, char value, int offset,
            int line, int column, int length, char quote)
        {
            if (buffer.Length >= SyntaxResourceLimits.MaxStringLiteralCodeUnits)
            {
                Error("MM2-E-LITERAL-BUDGET", "String literal exceeds compiler length limit",
                    offset, line, column);
                RecoverString(quote);
                return false;
            }
            var surrogateOrigin = char.IsSurrogate(value)
                ? new SourceSpan(_file, line, column, offset, length) : null;
            if (buffer.TryAppend(value, surrogateOrigin, out var invalid)) return true;
            ErrorAtSpan("MM2-E-STRING", "Invalid Unicode surrogate in string", invalid!);
            RecoverString(quote);
            return false;
        }

        // Consume the invalid literal as one lexical error, not a sequence of phantom statements.
        private void RecoverString(char quote)
        {
            while (!AtEnd && Current != quote && Current != '\r' && Current != '\n')
            {
                if (Current == '\\' && Peek() == quote) { Advance(); Advance(); continue; }
                Advance();
            }
            if (!AtEnd && Current == quote) Advance();
        }

        private void Emit(TokenKind kind, string text, object? value, int start, int line, int column)
        {
            if (_tokens.Count >= SyntaxResourceLimits.MaxTokens)
            {
                Error("MM2-E-TOKEN-BUDGET", "Token count exceeds the compiler limit", start, line, column);
                _stop = true;
                return;
            }
            _tokens.Add(new Token(kind, text, value, new SourceSpan(_file, line, column, start, _offset - start)));
        }
        private void Error(string code, string message, int start, int line, int column)
            => ErrorAtSpan(code, message,
                new SourceSpan(_file, line, column, start, Math.Max(1, _offset - start)));

        private void ErrorAtSpan(string code, string message, SourceSpan span)
        {
            if (_errors.Count < SyntaxResourceLimits.MaxDiagnostics)
                _errors.Add(new Diagnostic(code, message, span));
            else if (_errors.Count == SyntaxResourceLimits.MaxDiagnostics)
            {
                _errors.Add(new Diagnostic("MM2-E-DIAGNOSTIC-BUDGET", "Too many lexical diagnostics", span));
                _stop = true;
            }
        }
        private bool AtEnd => _offset >= _source.Length;
        private char Current => AtEnd ? '\0' : _source[_offset];
        private char Peek() => _offset + 1 >= _source.Length ? '\0' : _source[_offset + 1];
        private static bool IsLetter(char c) => c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z';
        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';
        private void Advance()
        {
            char consumed = _source[_offset++];
            if (consumed == '\r' && Current == '\n') _offset++;
            if (consumed == '\r' || consumed == '\n') { _line++; _column = 1; }
            else _column++;
        }
    }
}
