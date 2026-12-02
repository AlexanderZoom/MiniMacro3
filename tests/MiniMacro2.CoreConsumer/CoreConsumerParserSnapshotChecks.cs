using System.Collections;
using MiniMacro2.Core.Syntax;

/// <summary>Independent Core-only consumer of defensive public parsing APIs.</summary>
internal static class CoreConsumerParserSnapshotChecks
{
    internal static void Run()
    {
        var tokens = new Lexer("log 'consumer'\n").Tokenize().ToArray();
        var source = new IndexedTokens(tokens);
        var parser = new ScriptParser(source);
        tokens[0] = tokens[^1];
        var parsed = parser.Parse();
        Require(parsed.Success && parsed.Document.Script.Statements.Count == 1,
            "Core-only parser freezes tokens by index before caller mutation");
        Require(source.EnumeratorAccesses == 0, "Core-only parser never enumerates external token list");
        try
        {
            _ = new ScriptParser(new InflatedTokens());
            throw new InvalidOperationException("Core-only parser accepted adversarial token count");
        }
        catch (ArgumentException) { }
        var arguments = new IndexedArguments(new Expression[] { new LiteralExpression(
            new SourceSpan("consumer", 1, 1, 0, 1), "safe") });
        var action = new ActionStatement(new SourceSpan("consumer", 1, 1, 0, 1), "log", arguments);
        Require(action.Arguments.Count == 1 && arguments.EnumeratorAccesses == 0,
            "Core-only AST freezes external arguments by index");
    }
    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
    private sealed class IndexedTokens : IReadOnlyList<Token>
    {
        private readonly Token[] _tokens;
        internal int EnumeratorAccesses { get; private set; }
        internal IndexedTokens(Token[] tokens) => _tokens = tokens;
        public int Count => _tokens.Length;
        public Token this[int index] => _tokens[index];
        public IEnumerator<Token> GetEnumerator()
        {
            EnumeratorAccesses++;
            throw new InvalidOperationException("External token enumerator must not run");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private sealed class InflatedTokens : IReadOnlyList<Token>
    {
        public int Count => int.MaxValue;
        public Token this[int index] => throw new InvalidOperationException("Index access not allowed");
        public IEnumerator<Token> GetEnumerator() => throw new InvalidOperationException("Enumeration not allowed");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private sealed class IndexedArguments : IReadOnlyList<Expression>
    {
        private readonly Expression[] _values;
        internal int EnumeratorAccesses { get; private set; }
        internal IndexedArguments(Expression[] values) => _values = values;
        public int Count => _values.Length;
        public Expression this[int index] => _values[index];
        public IEnumerator<Expression> GetEnumerator()
        {
            EnumeratorAccesses++;
            throw new InvalidOperationException("External argument enumerator must not run");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
