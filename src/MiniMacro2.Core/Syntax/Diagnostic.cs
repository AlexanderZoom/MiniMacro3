namespace MiniMacro2.Core.Syntax
{
    public sealed class Diagnostic
    {
        public Diagnostic(string code, string message, SourceSpan span)
        {
            Code = code;
            Message = message;
            Span = span;
        }

        public string Code { get; }
        public string Message { get; }
        public SourceSpan Span { get; }
        public override string ToString() => $"{Code} {Span}: {Message}";
    }
}
