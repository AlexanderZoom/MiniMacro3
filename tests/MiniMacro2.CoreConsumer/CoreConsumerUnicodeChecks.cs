using System.Text;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class CoreConsumerUnicodeChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiler = new MacroCompiler();
        const string prefix = "log 'before'\r\nlog '😀'\nlog '";
        var invalid = compiler.Compile(prefix + "\uDC00'\n", registry, "consumer.mm2");
        Require(!invalid.Success && invalid.Program == null, "Core-only invalid UTF-16 rejection");
        var diagnostic = invalid.Diagnostics.Single();
        Require(diagnostic.Code == "MM2-E-SOURCE-ENCODING"
            && diagnostic.Span.Line == 3 && diagnostic.Span.Column == 6
            && diagnostic.Span.Offset == prefix.Length && diagnostic.Span.Length == 1,
            "Core-only precise source location");

        const string validSource = "log '😀'\r\nlog 'ready'\n";
        var direct = compiler.Compile(validSource, registry);
        var encoded = compiler.CompileUtf8(new UTF8Encoding(false, true).GetBytes(validSource), registry);
        Require(direct.Success && encoded.Success, "Core-only Unicode parity compile");
        var first = new List<string>();
        var second = new List<string>();
        var runtime = new MacroRuntime();
        var resultA = await runtime.RunAsync(direct.Program!, registry, new UnicodeConsumerHost(first));
        var resultB = await runtime.RunAsync(encoded.Program!, registry, new UnicodeConsumerHost(second));
        Require(resultA.Status == MacroRunStatus.Completed && resultB.Status == MacroRunStatus.Completed
            && first.SequenceEqual(second) && first.SequenceEqual(new[] { "😀", "ready" }),
            "Core-only Unicode parity trace");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class UnicodeConsumerHost : IExecutionHost
    {
        private readonly List<string> _logs;
        internal UnicodeConsumerHost(List<string> logs) { _logs = logs; }
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _logs.Add(message);
            return Task.CompletedTask;
        }
    }
}
