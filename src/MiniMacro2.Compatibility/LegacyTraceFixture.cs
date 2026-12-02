using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MiniMacro2.Compatibility
{
    /// <summary>
    /// An immutable, bounded, passive trace capture from a host-supplied legacy witness.
    /// Its SHA-256 checksum detects accidental corruption; it does NOT authenticate
    /// the legacy engine or attest that a historical binary produced these events.
    /// Never loads or executes a historical DLL.
    /// </summary>
    public sealed class LegacyTraceFixture
    {
        public const int MaximumEvents = 1024;
        public const int MaximumEventBytes = 2048;
        public const int MaximumPortableBytes = 2 * 1024 * 1024;
        private const int MaximumCaptureIdBytes = 96;
        private const string Magic = "MM2TRC01";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly byte[] _sourceHash;
        private readonly string[] _events;

        public string CaptureId { get; }
        public string SourceSha256 => BitConverter.ToString(_sourceHash).Replace("-", "").ToLowerInvariant();
        public IReadOnlyList<string> Events => Array.AsReadOnly(_events);

        private LegacyTraceFixture(byte[] hash, string captureId, string[] events)
        {
            _sourceHash = (byte[])hash.Clone();
            CaptureId = captureId;
            _events = (string[])events.Clone();
        }

        /// <summary>
        /// Captures bytes and events provided by a host. The caller must independently
        /// establish whether the trace really came from its legacy implementation.
        /// </summary>
        public static LegacyTraceFixture Capture(byte[] originalLegacyXml, string captureId,
            IEnumerable<string> events)
        {
            ValidateLegacySource(originalLegacyXml);
            ValidateCaptureId(captureId);
            var captured = CaptureEvents(events);
            using (var hash = SHA256.Create())
                return new LegacyTraceFixture(hash.ComputeHash(originalLegacyXml), captureId, captured);
        }

        public LegacyTraceComparison Compare(byte[] originalLegacyXml, IEnumerable<string> observedEvents)
        {
            ValidateLegacySource(originalLegacyXml);
            using (var hash = SHA256.Create())
            {
                byte[] actualHash = hash.ComputeHash(originalLegacyXml);
                if (!HashesEqual(_sourceHash, actualHash))
                    return new LegacyTraceComparison("CMP-TRACE-SOURCE-MISMATCH", -1, _events.Length, 0);
            }
            string[] observed = CaptureEvents(observedEvents);
            int common = Math.Min(_events.Length, observed.Length);
            for (int i = 0; i < common; i++)
                if (!string.Equals(_events[i], observed[i], StringComparison.Ordinal))
                    return new LegacyTraceComparison("CMP-TRACE-EVENT-MISMATCH", i, _events.Length, observed.Length);
            if (_events.Length != observed.Length)
                return new LegacyTraceComparison("CMP-TRACE-COUNT-MISMATCH", common, _events.Length, observed.Length);
            return new LegacyTraceComparison("CMP-TRACE-MATCH", -1, _events.Length, observed.Length);
        }

        /// <summary>Canonical little-endian binary witness, with a corruption checksum.</summary>
        public byte[] ToPortableBytes()
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, StrictUtf8, true))
                {
                    writer.Write(Encoding.ASCII.GetBytes(Magic));
                    writer.Write(_sourceHash);
                    WriteBounded(writer, CaptureId, MaximumCaptureIdBytes);
                    writer.Write(_events.Length);
                    foreach (string item in _events)
                        WriteBounded(writer, item, MaximumEventBytes);
                    writer.Flush();
                }
                byte[] body = stream.ToArray();
                using (var hash = SHA256.Create())
                {
                    byte[] check = hash.ComputeHash(body);
                    if (body.Length + check.Length > MaximumPortableBytes)
                        throw new ArgumentException("Trace fixture size limit exceeded.");
                    stream.Write(check, 0, check.Length);
                }
                return stream.ToArray();
            }
        }

        /// <summary>Rejects truncated, oversized, noncanonical or corrupted fixtures.</summary>
        public static LegacyTraceFixture FromPortableBytes(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (bytes.Length < 8 + 32 + 4 + 1 + 4 + 32 || bytes.Length > MaximumPortableBytes)
                throw new FormatException("Invalid trace fixture length.");
            int bodyLength = bytes.Length - 32;
            using (var hash = SHA256.Create())
            {
                byte[] expected = hash.ComputeHash(bytes, 0, bodyLength);
                int difference = 0;
                for (int i = 0; i < expected.Length; i++)
                    difference |= expected[i] ^ bytes[bodyLength + i];
                if (difference != 0) throw new FormatException("Trace fixture checksum mismatch.");
            }
            try
            {
                using (var stream = new MemoryStream(bytes, 0, bodyLength, false))
                using (var reader = new BinaryReader(stream, StrictUtf8))
                {
                    if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != Magic)
                        throw new FormatException("Unsupported trace fixture format.");
                    byte[] sourceHash = reader.ReadBytes(32);
                    string captureId = ReadBounded(reader, MaximumCaptureIdBytes);
                    ValidateCaptureId(captureId);
                    int count = reader.ReadInt32();
                    if (count <= 0 || count > MaximumEvents)
                        throw new FormatException("Invalid event count.");
                    var events = new string[count];
                    for (int i = 0; i < count; i++)
                        events[i] = ReadBounded(reader, MaximumEventBytes);
                    if (stream.Position != bodyLength)
                        throw new FormatException("Unexpected trailing fixture data.");
                    return new LegacyTraceFixture(sourceHash, captureId, events);
                }
            }
            catch (EndOfStreamException)
            {
                throw new FormatException("Truncated trace fixture.");
            }
            catch (DecoderFallbackException)
            {
                throw new FormatException("Invalid UTF-8 trace fixture.");
            }
            catch (ArgumentException)
            {
                throw new FormatException("Invalid trace fixture metadata.");
            }
        }

        private static void ValidateLegacySource(byte[] xml)
        {
            var source = VersionedMacroDocument.FromStoredXml(xml);
            if (source.Engine != MacroEngineSelection.Legacy)
                throw new ArgumentException("Only legacy XML can anchor a legacy trace.", nameof(xml));
        }

        private static string[] CaptureEvents(IEnumerable<string> events)
        {
            if (events == null) throw new ArgumentNullException(nameof(events));
            var captured = new List<string>();
            int bytes = 0;
            foreach (string item in events)
            {
                if (item == null) throw new ArgumentException("Null trace event.", nameof(events));
                int eventBytes = StrictUtf8.GetByteCount(item);
                if (eventBytes == 0 || eventBytes > MaximumEventBytes || captured.Count == MaximumEvents ||
                    bytes + eventBytes > MaximumPortableBytes - 4096)
                    throw new ArgumentException("Trace exceeds its resource budget.", nameof(events));
                captured.Add(item);
                bytes += eventBytes;
            }
            if (captured.Count == 0) throw new ArgumentException("Empty traces cannot establish equivalence.", nameof(events));
            return captured.ToArray();
        }

        private static void ValidateCaptureId(string id)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            if (id.Length == 0 || id.Length > MaximumCaptureIdBytes)
                throw new ArgumentException("Invalid capture identifier.", nameof(id));
            foreach (char c in id)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.'))
                    throw new ArgumentException("Capture identifier must be ASCII-safe.", nameof(id));
        }

        private static void WriteBounded(BinaryWriter writer, string text, int maxBytes)
        {
            byte[] bytes = StrictUtf8.GetBytes(text);
            if (bytes.Length == 0 || bytes.Length > maxBytes)
                throw new ArgumentException("Invalid trace fixture field size.");
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        private static string ReadBounded(BinaryReader reader, int maxBytes)
        {
            int size = reader.ReadInt32();
            if (size <= 0 || size > maxBytes)
                throw new FormatException("Invalid trace fixture field size.");
            byte[] bytes = reader.ReadBytes(size);
            if (bytes.Length != size) throw new FormatException("Truncated trace fixture field.");
            return StrictUtf8.GetString(bytes);
        }

        private static bool HashesEqual(byte[] a, byte[] b)
        {
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
