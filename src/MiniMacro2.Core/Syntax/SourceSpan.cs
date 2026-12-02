namespace MiniMacro2.Core.Syntax
{
    public sealed class SourceSpan
    {
        public SourceSpan(string file, int line, int column, int offset, int length)
        {
            File = file;
            Line = line;
            Column = column;
            Offset = offset;
            Length = length;
        }

        public string File { get; }
        public int Line { get; }
        public int Column { get; }
        public int Offset { get; }
        public int Length { get; }
        /// <summary>Combine two parser spans without changing UTF-16 offset semantics.</summary>
        internal static SourceSpan Cover(SourceSpan first, SourceSpan last)
        {
            if (first.File != last.File || last.Offset + last.Length < first.Offset)
                throw new System.ArgumentException("Cannot combine unrelated source spans");
            return new SourceSpan(first.File, first.Line, first.Column, first.Offset,
                last.Offset + last.Length - first.Offset);
        }
        public override string ToString() => $"{File}:{Line}:{Column}";
    }
}
