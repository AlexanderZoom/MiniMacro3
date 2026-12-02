namespace MiniMacro2.Compatibility
{
    /// <summary>
    /// Result of comparing one bounded capture against observed modern events.
    /// No event values or source content are included in public diagnostics.
    /// A match proves only equivalence to the supplied capture, not its origin.
    /// </summary>
    public sealed class LegacyTraceComparison
    {
        public bool Matches { get; }
        public string Code { get; }
        public int FirstDifference { get; }
        public int CapturedCount { get; }
        public int ObservedCount { get; }

        internal LegacyTraceComparison(string code, int difference, int captured, int observed)
        {
            Code = code;
            Matches = code == "CMP-TRACE-MATCH";
            FirstDifference = difference;
            CapturedCount = captured;
            ObservedCount = observed;
        }
    }
}
