namespace MiniMacro2.Core.Syntax
{
    public enum TokenKind
    {
        Name, Number, Duration, String, NewLine, LParen, RParen, LBrace, RBrace,
        LBracket, RBracket, Comma, Colon, Operator, Range, Eof
    }

    public sealed class Token
    {
        public Token(TokenKind kind, string text, object? literal, SourceSpan span)
        {
            Kind = kind;
            Text = text;
            Literal = literal;
            Span = span;
        }

        public TokenKind Kind { get; }
        public string Text { get; }
        public object? Literal { get; }
        public SourceSpan Span { get; }
        public override string ToString() => $"{Kind} '{Text}' at {Span}";
    }
}
