using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    public abstract class Expression
    {
        protected Expression(SourceSpan span) { Span = span; Extent = span; }
        /// <summary>Precise diagnostic anchor (operator or identifier).</summary>
        public SourceSpan Span { get; }
        /// <summary>Entire parsed expression including grouping parentheses.</summary>
        public SourceSpan Extent { get; private set; }
        internal void SetExtent(SourceSpan first, SourceSpan last) => Extent = SourceSpan.Cover(first, last);
    }

    public sealed class LiteralExpression : Expression
    {
        public LiteralExpression(SourceSpan span, object value) : base(span) { Value = value; }
        public object Value { get; }
    }

    public sealed class ArrayExpression : Expression
    {
        public ArrayExpression(SourceSpan span, IReadOnlyList<Expression> elements) : base(span)
        {
            Elements = SyntaxList.Freeze(elements);
        }
        public IReadOnlyList<Expression> Elements { get; }
    }

    public sealed class DictionaryEntrySyntax
    {
        public DictionaryEntrySyntax(string key, Expression value, SourceSpan span)
        {
            Key = key;
            Value = value;
            Span = span;
        }
        public string Key { get; }
        public Expression Value { get; }
        public SourceSpan Span { get; }
    }

    public sealed class DictionaryExpression : Expression
    {
        public DictionaryExpression(SourceSpan span, IReadOnlyList<DictionaryEntrySyntax> entries) : base(span)
        {
            Entries = SyntaxList.Freeze(entries);
        }
        public IReadOnlyList<DictionaryEntrySyntax> Entries { get; }
    }

    public sealed class IndexExpression : Expression
    {
        public IndexExpression(SourceSpan span, Expression target, Expression index) : base(span)
        {
            Target = target;
            Index = index;
        }
        public Expression Target { get; }
        public Expression Index { get; }
    }

    public sealed class NameExpression : Expression
    {
        public NameExpression(SourceSpan span, string name) : base(span) { Name = name; }
        public string Name { get; }
    }

    public sealed class UnaryExpression : Expression
    {
        public UnaryExpression(SourceSpan span, string op, Expression operand) : base(span)
        {
            Operator = op;
            Operand = operand;
        }
        public string Operator { get; }
        public Expression Operand { get; }
    }

    public sealed class BinaryExpression : Expression
    {
        public BinaryExpression(SourceSpan span, Expression left, string op, Expression right) : base(span)
        {
            Left = left;
            Operator = op;
            Right = right;
        }
        public Expression Left { get; }
        public string Operator { get; }
        public Expression Right { get; }
    }

    public sealed class CallExpression : Expression
    {
        public CallExpression(SourceSpan span, string name, IReadOnlyList<Expression> arguments) : base(span)
        {
            Name = name;
            Arguments = SyntaxList.Freeze(arguments);
        }
        public string Name { get; }
        public IReadOnlyList<Expression> Arguments { get; }
    }
}
