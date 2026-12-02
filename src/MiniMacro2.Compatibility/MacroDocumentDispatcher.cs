using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Compatibility
{
    /// <summary>
    /// An opt-in host integration seam. The LEGACY delegate must be supplied by
    /// the owning application; this assembly never loads a legacy binary.
    /// Dispatch never parses legacy commands with the MiniMacro2 compiler.
    /// </summary>
    public static class MacroDocumentDispatcher
    {
        public static Task DispatchAsync(VersionedMacroDocument document,
            Func<byte[], CancellationToken, Task> legacyRunner,
            Func<VersionedMacroDocument, CancellationToken, Task> modernRunner,
            CancellationToken cancellationToken = default)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (legacyRunner == null) throw new ArgumentNullException(nameof(legacyRunner));
            if (modernRunner == null) throw new ArgumentNullException(nameof(modernRunner));
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Engine == MacroEngineSelection.Legacy)
            {
                if (!document.ContainsOriginalXml)
                    throw new InvalidOperationException("Legacy execution requires an original stored document.");
                return legacyRunner(document.GetOriginalXmlCopy(), cancellationToken);
            }
            return modernRunner(document, cancellationToken);
        }
    }
}
