using System;
using System.IO;
using System.Xml;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;

namespace MiniMacro2.Compatibility
{
    /// <summary>
    /// Immutable source envelope. XML from the legacy application is an opaque,
    /// byte-preserved document; no XML-to-new-language execution is attempted.
    /// </summary>
    public sealed class VersionedMacroDocument
    {
        public const int MaximumStoredXmlBytes = 1024 * 1024;
        private readonly byte[] _originalXml;
        private readonly string? _modernSource;
        public MacroEngineSelection Engine { get; }
        public bool ContainsOriginalXml => _originalXml.Length != 0;
        public byte[] GetOriginalXmlCopy() => (byte[])_originalXml.Clone();

        private VersionedMacroDocument(MacroEngineSelection engine, byte[] xml, string? modernSource)
        {
            Engine = engine;
            _originalXml = xml;
            _modernSource = modernSource;
        }

        /// <summary>
        /// Root engine/engineVersion markers and external record metadata must agree.
        /// Older unmarked XML routes to Legacy, without rewriting its bytes.
        /// Malformed XML, DTD/entities and oversized documents fail closed.
        /// </summary>
        public static VersionedMacroDocument FromStoredXml(byte[] xml, string? recordEngineVersion = null)
        {
            if (xml == null) throw new ArgumentNullException(nameof(xml));
            if (xml.Length == 0 || xml.Length > MaximumStoredXmlBytes)
                throw new ArgumentException("Stored XML size is invalid.", nameof(xml));
            string? embedded;
            try
            {
                using (var stream = new MemoryStream(xml, false))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = MaximumStoredXmlBytes,
                    MaxCharactersFromEntities = 0,
                    ConformanceLevel = ConformanceLevel.Document
                }))
                {
                    reader.MoveToContent();
                    if (reader.NodeType != XmlNodeType.Element)
                        throw new XmlException("Missing root element.");
                    string? engine = reader.GetAttribute("engine");
                    string? version = reader.GetAttribute("engineVersion");
                    if (engine != null && version != null &&
                        MacroEngineRouter.Select(engine) != MacroEngineRouter.Select(version))
                        throw new FormatException("Conflicting engine markers.");
                    embedded = version ?? engine;
                    while (reader.Read()) { } // Validate the complete document, not only the root.
                }
            }
            catch (XmlException)
            {
                throw new FormatException("Stored macro XML is malformed or unsafe.");
            }
            if (recordEngineVersion != null && embedded != null &&
                MacroEngineRouter.Select(recordEngineVersion) != MacroEngineRouter.Select(embedded))
                throw new FormatException("Record and XML engine versions disagree.");
            var selected = MacroEngineRouter.Select(recordEngineVersion ?? embedded);
            return new VersionedMacroDocument(selected, (byte[])xml.Clone(), null);
        }

        /// <summary>A separately created v2 source; never synthesized from old XML.</summary>
        public static VersionedMacroDocument FromModernSource(string source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return new VersionedMacroDocument(MacroEngineSelection.MiniMacro2, Array.Empty<byte>(), source);
        }

        /// <summary>Compile only explicit modern-source documents. Stored XML is not a v2 script.</summary>
        public CompilationResult CompileModern(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (Engine != MacroEngineSelection.MiniMacro2 || _modernSource == null)
                throw new InvalidOperationException("No explicit MiniMacro2 script source is available.");
            return new MacroCompiler().Compile(_modernSource, registry);
        }
    }
}
