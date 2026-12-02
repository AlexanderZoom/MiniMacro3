using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Automation
{
    /// <summary>Conservative portable key vocabulary for the standalone MacroExt event bridge.
    /// Other hosts may implement IAutomationActions with their own native key maps.</summary>
    internal static class MacroExtKeyChord
    {
        private static readonly HashSet<string> Modifiers = new HashSet<string>(StringComparer.Ordinal)
        { "Ctrl", "Shift", "Alt", "Win" };
        private static readonly HashSet<string> NamedKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "Enter", "Escape", "Tab", "Space", "Backspace", "Delete", "Insert",
            "Home", "End", "PageUp", "PageDown", "Up", "Down", "Left", "Right",
            "CapsLock", "NumLock", "ScrollLock", "PrintScreen", "Pause",
            "OemPlus", "OemMinus", "OemComma", "OemPeriod",
            "NumpadAdd", "NumpadSubtract", "NumpadMultiply", "NumpadDivide",
            "NumpadDecimal", "NumpadEnter"
        };

        internal static string[] Parse(string chord)
        {
            if (chord == null) throw new ArgumentNullException(nameof(chord));
            // Reject oversized input before Split allocates a component per '+'.
            // Five names from the vocabulary cannot exceed 64 characters.
            if (chord.Length == 0 || chord.Length > 64)
                throw new ArgumentException("Invalid key chord length", nameof(chord));
            string[] keys = chord.Split('+').Select(part => part.Trim()).ToArray();
            if (keys.Length > 5 || keys.Any(key => !IsKnownKey(key)))
                throw new ArgumentException("Unknown or invalid key in chord", nameof(chord));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Length; i++)
            {
                if (!seen.Add(keys[i]))
                    throw new ArgumentException("Duplicate key in chord", nameof(chord));
                if (i < keys.Length - 1 && !Modifiers.Contains(keys[i]))
                    throw new ArgumentException("Only modifiers may precede the final key", nameof(chord));
            }
            return keys;
        }

        private static bool IsKnownKey(string key)
        {
            if (Modifiers.Contains(key) || NamedKeys.Contains(key)) return true;
            if (key.Length == 1)
                return key[0] >= 'A' && key[0] <= 'Z' || key[0] >= '0' && key[0] <= '9';
            if (key.Length >= 2 && key[0] == 'F' && int.TryParse(key.Substring(1), out int number))
                return number >= 1 && number <= 24 && key == "F" + number;
            return key.Length == 7 && key.StartsWith("Numpad", StringComparison.Ordinal)
                && key[6] >= '0' && key[6] <= '9';
        }
    }
}
