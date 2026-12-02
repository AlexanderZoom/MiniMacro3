using System.Text;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class Utf8CompilerTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Byte API executes valid UTF-8 Russian text", async () =>
        {
            var registry = new CommandRegistry();
            byte[] source = new UTF8Encoding(false, true).GetBytes("log 'Привет'\r\nlog 'мир'\n");
            var compiled = new MacroCompiler().CompileUtf8(source, registry, "sample.mm2");
            Assert(compiled.Success, "valid UTF-8");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "completed");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:Привет", "LOG:мир" }), "multibyte trace");
        });
        await check("Byte API supports optional UTF-8 BOM", async () =>
        {
            var registry = new CommandRegistry();
            var source = new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes("log \"ok\"\n")).ToArray();
            var compiled = new MacroCompiler().CompileUtf8(source, registry);
            Assert(compiled.Success, "BOM accepted");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:ok" }), "BOM run");
        });
        await check("Invalid UTF-8 continuation and truncated sequence yield stable diagnostic", () =>
        {
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            var invalid = compiler.CompileUtf8(new byte[] { 0x6c, 0x6f, 0x67, 0x20, 0xc3, 0x28 }, registry, "bad.mm2");
            var truncated = compiler.CompileUtf8(new byte[] { 0xe2, 0x82 }, registry, "truncated.mm2");
            AssertEncoding(invalid, "bad.mm2");
            AssertEncoding(truncated, "truncated.mm2");
            return Task.CompletedTask;
        });
        await check("Overlong UTF-8 and surrogate byte sequences are rejected", () =>
        {
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            AssertEncoding(compiler.CompileUtf8(new byte[] { 0xc0, 0xaf }, registry), "<memory>");
            AssertEncoding(compiler.CompileUtf8(new byte[] { 0xed, 0xa0, 0x80 }, registry), "<memory>");
            return Task.CompletedTask;
        });
        await check("Source byte budget fails before decoding", () =>
        {
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            byte[] oversized = new byte[4 * 1024 * 1024 + 1];
            oversized[0] = 0xff;
            var result = compiler.CompileUtf8(oversized, registry, "oversized.mm2");
            Assert(!result.Success && result.Program == null, "no compiled program");
            Assert(result.Diagnostics.Count == 1 && result.Diagnostics[0].Code == "MM2-E-SOURCE-BUDGET", "size first");
            Assert(result.Diagnostics[0].Span.File == "oversized.mm2", "file metadata");
            return Task.CompletedTask;
        });
        await check("Invalid UTF-8 after CRLF and supplementary Unicode points at correct line", () =>
        {
            const string prefix = "log '😀'\r\nlog 'ok'\n";
            var source = Encoding.UTF8.GetBytes(prefix).Concat(new byte[] { 0xff }).ToArray();
            var result = new MacroCompiler().CompileUtf8(source, new CommandRegistry(), "unicode.mm2");
            AssertEncoding(result, "unicode.mm2");
            var span = result.Diagnostics.Single().Span;
            Assert(span.Line == 3 && span.Column == 1 && span.Offset == prefix.Length,
                "UTF-16 offset and CRLF location, not byte count");
            return Task.CompletedTask;
        });
        await check("Invalid UTF-8 location accounts for BOM and mixed newlines", () =>
        {
            const string prefix = "\uFEFFlog 'a'\rlog 'b'\nlog 'c'\r\nlog ";
            var source = Encoding.UTF8.GetBytes(prefix).Concat(new byte[] { 0xe2, 0x82 }).ToArray();
            var result = new MacroCompiler().CompileUtf8(source, new CommandRegistry(), "mixed.mm2");
            AssertEncoding(result, "mixed.mm2");
            var span = result.Diagnostics.Single().Span;
            Assert(span.Line == 4 && span.Column == 5 && span.Offset == prefix.Length,
                "truncated sequence mapped after BOM, CR, LF and CRLF");
            return Task.CompletedTask;
        });
        await check("Invalid UTF-8 in second line never emits a valid program", () =>
        {
            var source = Encoding.UTF8.GetBytes("log 'before'\nlog '")
                .Concat(new byte[] { 0xff }).Concat(Encoding.UTF8.GetBytes("'\nlog 'after'\n")).ToArray();
            var result = new MacroCompiler().CompileUtf8(source, new CommandRegistry(), "mid.mm2");
            Assert(!result.Success && result.Program == null, "no partial executable program");
            Assert(result.Diagnostics.Single().Span.Line == 2 && result.Diagnostics.Single().Span.Column == 6,
                "invalid byte anchor inside second string");
            return Task.CompletedTask;
        });
        await check("Malformed byte input never executes a host action", async () =>
        {
            var registry = new CommandRegistry();
            var compile = new MacroCompiler().CompileUtf8(new byte[] { 0xff }, registry);
            Assert(!compile.Success && compile.Program == null, "compile gate");
            var valid = new MacroCompiler().CompileUtf8(Encoding.UTF8.GetBytes("log \"safe\"\n"), registry);
            Assert(valid.Success, "normal unaffected compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(valid.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:safe" }), "subsequent run");
        });
        await check("String API locates malformed UTF-16 after BOM, emoji and mixed newlines", () =>
        {
            const string prefix = "\uFEFFlog '😀'\r\nlog 'ok'\rlog ";
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            var high = compiler.Compile(prefix + "'\uD800'\n", registry, "utf16-high.mm2");
            AssertEncoding(high, "utf16-high.mm2");
            var span = high.Diagnostics.Single().Span;
            Assert(span.Line == 3 && span.Column == 6 && span.Offset == prefix.Length + 1
                && span.Length == 1, "invalid high surrogate anchored inside third-line literal");
            var low = compiler.Compile(prefix + "'\uDC00'\n", registry, "utf16-low.mm2");
            AssertEncoding(low, "utf16-low.mm2");
            Assert(low.Diagnostics.Single().Span.Line == 3
                && low.Diagnostics.Single().Span.Column == 6
                && low.Diagnostics.Single().Span.Offset == prefix.Length + 1,
                "orphan low surrogate anchored at exact UTF-16 offset");
            return Task.CompletedTask;
        });
        await check("String API rejects malformed surrogate in ignored comments and raw source", () =>
        {
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            const string prefix = "log 'safe'\n# ";
            var result = compiler.Compile(prefix + "\uD800\nlog 'after'\n", registry, "comment.mm2");
            AssertEncoding(result, "comment.mm2");
            Assert(result.Diagnostics.Single().Span.Line == 2
                && result.Diagnostics.Single().Span.Column == 3
                && result.Diagnostics.Single().Span.Offset == prefix.Length,
                "ignored comment still cannot contain invalid Unicode");
            var doubledHigh = compiler.Compile("log '\uD800\uD800'\n", registry);
            AssertEncoding(doubledHigh, "<memory>");
            Assert(doubledHigh.Diagnostics.Single().Span.Column == 6,
                "first invalid high surrogate selected");
            return Task.CompletedTask;
        });
        await check("String API accepts paired UTF-16 and matches byte API trace", async () =>
        {
            const string source = "log '😀🌍'\r\nlog 'Привет'\n";
            var registry = new CommandRegistry();
            var compiler = new MacroCompiler();
            var direct = compiler.Compile(source, registry, "direct.mm2");
            var bytes = compiler.CompileUtf8(new UTF8Encoding(false, true).GetBytes(source),
                registry, "bytes.mm2");
            Assert(direct.Success && bytes.Success, "paired supplementary characters accepted");
            var hostA = new RecordingHost();
            var hostB = new RecordingHost();
            var runtime = new MacroRuntime();
            var runA = await runtime.RunAsync(direct.Program!, registry, hostA);
            var runB = await runtime.RunAsync(bytes.Program!, registry, hostB);
            Assert(runA.Status == MacroRunStatus.Completed && runB.Status == MacroRunStatus.Completed
                && hostA.Trace.SequenceEqual(hostB.Trace)
                && hostA.Trace.SequenceEqual(new[] { "LOG:😀🌍", "LOG:Привет" }),
                "same Unicode values and external effects");
        });
        await check("String API rejects oversized UTF-16 before encoding and parsing", () =>
        {
            var result = new MacroCompiler().Compile(new string('x', 4 * 1024 * 1024 + 1),
                new CommandRegistry(), "oversized-string.mm2");
            Assert(!result.Success && result.Program == null
                && result.Diagnostics.Single().Code == "MM2-E-SOURCE-BUDGET"
                && result.Diagnostics.Single().Span.File == "oversized-string.mm2",
                "source budget before lexing");
            return Task.CompletedTask;
        });
        await check("Null source and registry rejected by byte API", () =>
        {
            var compiler = new MacroCompiler();
            var registry = new CommandRegistry();
            ExpectNull(() => compiler.CompileUtf8(null!, registry));
            ExpectNull(() => compiler.CompileUtf8(Array.Empty<byte>(), null!));
            return Task.CompletedTask;
        });
    }

    private static void AssertEncoding(CompilationResult result, string file)
    {
        Assert(!result.Success && result.Program == null, "reject malformed bytes");
        Assert(result.Diagnostics.Count == 1 && result.Diagnostics[0].Code == "MM2-E-SOURCE-ENCODING", "stable code");
        Assert(result.Diagnostics[0].Span.File == file && result.Diagnostics[0].Span.Line >= 1
            && result.Diagnostics[0].Span.Column >= 1, "valid source location");
    }
    private static void ExpectNull(Action action)
    {
        try { action(); throw new Exception("accepted null input"); }
        catch (ArgumentNullException) { }
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
