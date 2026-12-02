# Legacy trace witness and independent comparison (RUN000100)

This is **passive verification infrastructure**, not a historical FastFingers emulator.
It never opens, loads, invokes, or patches a historical DLL. It does not prove
any fixture was produced by a real historical build. **CMP-04/CMP-06 remain
PARTIAL** until independently captured historical provenance and real native
side-by-side evidence are available.

## Capture contract (host-owned)

1. Record a **byte-for-byte copy** of the unmodified original legacy XML.
   Use `VersionedMacroDocument.FromStoredXml` for strict routing and malformed XML rejection.
2. On an approved **separate** legacy host, collect the actual callback event
   stream in exact order, including values and whitespace. Do not infer events
   from command names or migrate the old file while recording. Sensitive data
   belongs only in a protected local fixture, never a published log.
3. Host calls `LegacyTraceFixture.Capture(originalXml, captureId, events)` with a
   stable ASCII-safe capture reference. That reference is a *claim*, not a
   cryptographic identity or authenticated attestation. Save `ToPortableBytes()`
   as a `.bin` file, and record externally the exact host build/version and capture
   procedure. Host retains the legacy DLL and the owner's permission controls.
4. Separately execute the approved `.mm2` successor through the real MiniMacro2
   host adapter using the same scenario and record callbacks in the **same
   event grammar**. Never auto-run a legacy XML through the new compiler.
5. Compare via `fixture.Compare(originalXml, actualEvents)` or capture the modern
   observed events and use the read-only checker:

```sh
python3 tools/check_legacy_trace.py original.xml legacy-capture.bin modern-observed.bin
```

Exit codes: `0` capture sequence matches exactly, `1` valid nonmatching captures
(source digest, event order or count), `2` invalid/corrupt/inaccessible fixture.
The output contains **codes and first differing zero-based index only**; no
captured event values, original XML, secrets, or private filenames are printed.
A match proves **only** parity with the supplied fixture, not authenticity of
its origin, platform identity, timing precision, hardware side effects, or
behavioral equivalence on inputs not in the corpus.

## Portable binary format v1

Little endian: `MM2TRC01` ASCII magic (8 bytes); SHA-256 of the original XML
(32 bytes); capture ID UTF-8 byte length (`int32`) and identifier (1..96 bytes,
ASCII alphanumeric/underscore/hyphen/dot); number of events (`int32`, 1..1024);
for each event: UTF-8 byte length (`int32`) and exact event bytes (1..2048);
lastly SHA-256 of every preceding byte (32 bytes). Total length <=2 MiB.
A checksum protects **integrity, not authenticity**. Invalid UTF-8, truncated
lengths, trailing payloads, unknown formats and oversized inputs fail closed.
The caller must independently verify the captured document is really a legacy
source. Binary fixture parsing alone does not execute a script or validate XML.

## Run100 evidence and remaining limits

Headless .NET Smoke tests exercise C# capture/restore, immutable defensive
copies, UTF-8 and CRLF identity, live MiniMacro2 Core+Automation mock callback
traces, source mismatch, order/count mismatches, redacted error codes, corruption,
unknown schema, all truncation offsets, oversized events, unsupported source
version and XML DTD refusal. Python independent verifier has separate negative
and positive controls. **All built-in fixtures are synthetic**, clearly marked,
and cannot authorize `CMP-06 DONE` or `PROJECT_COMPLETE`.
