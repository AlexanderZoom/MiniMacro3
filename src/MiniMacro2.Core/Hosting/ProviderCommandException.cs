using System;
using System.Text;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Safe provider-origin data/resource failure. The runtime supplies the actual
    /// invocation source span and provider identity; provider exception internals
    /// are never exposed to scripts.
    /// </summary>
    public sealed class ProviderCommandException : Exception
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public ProviderCommandException(string code, string safeMessage)
            : base(ValidateMessage(safeMessage))
        {
            Code = ValidateCode(code);
        }

        public string Code { get; }

        private static string ValidateCode(string code)
        {
            string prefix = "MM2" + "-E-" + "PROVIDER-";
            if (string.IsNullOrEmpty(code) || code.Length <= prefix.Length || code.Length > 64 ||
                !code.StartsWith(prefix, StringComparison.Ordinal))
                throw new ArgumentException(
                    "Provider error code must use the provider diagnostic namespace", nameof(code));
            for (int i = prefix.Length; i < code.Length; i++)
            {
                char c = code[i];
                if (!(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '-')
                    throw new ArgumentException("Provider error code contains invalid characters", nameof(code));
            }
            return code;
        }

        private static string ValidateMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message) || message.Length > 1024)
                throw new ArgumentException("Provider safe message must be nonempty and bounded",
                    nameof(message));
            try { StrictUtf8.GetByteCount(message); }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Provider safe message contains invalid Unicode",
                    nameof(message), error);
            }
            return message;
        }
    }
}
