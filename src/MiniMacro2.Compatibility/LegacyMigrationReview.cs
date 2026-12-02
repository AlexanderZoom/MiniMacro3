using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MiniMacro2.Compatibility
{
    public sealed class LegacyMigrationIssue
    {
        public int Line { get; }
        public string Code { get; }
        internal LegacyMigrationIssue(int line, string code) { Line = line; Code = code; }
    }

    /// <summary>
    /// Review-only migration of a deliberately tiny, explicitly safe subset.
    /// Unsupported language constructs NEVER become executable partial scripts.
    /// </summary>
    public sealed class LegacyMigrationReview
    {
        public const int MaximumSourceCharacters = 65536;
        private readonly string _candidate;
        private readonly IReadOnlyList<LegacyMigrationIssue> _issues;
        public IReadOnlyList<LegacyMigrationIssue> Issues => _issues;
        public bool CanCreateCopy => _issues.Count == 0;
        private LegacyMigrationReview(string candidate, List<LegacyMigrationIssue> issues)
        {
            _candidate = candidate;
            _issues = issues.AsReadOnly();
        }

        public static LegacyMigrationReview Analyze(string legacyMain)
        {
            if (legacyMain == null) throw new ArgumentNullException(nameof(legacyMain));
            if (legacyMain.Length > MaximumSourceCharacters)
                return new LegacyMigrationReview("", new List<LegacyMigrationIssue> {
                    new LegacyMigrationIssue(0, "CMP-SOURCE-TOO-LARGE") });
            var issues = new List<LegacyMigrationIssue>();
            var result = new StringBuilder();
            string[] lines = legacyMain.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            for (int i = 0; i < lines.Length; ++i)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                int space = line.IndexOf(' ');
                string command = space < 0 ? line : line.Substring(0, space);
                string arg = space < 0 ? "" : line.Substring(space + 1).Trim();
                if (string.Equals(command, "WAIT", StringComparison.OrdinalIgnoreCase) &&
                    uint.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out uint milliseconds) &&
                    milliseconds <= 86_400_000)
                {
                    result.Append("wait ").Append(milliseconds.ToString(CultureInfo.InvariantCulture))
                        .Append("ms\n");
                }
                else if (string.Equals(command, "KEYPRESS", StringComparison.OrdinalIgnoreCase) &&
                    IsSupportedFunctionKey(arg))
                {
                    result.Append("key '").Append(arg.ToUpperInvariant()).Append("'\n");
                }
                else
                {
                    issues.Add(new LegacyMigrationIssue(i + 1, UnsafeCode(command)));
                }
            }
            if (result.Length == 0 && issues.Count == 0)
                issues.Add(new LegacyMigrationIssue(0, "CMP-EMPTY-MIGRATION"));
            // A partial candidate is unusable even if it contains valid preceding actions.
            return new LegacyMigrationReview(issues.Count == 0 ? result.ToString() : "", issues);
        }

        /// <summary>
        /// Creates a NEW v2 script only with explicit user approval and zero issues.
        /// The legacy XML/document is never edited or executed by this method.
        /// </summary>
        public VersionedMacroDocument CreateModernCopy(bool explicitlyApproved)
        {
            if (!explicitlyApproved || !CanCreateCopy)
                throw new InvalidOperationException("Migration requires explicit approval and a clean review.");
            return VersionedMacroDocument.FromModernSource(_candidate);
        }

        private static bool IsSupportedFunctionKey(string arg)
        {
            if (arg.Length < 2 || arg.Length > 3 || arg[0] != 'F') return false;
            if (!int.TryParse(arg.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return false;
            return n >= 1 && n <= 12;
        }

        private static string UnsafeCode(string command)
        {
            switch (command.ToUpperInvariant())
            {
                case "GOTO": case "LABEL": return "CMP-UNSTRUCTURED-CONTROL-FLOW";
                case "MSGBOX": case "OPENDIALOG": return "CMP-INTERACTIVE-UI";
                case "VAR": case "STR": return "CMP-LEGACY-GLOBAL-STATE";
                case "MOUSEMOVE": case "MOUSECLICK": case "PIXEL": return "CMP-COORDINATE-SEMANTICS";
                case "SR": return "CMP-SCREENRULE-SEMANTICS";
                default: return "CMP-UNSUPPORTED-COMMAND";
            }
        }
    }
}
