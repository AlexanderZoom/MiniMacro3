using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Syntax
{
    public abstract class Statement
    {
        protected Statement(SourceSpan span) { Span = span; Extent = span; }
        /// <summary>Diagnostic anchor, normally the leading keyword or action name.</summary>
        public SourceSpan Span { get; }
        /// <summary>Full UTF-16 source range of the parsed statement, including nested blocks.</summary>
        public SourceSpan Extent { get; private set; }
        internal void SetExtent(SourceSpan first, SourceSpan last) => Extent = SourceSpan.Cover(first, last);
    }

    public sealed class BlockStatement : Statement
    {
        public BlockStatement(SourceSpan span, IReadOnlyList<Statement> statements) : base(span) { Statements = SyntaxList.Freeze(statements); }
        public IReadOnlyList<Statement> Statements { get; }
    }

    public sealed class VariableStatement : Statement
    {
        public VariableStatement(SourceSpan span, string name, Expression value, bool declare)
            : this(span, name, value, declare, false, "=")
        {
        }

        public VariableStatement(SourceSpan span, string name, Expression value,
            bool declare, bool readOnly)
            : this(span, name, value, declare, readOnly, "=")
        {
        }

        public VariableStatement(SourceSpan span, string name, Expression value,
            bool declare, bool readOnly, string assignmentOperator) : base(span)
        {
            if (readOnly && !declare)
                throw new ArgumentException("Only declarations can be read-only", nameof(readOnly));
            if (assignmentOperator != "=" && assignmentOperator != "+="
                && assignmentOperator != "-=" && assignmentOperator != "*="
                && assignmentOperator != "/=" && assignmentOperator != "%=")
                throw new ArgumentException("Unsupported assignment operator", nameof(assignmentOperator));
            if (declare && assignmentOperator != "=")
                throw new ArgumentException("Declarations require '='", nameof(assignmentOperator));
            Name = name;
            Value = value;
            Declare = declare;
            ReadOnly = readOnly;
            AssignmentOperator = assignmentOperator;
        }
        public string Name { get; }
        public Expression Value { get; }
        public bool Declare { get; }
        public bool ReadOnly { get; }
        public string AssignmentOperator { get; }
    }

    public sealed class IndexedAssignmentStatement : Statement
    {
        public IndexedAssignmentStatement(SourceSpan span, string name,
            IReadOnlyList<Expression> indices, Expression value) : base(span)
        {
            Name = name;
            Indices = SyntaxList.Freeze(indices);
            Value = value;
        }
        public string Name { get; }
        public IReadOnlyList<Expression> Indices { get; }
        public Expression Value { get; }
    }

    public sealed class ActionStatement : Statement
    {
        public ActionStatement(SourceSpan span, string name, IReadOnlyList<Expression> arguments) : base(span)
        {
            Name = name; Arguments = SyntaxList.Freeze(arguments);
        }
        public string Name { get; }
        public IReadOnlyList<Expression> Arguments { get; }
    }

    public sealed class RunStatement : Statement
    {
        public RunStatement(SourceSpan span, CallExpression call) : base(span) { Call = call; }
        public CallExpression Call { get; }
    }

    public sealed class ReturnStatement : Statement
    {
        public ReturnStatement(SourceSpan span, Expression? value) : base(span) { Value = value; }
        public Expression? Value { get; }
    }

    public sealed class TryStatement : Statement
    {
        public TryStatement(SourceSpan span, BlockStatement tryBlock,
            BlockStatement? catchBlock, BlockStatement? finallyBlock)
            : this(span, tryBlock, catchBlock, finallyBlock, null, null)
        {
        }

        public TryStatement(SourceSpan span, BlockStatement tryBlock,
            BlockStatement? catchBlock, BlockStatement? finallyBlock,
            string? catchCodeName, string? catchMessageName) : base(span)
        {
            if ((catchCodeName == null) != (catchMessageName == null))
                throw new ArgumentException("Catch bindings require both code and message names");
            if (catchCodeName != null && catchBlock == null)
                throw new ArgumentException("Catch bindings require a catch block");
            TryBlock = tryBlock;
            CatchBlock = catchBlock;
            FinallyBlock = finallyBlock;
            CatchCodeName = catchCodeName;
            CatchMessageName = catchMessageName;
        }
        public BlockStatement TryBlock { get; }
        public BlockStatement? CatchBlock { get; }
        public BlockStatement? FinallyBlock { get; }
        public string? CatchCodeName { get; }
        public string? CatchMessageName { get; }
    }

    public sealed class ExitStatement : Statement
    {
        public ExitStatement(SourceSpan span, IReadOnlyList<Expression> arguments) : base(span)
        {
            Arguments = SyntaxList.Freeze(arguments);
        }
        public IReadOnlyList<Expression> Arguments { get; }
    }

    public sealed class SwitchCaseClause
    {
        public SwitchCaseClause(SourceSpan span, Expression value, BlockStatement body)
        {
            Span = span ?? throw new ArgumentNullException(nameof(span));
            Value = value ?? throw new ArgumentNullException(nameof(value));
            Body = body ?? throw new ArgumentNullException(nameof(body));
        }
        public SourceSpan Span { get; }
        public Expression Value { get; }
        public BlockStatement Body { get; }
    }

    public sealed class SwitchStatement : Statement
    {
        public SwitchStatement(SourceSpan span, Expression selector,
            IReadOnlyList<SwitchCaseClause> cases, BlockStatement? defaultBlock) : base(span)
        {
            Selector = selector ?? throw new ArgumentNullException(nameof(selector));
            Cases = SyntaxList.Freeze(cases);
            DefaultBlock = defaultBlock;
        }
        public Expression Selector { get; }
        public IReadOnlyList<SwitchCaseClause> Cases { get; }
        public BlockStatement? DefaultBlock { get; }
    }

    public sealed class IfStatement : Statement
    {
        public IfStatement(SourceSpan span, Expression condition, BlockStatement thenBlock, Statement? elseBranch) : base(span)
        {
            Condition = condition; ThenBlock = thenBlock; ElseBranch = elseBranch;
        }
        public Expression Condition { get; }
        public BlockStatement ThenBlock { get; }
        public Statement? ElseBranch { get; }
    }

    public sealed class LoopStatement : Statement
    {
        public LoopStatement(SourceSpan span, string kind, string? variable, Expression first,
            Expression? second, BlockStatement body) : base(span)
        {
            Kind = kind; Variable = variable; First = first; Second = second; Body = body;
        }
        public string Kind { get; }
        public string? Variable { get; }
        public Expression First { get; }
        public Expression? Second { get; }
        public BlockStatement Body { get; }
    }

    public sealed class JumpStatement : Statement
    {
        public JumpStatement(SourceSpan span, string kind) : base(span) { Kind = kind; }
        public string Kind { get; }
    }
}
