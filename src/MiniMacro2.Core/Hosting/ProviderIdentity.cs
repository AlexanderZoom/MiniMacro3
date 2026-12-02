using System;
using System.Text;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// The same bounded, strict-UTF-8 identity contract applies to provider
    /// registrations, removals, replacements, and optimistic version guards.
    /// Untrusted plugin lifecycle input must not bypass descriptor validation.
    /// </summary>
    internal static class ProviderIdentity
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static void ValidateId(string? value, string parameter)
            => Validate(value, 256, parameter, "Provider ID");

        internal static void ValidateVersion(string? value, string parameter)
            => Validate(value, 64, parameter, "Provider version");

        internal static void ValidateCommandId(string? value, string parameter)
            => Validate(value, 256, parameter, "Command ID");

        private static void Validate(string? value, int maxLength, string parameter, string label)
        {
            if (string.IsNullOrWhiteSpace(value) || value!.Length > maxLength)
                throw new ArgumentException(label + " must be nonempty and within its size limit", parameter);
            foreach (char c in value)
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                    throw new ArgumentException(label + " cannot contain whitespace or control characters", parameter);
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException(label + " contains invalid Unicode", parameter);
            }
        }
    }
}
