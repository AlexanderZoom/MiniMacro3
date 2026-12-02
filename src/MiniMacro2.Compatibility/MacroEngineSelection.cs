using System;

namespace MiniMacro2.Compatibility
{
    /// <summary>Routing decision only. The host retains responsibility for executing Legacy.</summary>
    public enum MacroEngineSelection { Legacy, MiniMacro2 }

    /// <summary>Never guesses a new engine from source syntax or XML content.</summary>
    public static class MacroEngineRouter
    {
        public static MacroEngineSelection Select(string? version)
        {
            if (version == null || version == "" || version == "legacy" || version == "1")
                return MacroEngineSelection.Legacy;
            if (version == "minimacro2" || version == "2")
                return MacroEngineSelection.MiniMacro2;
            throw new FormatException("Unknown macro engine version; execution refused.");
        }
    }
}
