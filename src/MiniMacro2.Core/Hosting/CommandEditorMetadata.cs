using System;
using System.Text;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Optional, immutable editor-facing metadata attached to a provider command.
    /// InsertText is plain MiniMacro2 source, not an editor-specific snippet format.
    /// </summary>
    public sealed class CommandEditorMetadata
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public CommandEditorMetadata(string syntax, string insertText, string example)
            : this(syntax, insertText, example, "", "", "")
        {
        }

        public CommandEditorMetadata(string syntax, string insertText, string example,
            string arguments, string returns, string errors)
        {
            Syntax = Validate(syntax, 1024, nameof(syntax));
            InsertText = Validate(insertText, 4096, nameof(insertText));
            Example = Validate(example, 8192, nameof(example));
            Arguments = ValidateOptional(arguments, 4096, nameof(arguments));
            Returns = ValidateOptional(returns, 4096, nameof(returns));
            Errors = ValidateOptional(errors, 4096, nameof(errors));
        }

        public string Syntax { get; }
        public string InsertText { get; }
        public string Example { get; }
        public string Arguments { get; }
        public string Returns { get; }
        public string Errors { get; }

        private static string Validate(string value, int maximum, string parameter)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximum)
                throw new ArgumentException("Editor metadata must be nonempty and bounded", parameter);
            ValidateUnicode(value, parameter);
            return value;
        }

        private static string ValidateOptional(string value, int maximum, string parameter)
        {
            if (value == null || value.Length > maximum)
                throw new ArgumentException("Editor metadata must be bounded", parameter);
            if (value.Length != 0) ValidateUnicode(value, parameter);
            return value;
        }

        private static void ValidateUnicode(string value, string parameter)
        {
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Editor metadata contains invalid Unicode", parameter);
            }
        }
    }
}
