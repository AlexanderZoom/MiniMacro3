#!/usr/bin/env python3
"""No-network positive/negative controls for native owner evidence review."""
from __future__ import annotations

import io
import hashlib
import tempfile
import unittest
import warnings
import zipfile
from pathlib import Path

from verify_owner_evidence import EvidenceError, assess, read_zip

SHA = "a" * 40
TREE = "b" * 40


def prov() -> str:
    return (f"GitHub published SHA: {SHA}\nGit tree: {TREE}\n"
            f"Source ZIP SHA256: {'c' * 64}\n")


def native_files() -> dict[str, str]:
    stages = ["restore", "build", "smoke", "consumer", "cli_positive",
              "cli_negative", "format_whitespace", "format_analyzers"]
    result = {"provenance.txt": prov(), "OVERALL.txt": "OVERALL=PASS\n"}
    for stage in stages:
        code = 1 if stage == "cli_negative" else 0
        expected = ("EXIT1_WITH_MM2-E-UNKNOWN-COMMAND" if stage == "cli_negative" else
                    "EXIT0_AND_POSITIVE_SMOKE_SUMMARY" if stage == "smoke" else "EXIT0")
        result[f"{stage}.exit.txt"] = f"EXIT_CODE={code} EXPECTED={expected} RESULT=PASS\n"
        result[f"{stage}_stdout.txt"] = ""
        result[f"{stage}_stderr.txt"] = ""
    result["build_stdout.txt"] = "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n"
    result["smoke_stdout.txt"] = "PASS first\nPASS second\nRESULT: 2 passed, 0 failed\n"
    result["consumer_stdout.txt"] = "CoreConsumer PASS: independent DLL\n"
    result["cli_positive_stdout.txt"] = "Completed: unit RunId=00000000-0000-0000-0000-000000000000\n"
    result["cli_negative_stderr.txt"] = "MM2-E-UNKNOWN-COMMAND: unknown action\n"
    return result


def host_files() -> dict[str, str]:
    return {"provenance.txt": prov().replace("GitHub published SHA:", "GitHub SHA:"),
            "build_exit.txt": "EXIT_CODE=0\n", "build_output.txt": "Build succeeded.\n",
            "probe_exit.txt": "EXIT_CODE=0\n", "probe_stderr.txt": "",
            "probe_stdout.txt": (
                "MONITOR_DPI_SOURCE=PER_MONITOR_AWARE_GET_DPI_FOR_WINDOW\n"
                "MONITOR_COUNT=2 MIXED_EFFECTIVE_DPI=True\n"
                "MONITOR_RECT=0,0,1920,1080 DPI=144,144 DEVICE=DISPLAY1\n"
                "MONITOR_RECT=1920,0,1680,1050 DPI=96,96 DEVICE=DISPLAY2\n"
                "HOST03_REAL_DPI_SNAPSHOT_AND_MOCK_CALLBACKS_PASS\n"
                "HOST03_REAL_CURSOR_TO_MOCK_HOST_PASS\n"
                "HOST03_STRICT_CURSOR_ORIGIN_PASS\n"
                "HOST03_CANCELLED_CURSOR_CAPTURE_DENIED\n"
                "HOST03_OS_CURSOR_SCRIPT_E2E_PASS\n"
                "HOST03_TYPED_TEXT_RECOVERY_MOCK_PASS\n"),
            "watch_exit.txt": "EXIT_CODE=0\n", "watch_stderr.txt": "",
            "watch_stdout.txt": (
                "MONITOR_DPI_SOURCE=PER_MONITOR_AWARE_GET_DPI_FOR_WINDOW\n"
                "MONITOR_COUNT=2 MIXED_EFFECTIVE_DPI=True\n"
                "MONITOR_RECT=0,0,1920,1080 DPI=144,144 DEVICE=DISPLAY1\n"
                "MONITOR_RECT=1920,0,1680,1050 DPI=96,96 DEVICE=DISPLAY2\n"
                "HOST03_REAL_DPI_DRIFT_GUARD_PASS: mock callbacks denied\n")}


def zipped(folder: Path, contents: dict[str, str], *, name="evidence.zip") -> Path:
    dest = folder / name
    with zipfile.ZipFile(dest, "w", compression=zipfile.ZIP_DEFLATED) as z:
        for path, content in contents.items():
            z.writestr(path, content)
    return dest


class VerifyOwnerEvidenceTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.dir = Path(self.temp.name)

    def test_both_good_still_never_claim_completion(self) -> None:
        r = assess(zipped(self.dir, native_files(), name="n.zip"),
                   zipped(self.dir, host_files(), name="h.zip"), SHA, TREE, True)
        self.assertEqual(r["native"]["smoke_passed"], 2)
        self.assertEqual(r["host03"]["watch"], "PASS_REPORTED")
        self.assertEqual(len(r["native"]["archive_sha256"]), 64)
        self.assertEqual(len(r["host03"]["archive_sha256"]), 64)
        self.assertEqual(r["github_ci"], "UNVERIFIED")
        self.assertIs(r["project_complete"], False)

    def test_windows_crlf_and_bom_are_supported(self) -> None:
        files = native_files()
        files["provenance.txt"] = "\ufeff" + files["provenance.txt"].replace("\n", "\r\n")
        files["smoke.exit.txt"] = files["smoke.exit.txt"].replace("\n", "\r\n")
        r = assess(zipped(self.dir, files), None, SHA, TREE, False)
        self.assertEqual(r["native"]["smoke_passed"], 2)

    def test_windows_utf16le_native_build_log_is_supported(self) -> None:
        files = native_files()
        zip_path = self.dir / "utf16.zip"
        with zipfile.ZipFile(zip_path, "w") as z:
            for name, value in files.items():
                payload = value.encode("utf-16") if name == "build_stdout.txt" else value.encode("utf-8")
                z.writestr(name, payload)
        r = assess(zip_path, None, SHA, TREE, False)
        self.assertEqual(r["native"]["smoke_passed"], 2)

    def test_windows_cp1251_environment_is_supported(self) -> None:
        files = host_files()
        zip_path = self.dir / "cp1251.zip"
        with zipfile.ZipFile(zip_path, "w") as z:
            for name, value in files.items():
                z.writestr(name, value)
            z.writestr("environment.txt", "OS: Майкрософт Windows".encode("cp1251"))
        r = assess(None, zip_path, SHA, TREE, True)
        self.assertEqual(r["host03"]["watch"], "PASS_REPORTED")

    def test_build_warnings_reject_clean_build_claim(self) -> None:
        files = native_files()
        files["build_stdout.txt"] = files["build_stdout.txt"].replace("0 Warning(s)", "2 Warning(s)")
        with self.assertRaisesRegex(EvidenceError, "BUILD_OUTPUT_UNCONFIRMED"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_native_only_reports_unexecuted_host(self) -> None:
        r = assess(zipped(self.dir, native_files()), None, SHA, TREE, False)
        self.assertEqual(r["host03"]["status"], "NOT_EXECUTED")

    def test_probe_only_never_invents_watch(self) -> None:
        files = host_files()
        for name in ("watch_exit.txt", "watch_stdout.txt", "watch_stderr.txt"):
            del files[name]
        z = zipped(self.dir, files)
        self.assertEqual(assess(None, z, SHA, TREE, False)["host03"]["watch"],
                         "NOT_EXECUTED")
        with self.assertRaisesRegex(EvidenceError, "BAD_WATCH_EXIT"):
            assess(None, z, SHA, TREE, True)

    def test_watch_required_with_no_host_zip_is_invalid(self) -> None:
        with self.assertRaisesRegex(EvidenceError, "WATCH_REQUIRED_HOST03_MISSING"):
            assess(zipped(self.dir, native_files()), None, SHA, TREE, True)

    def test_duplicated_sha_provenance_invalid(self) -> None:
        files = native_files()
        files["provenance.txt"] += f"GitHub SHA: {SHA}\n"
        with self.assertRaisesRegex(EvidenceError, "SHA_MISMATCH_OR_AMBIGUOUS"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_forged_sha_never_counts_as_pass(self) -> None:
        z = zipped(self.dir, native_files())
        with self.assertRaisesRegex(EvidenceError, "SHA_MISMATCH"):
            assess(z, None, "f" * 40, TREE, False)

    def test_wrong_git_tree_rejected(self) -> None:
        z = zipped(self.dir, host_files())
        with self.assertRaisesRegex(EvidenceError, "TREE_MISMATCH"):
            assess(None, z, SHA, "f" * 40, False)

    def test_overall_pass_cannot_hide_failed_build(self) -> None:
        files = native_files()
        files["build.exit.txt"] = "EXIT_CODE=1 EXPECTED=EXIT0 RESULT=FAIL"
        with self.assertRaisesRegex(EvidenceError, "STAGE_FAILED_build"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_missing_stage_denied(self) -> None:
        files = native_files()
        del files["cli_negative.exit.txt"]
        with self.assertRaisesRegex(EvidenceError, "BAD_STAGE_RECORD_cli_negative"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_wrong_negative_code_denied(self) -> None:
        files = native_files()
        files["cli_negative.exit.txt"] = "EXIT_CODE=0 EXPECTED=EXIT1_WITH_MM2-E-UNKNOWN-COMMAND RESULT=PASS"
        with self.assertRaisesRegex(EvidenceError, "STAGE_FAILED_cli_negative"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_smoke_count_forgery_denied(self) -> None:
        files = native_files()
        files["smoke_stdout.txt"] = "PASS only\nRESULT: 1216 passed, 0 failed\n"
        with self.assertRaisesRegex(EvidenceError, "SMOKE_COUNT_MISMATCH"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_smoke_explicit_failure_never_hidden_by_zero_summary(self) -> None:
        files = native_files()
        files["smoke_stdout.txt"] += "FAIL broken fixture\n"
        with self.assertRaisesRegex(EvidenceError, "SMOKE_HAS_EXPLICIT_FAILURE"):
            assess(zipped(self.dir, files), None, SHA, TREE, False)

    def test_watch_forged_without_drift_rejected(self) -> None:
        files = host_files()
        files["watch_stdout.txt"] = files["watch_stdout.txt"].replace(
            "HOST03_REAL_DPI_DRIFT_GUARD_PASS", "HOST03_DPI_DRIFT_NOT_OBSERVED")
        with self.assertRaisesRegex(EvidenceError, "MARKER_MISSING_OR_AMBIGUOUS_HOST03_REAL_DPI_DRIFT_GUARD_PASS"):
            assess(None, zipped(self.dir, files), SHA, TREE, True)

    def test_single_dpi_not_mixed_even_with_true_flag(self) -> None:
        files = host_files()
        files["probe_stdout.txt"] = files["probe_stdout.txt"].replace("DPI=96,96", "DPI=144,144")
        with self.assertRaisesRegex(EvidenceError, "PER_MONITOR_DPI_UNCONFIRMED"):
            assess(None, zipped(self.dir, files), SHA, TREE, False)

    def test_host_russian_build_output_is_supported(self) -> None:
        files = host_files()
        files["build_output.txt"] = "Сборка успешно завершена\n"
        r = assess(None, zipped(self.dir, files), SHA, TREE, True)
        self.assertEqual(r["host03"]["watch"], "PASS_REPORTED")

    def test_missing_real_cursor_proof_rejected(self) -> None:
        files = host_files()
        files["probe_stdout.txt"] = files["probe_stdout.txt"].replace(
            "HOST03_OS_CURSOR_SCRIPT_E2E_PASS", "HOST03_OS_CURSOR_SCRIPT_E2E_SKIPPED")
        with self.assertRaisesRegex(EvidenceError, "MARKER_MISSING_OR_AMBIGUOUS_HOST03_OS_CURSOR_SCRIPT_E2E_PASS"):
            assess(None, zipped(self.dir, files), SHA, TREE, False)

    def test_two_matching_source_hashes_report_cross_archive_consistency(self) -> None:
        r = assess(zipped(self.dir, native_files(), name="n.zip"),
                   zipped(self.dir, host_files(), name="h.zip"), SHA, TREE, True)
        self.assertEqual(r["cross_archive_source_consistency"], "PASS_REPORTED")
        self.assertEqual(r["native"]["claimed_source_sha256"], "c" * 64)
        self.assertEqual(r["host03"]["claimed_source_sha256"], "c" * 64)

    def test_different_source_zip_hash_with_same_git_tree_rejected(self) -> None:
        native = native_files()
        host = host_files()
        host["provenance.txt"] = host["provenance.txt"].replace("c" * 64, "d" * 64)
        with self.assertRaisesRegex(EvidenceError, "NATIVE_HOST03_SOURCE_SHA256_MISMATCH"):
            assess(zipped(self.dir, native, name="n.zip"),
                   zipped(self.dir, host, name="h.zip"), SHA, TREE, True)

    def test_ambiguous_source_hash_cannot_pass_provenance(self) -> None:
        native = native_files()
        native["provenance.txt"] += f"Source ZIP SHA256: {'d' * 64}\n"
        with self.assertRaisesRegex(EvidenceError, "SOURCE_HASH_MISSING_OR_AMBIGUOUS"):
            assess(zipped(self.dir, native), None, SHA, TREE, False)

    def test_three_real_monitors_with_mixed_dpi_accepted(self) -> None:
        host = host_files()
        for stage in ("probe_stdout.txt", "watch_stdout.txt"):
            host[stage] = host[stage].replace("MONITOR_COUNT=2", "MONITOR_COUNT=3")
            host[stage] = host[stage].replace(
                "DPI=96,96 DEVICE=DISPLAY2\n",
                "DPI=96,96 DEVICE=DISPLAY2\n"
                "MONITOR_RECT=-1600,0,1600,900 DPI=120,120 DEVICE=DISPLAY3\n")
        result = assess(None, zipped(self.dir, host), SHA, TREE, True)
        self.assertEqual(result["host03"]["monitor_count"], 3)

    def test_fake_monitor_count_cannot_replace_physical_records(self) -> None:
        host = host_files()
        host["probe_stdout.txt"] = host["probe_stdout.txt"].replace(
            "MONITOR_COUNT=2", "MONITOR_COUNT=3")
        with self.assertRaisesRegex(EvidenceError, "MONITOR_RECORD_COUNT_MISMATCH"):
            assess(None, zipped(self.dir, host), SHA, TREE, False)

    def test_duplicate_monitor_device_rejected(self) -> None:
        host = host_files()
        host["probe_stdout.txt"] = host["probe_stdout.txt"].replace(
            "DPI=96,96 DEVICE=DISPLAY2", "DPI=96,96 DEVICE=DISPLAY1")
        with self.assertRaisesRegex(EvidenceError, "DUPLICATE_MONITOR_DEVICE"):
            assess(None, zipped(self.dir, host), SHA, TREE, False)

    def test_pass_marker_embedded_in_warning_is_not_evidence(self) -> None:
        host = host_files()
        host["probe_stdout.txt"] = host["probe_stdout.txt"].replace(
            "HOST03_OS_CURSOR_SCRIPT_E2E_PASS\n",
            "WARN: previous HOST03_OS_CURSOR_SCRIPT_E2E_PASS not executed\n")
        with self.assertRaisesRegex(EvidenceError, "MARKER_MISSING_OR_AMBIGUOUS_HOST03_OS_CURSOR_SCRIPT_E2E_PASS"):
            assess(None, zipped(self.dir, host), SHA, TREE, False)

    def test_duplicate_pass_marker_rejected(self) -> None:
        host = host_files()
        host["probe_stdout.txt"] += "HOST03_OS_CURSOR_SCRIPT_E2E_PASS\n"
        with self.assertRaisesRegex(EvidenceError, "MARKER_MISSING_OR_AMBIGUOUS_HOST03_OS_CURSOR_SCRIPT_E2E_PASS"):
            assess(None, zipped(self.dir, host), SHA, TREE, False)

    def test_watch_mismatched_monitor_record_count_rejected(self) -> None:
        host = host_files()
        host["watch_stdout.txt"] = host["watch_stdout.txt"].replace(
            "MONITOR_COUNT=2", "MONITOR_COUNT=4")
        with self.assertRaisesRegex(EvidenceError, "MONITOR_RECORD_COUNT_MISMATCH"):
            assess(None, zipped(self.dir, host), SHA, TREE, True)

    def test_unexpected_dpi_source_is_not_physical_acceptance(self) -> None:
        host = host_files()
        host["probe_stdout.txt"] = host["probe_stdout.txt"].replace(
            "PER_MONITOR_AWARE_GET_DPI_FOR_WINDOW", "SYSTEM_AWARE_GET_DPI_FOR_MONITOR")
        with self.assertRaisesRegex(EvidenceError, "MARKER_MISSING_OR_AMBIGUOUS_MONITOR_DPI_SOURCE"):
            assess(None, zipped(self.dir, host), SHA, TREE, False)

    def test_original_source_zip_bytes_match_evidence(self) -> None:
        source = zipped(self.dir, {"README.md": "verified"}, name="source.zip")
        expected = hashlib.sha256(source.read_bytes()).hexdigest()
        native, host = native_files(), host_files()
        for files in (native, host):
            files["provenance.txt"] = files["provenance.txt"].replace("c" * 64, expected)
        r = assess(zipped(self.dir, native, name="n.zip"),
                   zipped(self.dir, host, name="h.zip"), SHA, TREE, True, source)
        self.assertEqual(r["source_zip_bytes"], "SHA256_MATCH_REPORTED")
        self.assertEqual(r["source_zip_sha256"], expected)
        self.assertIs(r["project_complete"], False)

    def test_actual_source_zip_hash_mismatch_rejected(self) -> None:
        source = zipped(self.dir, {"README.md": "wrong"}, name="source.zip")
        with self.assertRaisesRegex(EvidenceError, "SOURCE_ZIP_BYTES_MISMATCH_NATIVE"):
            assess(zipped(self.dir, native_files(), name="n.zip"), None,
                   SHA, TREE, False, source)

    def test_actual_source_must_be_zip(self) -> None:
        raw = self.dir / "source.zip"
        raw.write_bytes(b"this is not a ZIP")
        with self.assertRaisesRegex(EvidenceError, "SOURCE_ZIP_INVALID"):
            assess(zipped(self.dir, native_files(), name="n.zip"), None,
                   SHA, TREE, False, raw)

    def test_member_traversal_denied(self) -> None:
        z = zipped(self.dir, {"../overrun.txt": "attack"})
        with self.assertRaisesRegex(EvidenceError, "UNSAFE_MEMBER_PATH"):
            read_zip(z)

    def test_duplicate_member_denied(self) -> None:
        z = self.dir / "duplicate.zip"
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", UserWarning)
            with zipfile.ZipFile(z, "w") as file:
                file.writestr("provenance.txt", "a")
                file.writestr("provenance.txt", "b")
        with self.assertRaisesRegex(EvidenceError, "DUPLICATE_OR_DIRECTORY_MEMBER"):
            read_zip(z)

    def test_zip_bomb_declared_size_denied(self) -> None:
        z = zipped(self.dir, {"log.txt": "a" * 3_000_001})
        with self.assertRaisesRegex(EvidenceError, "MEMBER_TOO_LARGE"):
            read_zip(z)


if __name__ == "__main__":
    unittest.main(verbosity=2)
