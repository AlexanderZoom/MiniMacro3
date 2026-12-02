using System;
using System.Text;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// One strict syntax contract shared by provider requirements and live host
    /// advertisements. Neither side may authorize malformed or ambiguous names.
    /// </summary>
    internal static class CapabilityIdentifierContract
    {
        internal const int MaximumLength = 256;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static bool IsValid(string? value)
        {
            if (string.IsNullOrEmpty(value) || value!.Length > MaximumLength) return false;
            for (int i = 0; i < value.Length; i++)
                if (char.IsWhiteSpace(value[i]) || char.IsControl(value[i])) return false;
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException) { return false; }
            return true;
        }
    }
}
