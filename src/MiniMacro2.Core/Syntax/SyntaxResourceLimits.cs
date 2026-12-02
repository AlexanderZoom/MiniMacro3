namespace MiniMacro2.Core.Syntax
{
    /// <summary>Defensive compiler limits independent of runtime step and time budgets.</summary>
    internal static class SyntaxResourceLimits
    {
        internal const int MaxTokens = 200_000;
        // Public Lexer must enforce the same coarse source size budget as the
        // compiled-source API, which already validates strict UTF-8 byte size.
        internal const int MaxSourceCodeUnits = 4 * 1024 * 1024;
        internal const int MaxDiagnostics = 256;
        internal const int MaxNesting = 128;
        // A single huge token must not bypass the overall token-count budget.
        // Limits are measured in UTF-16 source code units (not bytes).
        internal const int MaxIdentifierCodeUnits = 4096;
        internal const int MaxNumericLiteralCodeUnits = 4096;
        internal const int MaxStringLiteralCodeUnits = 1_048_576;
        internal const int MaxCollectionLiteralElements = 4096;
    }
}
