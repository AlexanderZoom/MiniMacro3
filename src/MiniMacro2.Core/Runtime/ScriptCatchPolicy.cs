namespace MiniMacro2.Core.Runtime
{
    /// <summary>
    /// Fail-closed list of script-recoverable language/data faults. Cancellation,
    /// resource budgets, host/provider safety faults, clock faults, cleanup and
    /// catalog/admission failures are intentionally never catchable by script.
    /// </summary>
    internal static class ScriptCatchPolicy
    {
        internal static bool IsCatchable(MacroFault fault)
        {
            switch (fault.Code)
            {
                case "MM2-E-TYPE":
                case "MM2-E-WAIT":
                case "MM2-E-WAIT-TYPE":
                case "MM2-E-WAITUNTIL-TYPE":
                case "MM2-E-NOVALUE":
                case "MM2-E-INDEX":
                case "MM2-E-INDEX-TYPE":
                case "MM2-E-KEY":
                case "MM2-E-ARRAY-TYPE":
                case "MM2-E-ARRAY-SORT":
                case "MM2-E-DICT-TYPE":
                case "MM2-E-LOOP-RANGE":
                case "MM2-E-LOOP-TYPE":
                case "MM2-E-REGEX":
                case "MM2-E-TIME-FORMAT":
                case "MM2-E-PROVIDER-SHARED-KEY":
                case "MM2-E-PROVIDER-SHARED-DATA":
                case "MM2-E-PROVIDER-STORAGE-DATA":
                case "MM2-E-PROVIDER-STORAGE-JSON":
                case "MM2-E-PROVIDER-COORD-DATA":
                    return true;
                default:
                    return false;
            }
        }
    }
}
