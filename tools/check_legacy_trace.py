#!/usr/bin/env python3
"""Passive, read-only MiniMacro2 legacy trace witness checker; never loads a DLL.

Integrity checks are not proof that a recorded witness came from a real legacy engine.
"""
import hashlib
import struct
import tempfile
import contextlib
import io
import sys
from pathlib import Path

MAGIC = b"MM2TRC01"
MAX_SIZE = 2 * 1024 * 1024
MAX_EVENTS = 1024
MAX_EVENT_BYTES = 2048


class BadFixture(Exception):
    pass


def take(blob, index, amount):
    if amount < 0 or amount > len(blob) - index:
        raise BadFixture("truncated fixture")
    return blob[index:index + amount], index + amount


def read_text(blob, pos, limit):
    value, pos = take(blob, pos, 4)
    (size,) = struct.unpack("<i", value)
    if size < 1 or size > limit:
        raise BadFixture("oversized or empty fixture field")
    raw, pos = take(blob, pos, size)
    try:
        return raw.decode("utf-8", "strict"), pos
    except UnicodeDecodeError as exc:
        raise BadFixture("invalid UTF-8 fixture field") from exc


def parse(data):
    if not 8 + 32 + 4 + 1 + 4 + 32 <= len(data) <= MAX_SIZE:
        raise BadFixture("invalid fixture length")
    payload = data[:-32]
    if hashlib.sha256(payload).digest() != data[-32:]:
        raise BadFixture("fixture checksum mismatch")
    if payload[:8] != MAGIC:
        raise BadFixture("unknown fixture schema")
    pos = 8
    fingerprint, pos = take(payload, pos, 32)
    capture_id, pos = read_text(payload, pos, 96)
    if not all(c.isascii() and (c.isalnum() or c in "-_.") for c in capture_id):
        raise BadFixture("invalid capture identifier")
    value, pos = take(payload, pos, 4)
    (count,) = struct.unpack("<i", value)
    if not 1 <= count <= MAX_EVENTS:
        raise BadFixture("invalid event count")
    events = []
    for _ in range(count):
        item, pos = read_text(payload, pos, MAX_EVENT_BYTES)
        events.append(item)
    if pos != len(payload):
        raise BadFixture("trailing fixture bytes")
    return fingerprint, tuple(events)


def compare(xml_bytes, baseline, observed):
    source_hash = hashlib.sha256(xml_bytes).digest()
    if baseline[0] != source_hash or observed[0] != source_hash:
        return "CMP-TRACE-SOURCE-MISMATCH", -1
    for i, (a, b) in enumerate(zip(baseline[1], observed[1])):
        if a != b:
            return "CMP-TRACE-EVENT-MISMATCH", i
    if len(baseline[1]) != len(observed[1]):
        return "CMP-TRACE-COUNT-MISMATCH", min(len(baseline[1]), len(observed[1]))
    return "CMP-TRACE-MATCH", -1


def synthetic_fixture(source, capture_id, events):
    # Only used in negative/positive self-tests; NEVER used as historical evidence.
    payload = bytearray(MAGIC + hashlib.sha256(source).digest())
    fields = [capture_id] + list(events)
    for index, field in enumerate(fields):
        data = field.encode("utf-8")
        assert 0 < len(data) <= (96 if index == 0 else MAX_EVENT_BYTES)
        payload.extend(struct.pack("<i", len(data)))
        payload.extend(data)
        if index == 0:
            payload.extend(struct.pack("<i", len(events)))
    return bytes(payload) + hashlib.sha256(payload).digest()


def self_test():
    source = b"<Macro><Main>KEYPRESS F1</Main></Macro>"
    baseline = synthetic_fixture(source, "synthetic-test", ["KEY:F1", "LOG:\u03a9"])
    assert compare(source, parse(baseline), parse(baseline)) == ("CMP-TRACE-MATCH", -1)
    altered = synthetic_fixture(source, "synthetic-test", ["LOG:\u03a9", "KEY:F1"])
    assert compare(source, parse(baseline), parse(altered))[0] == "CMP-TRACE-EVENT-MISMATCH"
    smaller = synthetic_fixture(source, "synthetic-test", ["KEY:F1"])
    assert compare(source, parse(baseline), parse(smaller))[0] == "CMP-TRACE-COUNT-MISMATCH"
    assert compare(source + b" ", parse(baseline), parse(baseline))[0] == "CMP-TRACE-SOURCE-MISMATCH"
    for i in range(len(baseline)):
        try:
            parse(baseline[:i])
            raise AssertionError("accepted truncated fixture")
        except BadFixture:
            pass
    for changed in (bytes([baseline[0] ^ 1]) + baseline[1:], baseline + b"X"):
        try:
            parse(changed)
            raise AssertionError("accepted tampered fixture")
        except BadFixture:
            pass
    with tempfile.TemporaryDirectory() as folder:
        original, expected, actual = (Path(folder) / name for name in ("legacy.xml", "reference.bin", "observed.bin"))
        original.write_bytes(source)
        expected.write_bytes(baseline)
        actual.write_bytes(baseline)
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            assert main([str(original), str(expected), str(actual)]) == 0
            actual.write_bytes(altered)
            assert main([str(original), str(expected), str(actual)]) == 1
            actual.write_bytes(baseline[:10])
            assert main([str(original), str(expected), str(actual)]) == 2
        assert "PRIVATE" not in out.getvalue() + err.getvalue()
    print("LEGACY_TRACE_SELF_TEST_PASS: passive schema, CLI codes, order, counts, fingerprint, truncation, corruption")


def main(argv):
    if argv == ["--self-test"]:
        self_test()
        return 0
    if len(argv) != 3:
        print("usage: check_legacy_trace.py <legacy.xml> <legacy-capture.bin> <modern-observed.bin>", file=sys.stderr)
        return 2
    try:
        xml_path, baseline_path, observed_path = map(Path, argv)
        if any(p.stat().st_size > MAX_SIZE for p in (xml_path, baseline_path, observed_path)):
            raise BadFixture("size limit")
        source = xml_path.read_bytes()
        baseline = parse(baseline_path.read_bytes())
        observed = parse(observed_path.read_bytes())
        status, index = compare(source, baseline, observed)
    except (BadFixture, OSError, ValueError):
        # Never print raw file contents or exception paths; a path may be private.
        print("CMP-TRACE-INVALID-FIXTURE", file=sys.stderr)
        return 2
    print(status + (" event-index=" + str(index) if index >= 0 else ""))
    return 0 if status == "CMP-TRACE-MATCH" else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
