using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    public sealed class MacroCompiler
    {
        private readonly bool _allowNextStageBuiltins;

        public MacroCompiler() : this(true) { }

        /// <summary>
        /// Create a compiler with optional admission of the standalone next-stage
        /// fallback built-ins. The default constructor preserves current behavior.
        /// </summary>
        public MacroCompiler(bool allowNextStageBuiltins)
        {
            _allowNextStageBuiltins = allowNextStageBuiltins;
        }

        /// <summary>Compile source bytes as strict UTF-8; optional leading BOM is supported.</summary>
        public CompilationResult CompileUtf8(byte[] sourceUtf8, CommandRegistry registry, string file = "<memory>")
        {
            if (sourceUtf8 == null) throw new ArgumentNullException(nameof(sourceUtf8));
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (sourceUtf8.Length > 4 * 1024 * 1024)
                return new CompilationResult(null, new[] {
                    new Diagnostic("MM2-E-SOURCE-BUDGET", "Source exceeds the 4 MiB UTF-8 limit",
                        new SourceSpan(file, 1, 1, 0, 0)) });
            string decoded;
            try { decoded = new UTF8Encoding(false, true).GetString(sourceUtf8); }
            catch (DecoderFallbackException error)
            {
                return new CompilationResult(null, new[] {
                    new Diagnostic("MM2-E-SOURCE-ENCODING", "Source is not valid Unicode/UTF-8",
                        Utf8SourceLocation.AtFailure(sourceUtf8, error, file)) });
            }
            return Compile(decoded, registry, file);
        }

        private static CompilationResult EncodingError(string source, string file)
            => new CompilationResult(null, new[] {
                new Diagnostic("MM2-E-SOURCE-ENCODING", "Source is not valid Unicode/UTF-8",
                    Utf8SourceLocation.AtInvalidUtf16(source, file)) });

        private static CompilationResult SourceBudgetError(string file)
            => new CompilationResult(null, new[] {
                new Diagnostic("MM2-E-SOURCE-BUDGET", "Source exceeds the 4 MiB UTF-8 limit",
                    new SourceSpan(file, 1, 1, 0, 0)) });

        public CompilationResult Compile(string source, CommandRegistry registry, string file = "<memory>")
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            // A valid UTF-8 encoding cannot use fewer bytes than UTF-16 code
            // units. Reject huge string inputs before allocating/encoding them.
            if (source.Length > 4 * 1024 * 1024)
                return SourceBudgetError(file);
            int utf8Bytes;
            try { utf8Bytes = new UTF8Encoding(false, true).GetByteCount(source); }
            catch (EncoderFallbackException)
            {
                return EncodingError(source, file);
            }
            if (utf8Bytes > 4 * 1024 * 1024)
                return SourceBudgetError(file);
            var lexer = new Lexer(source, file);
            var tokens = lexer.Tokenize();
            var diagnostics = new List<Diagnostic>(lexer.Diagnostics);
            // A resource-budget violation must abort before any parser or binder
            // work, just like an aggregate token/diagnostic overflow.
            if (diagnostics.Any(d => d.Code == "MM2-E-TOKEN-BUDGET"
                || d.Code == "MM2-E-DIAGNOSTIC-BUDGET"
                || d.Code == "MM2-E-IDENTIFIER-BUDGET"
                || d.Code == "MM2-E-LITERAL-BUDGET"))
                return new CompilationResult(null, diagnostics.ToArray());
            var parsed = new ScriptParser(tokens).Parse();
            diagnostics.AddRange(parsed.Diagnostics);
            var catalog = registry.Snapshot();
            if (diagnostics.Count == 0)
                diagnostics.AddRange(new SemanticChecker(catalog, _allowNextStageBuiltins).Check(parsed.Document));
            return new CompilationResult(diagnostics.Count == 0 ? new CompiledProgram(parsed.Document, catalog) : null,
                diagnostics.ToArray());
        }
    }
}
