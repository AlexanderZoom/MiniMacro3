using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    public sealed class Parameter
    {
        public Parameter(string name, Expression? defaultValue, SourceSpan span)
        {
            Name = name; DefaultValue = defaultValue; Span = span;
        }
        public string Name { get; }
        public Expression? DefaultValue { get; }
        public SourceSpan Span { get; }
        /// <summary>Parameter name and optional default expression as a UTF-16 source range.</summary>
        public SourceSpan Extent => DefaultValue == null ? Span : SourceSpan.Cover(Span, DefaultValue.Extent);
    }

    public sealed class NamedBlock
    {
        public NamedBlock(bool isMacro, string name, IReadOnlyList<Parameter> parameters, BlockStatement body, SourceSpan span)
        {
            IsMacro = isMacro; Name = name; Parameters = SyntaxList.Freeze(parameters); Body = body; Span = span;
        }
        public bool IsMacro { get; }
        public string Name { get; }
        public IReadOnlyList<Parameter> Parameters { get; }
        public BlockStatement Body { get; }
        public SourceSpan Span { get; }
        /// <summary>Full declaration source range, from keyword through closing brace.</summary>
        public SourceSpan Extent => SourceSpan.Cover(Span, Body.Extent);
    }

    public sealed class ScriptDocument
    {
        public ScriptDocument(BlockStatement script, IReadOnlyList<NamedBlock> declarations)
        {
            Script = script; Declarations = SyntaxList.Freeze(declarations);
        }
        public BlockStatement Script { get; }
        public IReadOnlyList<NamedBlock> Declarations { get; }
    }
}
