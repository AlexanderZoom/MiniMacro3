using System.Text;

namespace MiniMacro2.Core.Syntax
{
    /// <summary>Decode one string literal without accepting orphan UTF-16 surrogates.
    /// Preserve the original source location of escaped code units for diagnostics.</summary>
    internal sealed class StringLiteralBuffer
    {
        private readonly StringBuilder _text = new StringBuilder();
        private SourceSpan? _pendingHigh;

        internal bool TryAppend(char codeUnit, SourceSpan? surrogateOrigin, out SourceSpan? invalid)
        {
            invalid = null;
            if (_pendingHigh != null)
            {
                if (!char.IsLowSurrogate(codeUnit))
                {
                    invalid = _pendingHigh;
                    return false;
                }
                _pendingHigh = null;
            }
            else if (char.IsLowSurrogate(codeUnit))
            {
                invalid = surrogateOrigin;
                return false;
            }
            else if (char.IsHighSurrogate(codeUnit))
                _pendingHigh = surrogateOrigin;
            _text.Append(codeUnit);
            return true;
        }

        internal bool TryFinish(out SourceSpan? invalid)
        {
            invalid = _pendingHigh;
            return invalid == null;
        }

        internal int Length => _text.Length;

        internal string Value => _text.ToString();
    }
}
