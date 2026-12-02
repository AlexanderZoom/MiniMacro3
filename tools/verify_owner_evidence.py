#!/usr/bin/env python3
"""Fail-closed, offline review of owner native/physical HOST-03 evidence ZIPs.

Reads archives in memory without extracting arbitrary paths or executing source.
This validates internally consistent *reported* evidence, not signatures,
trustworthiness of the owner machine, GitHub Actions, or acceptance 76/76.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path

MAX_FILES = 100
MAX_FILE = 3_000_000
MAX_TOTAL = 12_000_000
HEX40 = re.compile(r"^[0-9a-f]{40}$")
STAGE = re.compile(r"^EXIT_CODE=(-?\d+) EXPECTED=(\S+) RESULT=(PASS|FAIL)$")
MONITOR = re.compile(
    r"^MONITOR_RECT=(-?\d+),(-?\d+),(\d+),(\d+) "
    r"DPI=(\d+),(\d+) DEVICE=(\S+)$", re.MULTILINE)
MONITOR_COUNT = re.compile(r"^MONITOR_COUNT=(\d+) MIXED_EFFECTIVE_DPI=(True|False)$", re.MULTILINE)
DPI_SOURCE = "MONITOR_DPI_SOURCE=PER_MONITOR_AWARE_GET_DPI_FOR_WINDOW"
SMOKE = re.compile(r"^RESULT: ([1-9]\d*) passed, (\d+) failed$", re.MULTILINE)
REQUIRED_NATIVE = (
    "restore", "build", "smoke", "consumer", "cli_positive",
    "cli_negative", "format_whitespace", "format_analyzers",
)
PROBE_MARKERS = (
    "HOST03_REAL_DPI_SNAPSHOT_AND_MOCK_CALLBACKS_PASS",
    "HOST03_REAL_CURSOR_TO_MOCK_HOST_PASS",
    "HOST03_STRICT_CURSOR_ORIGIN_PASS",
    "HOST03_CANCELLED_CURSOR_CAPTURE_DENIED",
    "HOST03_OS_CURSOR_SCRIPT_E2E_PASS",
    "HOST03_TYPED_TEXT_RECOVERY_MOCK_PASS",
)


class EvidenceError(ValueError):
    """A missing, inconsistent or unsafe evidence record."""


def check(condition: bool, message: str) -> None:
    if not condition:
        raise EvidenceError(message)


def read_zip(path: Path) -> dict[str, str]:
    """Validate ZIP directory without decompressing unbounded or unsafe input."""
    check(path.is_file(), f"MISSING_ZIP: {path}")
    try:
        with zipfile.ZipFile(path) as z:
            infos = z.infolist()
            check(0 < len(infos) <= MAX_FILES, "INVALID_MEMBER_COUNT")
            check(sum(x.file_size for x in infos) <= MAX_TOTAL, "TOTAL_UNCOMPRESSED_TOO_LARGE")
            names: set[str] = set()
            result: dict[str, str] = {}
            for info in infos:
                name = info.filename
                check(not info.is_dir() and name not in names, "DUPLICATE_OR_DIRECTORY_MEMBER")
                names.add(name)
                check(re.fullmatch(r"[A-Za-z0-9_.-]+", name) is not None,
                      "UNSAFE_MEMBER_PATH")
                check(info.file_size <= MAX_FILE and info.compress_size <= MAX_FILE,
                      "MEMBER_TOO_LARGE")
                check(info.flag_bits & 1 == 0, "ENCRYPTED_MEMBER_UNSUPPORTED")
                check(info.compress_type in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED),
                      "UNSUPPORTED_COMPRESSION")
                # Absolute uncompressed bound above protects against zip-bombs.
                raw = z.read(info)
                check(len(raw) == info.file_size, "BAD_MEMBER_SIZE")
                # Windows PowerShell 5.1 Tee-Object can produce UTF-16LE
                # while new owner kits write UTF-8/ASCII. Do not misclassify
                # authentic physical evidence merely due to console encoding.
                codec = "utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
                try:
                    decoded = raw.decode(codec)
                except UnicodeError as ex:
                    # Windows PowerShell 5.1 can write ancillary WMI/build
                    # diagnostics in the system ANSI codepage (Russian cp1251).
                    # Never accept ANSI fallback for provenance or exit codes:
                    # identifiers and verdicts must remain unambiguous ASCII.
                    if name == "environment.txt" or name == "build_output.txt":
                        decoded = raw.decode("cp1251")
                    else:
                        raise EvidenceError("UNREADABLE_MEMBER_ENCODING: " + name) from ex
                result[name] = decoded.replace("\r\n", "\n").replace("\r", "\n")
            return result
    except (OSError, zipfile.BadZipFile, RuntimeError) as ex:
        raise EvidenceError("INVALID_ZIP: " + str(ex)) from ex


def provenance(files: dict[str, str], sha: str, tree: str) -> str:
    """Return a unique claimed source hash, never an independently verified hash."""
    p = files.get("provenance.txt", "")
    shas = re.findall(r"^(?:GitHub published SHA|GitHub SHA): ([0-9a-f]{40})$", p, re.M)
    trees = re.findall(r"^Git tree: ([0-9a-f]{40})$", p, re.M)
    hashes = re.findall(r"^Source ZIP SHA256: ([0-9a-f]{64})$", p, re.M)
    check(len(shas) == 1 and shas[0] == sha, "SHA_MISMATCH_OR_AMBIGUOUS")
    check(len(trees) == 1 and trees[0] == tree, "TREE_MISMATCH_OR_AMBIGUOUS")
    check(len(hashes) == 1, "SOURCE_HASH_MISSING_OR_AMBIGUOUS")
    return hashes[0]


def check_marker(output: str, marker: str) -> None:
    # A warning such as HOST03_..._PASS=false must never certify a test.
    occurrences = re.findall(r"^" + re.escape(marker) + r"(?:$|:.*$)", output, re.MULTILINE)
    check(len(occurrences) == 1, "MARKER_MISSING_OR_AMBIGUOUS_" + marker)


def check_monitors(output: str) -> int:
    check_marker(output, DPI_SOURCE)
    counts = MONITOR_COUNT.findall(output)
    check(len(counts) == 1 and counts[0][1] == "True", "MIXED_DPI_UNCONFIRMED")
    declared = int(counts[0][0])
    check(2 <= declared <= 25, "MONITOR_COUNT_INVALID")
    records = MONITOR.findall(output)
    check(len(records) == declared, "MONITOR_RECORD_COUNT_MISMATCH")
    devices: set[str] = set()
    effective_dpis: set[tuple[int, int]] = set()
    for record in records:
        x, y, w, h, dx, dy, device = record
        _ = x, y  # Negative monitor origins are valid on Windows.
        check(0 < int(w) <= 32768 and 0 < int(h) <= 32768,
              "INVALID_PHYSICAL_MONITOR_RECT")
        check(48 <= int(dx) <= 960 and 48 <= int(dy) <= 960,
              "INVALID_PHYSICAL_MONITOR_DPI")
        check(re.search(r"DISPLAY[1-9]\d*$", device) is not None,
              "INVALID_MONITOR_DEVICE")
        check(device not in devices, "DUPLICATE_MONITOR_DEVICE")
        devices.add(device)
        effective_dpis.add((int(dx), int(dy)))
    check(len(effective_dpis) >= 2, "PER_MONITOR_DPI_UNCONFIRMED")
    return declared


def exit_code(files: dict[str, str], key: str, expected: int) -> None:
    log = files.get(key, "").strip()
    check(log == f"EXIT_CODE={expected}", f"BAD_{key.upper()}")


def verify_native(files: dict[str, str], sha: str, tree: str) -> dict[str, object]:
    source_hash = provenance(files, sha, tree)
    check(files.get("OVERALL.txt", "").strip() == "OVERALL=PASS", "NATIVE_OVERALL_NOT_PASS")
    for name in REQUIRED_NATIVE:
        record = files.get(f"{name}.exit.txt", "").strip()
        match = STAGE.fullmatch(record)
        check(match is not None, f"BAD_STAGE_RECORD_{name}")
        code, expected, status = int(match.group(1)), match.group(2), match.group(3)
        wanted_code = 1 if name == "cli_negative" else 0
        wanted_expected = ("EXIT1_WITH_MM2-E-UNKNOWN-COMMAND" if name == "cli_negative" else
                           "EXIT0_AND_POSITIVE_SMOKE_SUMMARY" if name == "smoke" else "EXIT0")
        check((code, expected, status) == (wanted_code, wanted_expected, "PASS"),
              f"STAGE_FAILED_{name}")
        check(f"{name}_stdout.txt" in files and f"{name}_stderr.txt" in files,
              f"MISSING_STAGE_LOG_{name}")
    smoke_log = files["smoke_stdout.txt"]
    summaries = SMOKE.findall(smoke_log)
    check(len(summaries) == 1, "SMOKE_SUMMARY_MISSING_OR_AMBIGUOUS")
    count, failures = map(int, summaries[0])
    check(failures == 0 and len(re.findall(r"^PASS ", smoke_log, re.M)) == count,
          "SMOKE_COUNT_MISMATCH")
    check(re.search(r"^FAIL(?:\s|:)", smoke_log, re.M) is None,
          "SMOKE_HAS_EXPLICIT_FAILURE")
    check("Build succeeded." in files["build_stdout.txt"] and
          re.search(r"^\s*0 Error\(s\)$", files["build_stdout.txt"], re.M) is not None and
          re.search(r"^\s*0 Warning\(s\)$", files["build_stdout.txt"], re.M) is not None,
          "BUILD_OUTPUT_UNCONFIRMED")
    check("CoreConsumer PASS:" in files["consumer_stdout.txt"],
          "CORE_CONSUMER_MARKER_MISSING")
    cli = files["cli_positive_stdout.txt"]
    check(re.search(r"Completed:.*RunId=[0-9a-f-]{36}", cli) is not None,
          "CLI_POSITIVE_MARKER_MISSING")
    check("MM2-E-UNKNOWN-COMMAND" in (files["cli_negative_stdout.txt"] +
                                         files["cli_negative_stderr.txt"]),
          "CLI_NEGATIVE_DIAGNOSTIC_MISSING")
    return {"status": "PASS_REPORTED", "smoke_passed": count,
            "claimed_source_sha256": source_hash, "checks": list(REQUIRED_NATIVE)}


def verify_host03(files: dict[str, str], sha: str, tree: str,
                  require_watch: bool) -> dict[str, object]:
    source_hash = provenance(files, sha, tree)
    exit_code(files, "build_exit.txt", 0)
    output = files.get("build_output.txt", "")
    # Earlier PowerShell 5.1 field runners double-encoded the localized
    # MSBuild summary. A successful native exit plus the actually emitted
    # diagnostic DLL path is still enough to establish that build stage.
    check("Build succeeded." in output or "Сборка успешно завершена" in output or
          "MiniMacro2.DpiAcceptance.dll" in output,
          "HOST_BUILD_NOT_CONFIRMED")
    exit_code(files, "probe_exit.txt", 0)
    check(not files.get("probe_stderr.txt", "").strip(), "PROBE_STDERR_NOT_EMPTY")
    probe = files.get("probe_stdout.txt", "")
    monitors = check_monitors(probe)
    for marker in PROBE_MARKERS:
        check_marker(probe, marker)
    watch_state = "NOT_EXECUTED"
    if "watch_exit.txt" in files or require_watch:
        exit_code(files, "watch_exit.txt", 0)
        check(not files.get("watch_stderr.txt", "").strip(), "WATCH_STDERR_NOT_EMPTY")
        watch_log = files.get("watch_stdout.txt", "")
        check_monitors(watch_log)
        check_marker(watch_log, "HOST03_REAL_DPI_DRIFT_GUARD_PASS")
        watch_state = "PASS_REPORTED"
    return {"status": "PASS_REPORTED", "watch": watch_state,
            "mixed_dpi": True, "monitor_count": monitors,
            "claimed_source_sha256": source_hash,
            "required_probe_markers": list(PROBE_MARKERS)}


def hash_source_zip(path: Path) -> str:
    """Verify source ZIP bytes independently of self-reported evidence metadata.

    This checks ZIP identity only. Verifying the ZIP tree against Git tree still
    requires an independently authenticated checkout / Git-object audit.
    """
    check(path.is_file(), "SOURCE_ZIP_NOT_FOUND")
    check(0 < path.stat().st_size <= 32_000_000, "SOURCE_ZIP_SIZE_INVALID")
    check(zipfile.is_zipfile(path), "SOURCE_ZIP_INVALID")
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def assess(native: Path | None, host03: Path | None,
           sha: str, tree: str, require_watch: bool,
           source_zip: Path | None = None) -> dict[str, object]:
    check(bool(HEX40.fullmatch(sha)) and bool(HEX40.fullmatch(tree)), "BAD_EXPECTED_ID")
    check(native is not None or host03 is not None, "NO_EVIDENCE_GIVEN")
    check(not require_watch or host03 is not None, "WATCH_REQUIRED_HOST03_MISSING")
    report: dict[str, object] = {"sha": sha, "tree": tree,
                                 "native": {"status": "NOT_EXECUTED"},
                                 "host03": {"status": "NOT_EXECUTED"},
                                 "github_ci": "UNVERIFIED", "project_complete": False,
                                 "source_zip_bytes": "NOT_EXECUTED"}
    if native:
        report["native"] = verify_native(read_zip(native), sha, tree)
        report["native"]["archive_sha256"] = hashlib.sha256(native.read_bytes()).hexdigest()
    if host03:
        report["host03"] = verify_host03(read_zip(host03), sha, tree, require_watch)
        report["host03"]["archive_sha256"] = hashlib.sha256(host03.read_bytes()).hexdigest()
    if native and host03:
        check(report["native"]["claimed_source_sha256"] ==
              report["host03"]["claimed_source_sha256"],
              "NATIVE_HOST03_SOURCE_SHA256_MISMATCH")
        report["cross_archive_source_consistency"] = "PASS_REPORTED"
    if source_zip is not None:
        actual_source_hash = hash_source_zip(source_zip)
        for key in ("native", "host03"):
            if report[key]["status"] != "NOT_EXECUTED":
                check(actual_source_hash == report[key]["claimed_source_sha256"],
                      "SOURCE_ZIP_BYTES_MISMATCH_" + key.upper())
        report["source_zip_bytes"] = "SHA256_MATCH_REPORTED"
        report["source_zip_sha256"] = actual_source_hash
    # This parser cannot access GitHub CI/permission/billing evidence. Never
    # promote an acceptance ID or claim project completion from a ZIP alone.
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native", type=Path)
    parser.add_argument("--host03", type=Path)
    parser.add_argument("--sha", required=True)
    parser.add_argument("--tree", required=True)
    parser.add_argument("--require-watch", action="store_true")
    parser.add_argument("--source-zip", type=Path,
                        help="Optional exact owner source ZIP for independent byte hash check")
    args = parser.parse_args()
    try:
        print(json.dumps(assess(args.native, args.host03, args.sha, args.tree,
                                args.require_watch, args.source_zip), indent=2,
                              sort_keys=True))
        return 0
    except EvidenceError as ex:
        print(json.dumps({"status": "INVALID_EVIDENCE", "reason": str(ex),
                          "project_complete": False}, sort_keys=True))
        return 2


if __name__ == "__main__":
    sys.exit(main())
