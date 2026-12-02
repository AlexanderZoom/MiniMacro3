using System.Collections;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>Public parser and AST collection boundaries must not enumerate untrusted inputs.</summary>
internal static class ParserInputSnapshotTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Public parser snapshots tokens without consulting a hostile enumerator", () =>
        {
            var canonical = new Lexer("log 'safe'\n").Tokenize().ToArray();
            var source = new HostileList<Token>(canonical);
            var parser = new ScriptParser(source);
            source.Set(0, canonical[canonical.Length - 1]);
            var result = parser.Parse();
            Require(result.Success && result.Document.Script.Statements.Count == 1 &&
                source.EnumerationCount == 0, "tokens frozen by index and not enumerated");
            return Task.CompletedTask;
        });
        await check("Token snapshot preserves the indexed version when enumerator lies", () =>
        {
            var source = new HostileList<Token>(new Lexer("log 'safe'\n").Tokenize().ToArray(),
                adversarialEnumeration: true);
            Require(new ScriptParser(source).Parse().Success && source.EnumerationCount == 0,
                "parser ignores adversarial enumeration");
            return Task.CompletedTask;
        });
        await check("Parser rejects inflated token counts without visiting an index", () =>
        {
            var source = new HostileList<Token>(Array.Empty<Token>(), reportedCount: int.MaxValue);
            Reject(() => new ScriptParser(source));
            Require(source.ReadCount == 0 && source.EnumerationCount == 0,
                "large token count rejected before allocations or enumerations");
            return Task.CompletedTask;
        });
        await check("Parser rejects negative token count without indexing", () =>
        {
            var source = new HostileList<Token>(Array.Empty<Token>(), reportedCount: -1);
            Reject(() => new ScriptParser(source));
            Require(source.ReadCount == 0, "negative count rejected");
            return Task.CompletedTask;
        });
        await check("Parser redacts a failing external token indexer", () =>
        {
            var source = new HostileList<Token>(new Lexer("log 'safe'\n").Tokenize().ToArray(), throwIndex: 1);
            Reject(() => new ScriptParser(source));
            Require(source.ReadCount == 2, "failed indexer rejected at expected boundary");
            return Task.CompletedTask;
        });
        await check("Parser rejects early EOF based on snapshot not enumerator", () =>
        {
            var tokens = new Lexer("log 'safe'\n").Tokenize().ToArray();
            tokens[1] = tokens[tokens.Length - 1];
            Reject(() => new ScriptParser(new HostileList<Token>(tokens)));
            return Task.CompletedTask;
        });
        await check("Parser rejects malformed public token metadata", () =>
        {
            var end = new Token(TokenKind.Eof, "", null, At(2));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Name, "log", null, null!), end }));
            Reject(() => new ScriptParser(new[] { new Token((TokenKind)500, "x", null, At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Name, "x", null,
                new SourceSpan("bad", -1, 1, 0, 1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Name, new string('a', 4097),
                null, At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Number, "1", "not-a-double", At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Number, "1", double.NaN, At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.String, "'s'", null, At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Duration, "1ms", 1.0, At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.String, "'x'",
                "forged-longer-value", At(1)), end }));
            Reject(() => new ScriptParser(new[] { new Token(TokenKind.Duration, "1ms",
                TimeSpan.FromSeconds(-1), At(1)), end }));
            return Task.CompletedTask;
        });
        await check("Parser enforces aggregate textual token budget independent of token count", () =>
        {
            var longName = new string('z', 1024);
            var tokens = new Token[4100];
            for (int i = 0; i < tokens.Length - 1; i++)
                tokens[i] = new Token(TokenKind.Name, longName, null, At(1));
            tokens[tokens.Length - 1] = new Token(TokenKind.Eof, "", null, At(1));
            Reject(() => new ScriptParser(tokens));
            return Task.CompletedTask;
        });
        await check("Parser rejects overflowed token source spans", () =>
        {
            Reject(() => new ScriptParser(new[] {
                new Token(TokenKind.Name, "x", null,
                    new SourceSpan("overflow", 1, 1, int.MaxValue, 1)),
                new Token(TokenKind.Eof, "", null, At(2)) }));
            return Task.CompletedTask;
        });
        await check("Public AST freezes arguments without running their enumerator", () =>
        {
            var original = new LiteralExpression(At(1), "safe");
            var input = new HostileList<Expression>(new Expression[] { original });
            var action = new ActionStatement(At(1), "log", input);
            input.Set(0, new LiteralExpression(At(1), "bad"));
            Require(ReferenceEquals(action.Arguments[0], original) && input.EnumerationCount == 0,
                "public AST argument snapshot is bounded and immutable");
            Require(action.Arguments is IList<Expression> frozen && frozen.IsReadOnly,
                "AST snapshot cannot be mutated");
            return Task.CompletedTask;
        });
        await check("Public AST rejects oversized arguments without allocation", () =>
        {
            var input = new HostileList<Expression>(Array.Empty<Expression>(), reportedCount: int.MaxValue);
            Reject(() => new ActionStatement(At(1), "log", input));
            Require(input.ReadCount == 0, "AST enforces syntactic resource budget");
            return Task.CompletedTask;
        });
        await check("Public AST rejects null elements before exposing them", () =>
        {
            Reject(() => new ActionStatement(At(1), "log",
                new Expression[] { null! }));
            return Task.CompletedTask;
        });
        await check("Public AST redacts failing external argument indexer", () =>
        {
            var input = new HostileList<Expression>(new Expression[] {
                new LiteralExpression(At(1), "a"), new LiteralExpression(At(1), "b")
            }, throwIndex: 1);
            Reject(() => new ActionStatement(At(1), "log", input));
            return Task.CompletedTask;
        });
        await check("Bounded parser input compiles and executes without changed host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log 'safe'\n", registry);
            Require(compiled.Success, "compiler remains compatible with token snapshot");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:safe" }),
                "host executes exactly the canonical action");
        });
    }

    private static SourceSpan At(int line) => new SourceSpan("external.mm2", line, 1, 0, 1);

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException ex)
        {
            Require(!ex.ToString().Contains("EXTERNAL_SECRET", StringComparison.Ordinal),
                "external exception details must not leak");
            return;
        }
        throw new InvalidOperationException("Malformed external syntax collection was accepted");
    }
    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private sealed class HostileList<T> : IReadOnlyList<T>
    {
        private readonly T[] _items;
        private readonly int? _count;
        private readonly int _throwIndex;
        private readonly bool _adversarialEnumeration;
        internal int ReadCount { get; private set; }
        internal int EnumerationCount { get; private set; }
        internal HostileList(T[] items, int? reportedCount = null, int throwIndex = -1,
            bool adversarialEnumeration = false)
        {
            _items = items;
            _count = reportedCount;
            _throwIndex = throwIndex;
            _adversarialEnumeration = adversarialEnumeration;
        }
        internal void Set(int index, T item) => _items[index] = item;
        public int Count => _count ?? _items.Length;
        public T this[int index]
        {
            get
            {
                ReadCount++;
                if (index == _throwIndex) throw new InvalidOperationException("EXTERNAL_SECRET");
                return _items[index];
            }
        }
        public IEnumerator<T> GetEnumerator()
        {
            EnumerationCount++;
            if (_adversarialEnumeration) yield break;
            throw new InvalidOperationException("EXTERNAL_SECRET");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
