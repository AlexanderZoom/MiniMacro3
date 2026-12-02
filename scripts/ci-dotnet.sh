#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

# Guard against accidentally uploading a dummy solution or deleting test projects.
for path in MiniMacro2.sln src/MiniMacro2.Core/MiniMacro2.Core.csproj \
  src/MiniMacro2.Automation/MiniMacro2.Automation.csproj \
  src/MiniMacro2.Coordination/MiniMacro2.Coordination.csproj \
  src/MiniMacro2.Storage/MiniMacro2.Storage.csproj \
  src/MiniMacro2.Compatibility/MiniMacro2.Compatibility.csproj \
  tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj \
  tools/MiniMacro2.DpiAcceptance/MiniMacro2.DpiAcceptance.csproj \
  tests/MiniMacro2.Smoke/MiniMacro2.Smoke.csproj \
  tests/MiniMacro2.CoreConsumer/MiniMacro2.CoreConsumer.csproj \
  tests/MiniMacro2.Net48Consumer/MiniMacro2.Net48Consumer.csproj \
  tests/MiniMacro2.Net48Consumer/Program.cs \
  tests/Fixtures/unknown_command.mm2 \
  tests/Fixtures/live_memory_budget.mm2 \
  Directory.Build.props \
  Engineering/TASK_REGISTER.csv \
  Engineering/NEXT_STAGE_TASK_REGISTER.csv; do
  if [[ ! -s "$path" ]]; then echo "REQUIRED_FILE_MISSING: $path" >&2; exit 2; fi
done

python3 tools/check_static.py
python3 tools/check_documentation.py
python3 tools/check_headless.py
python3 tools/check_quality_gate.py
python3 tools/check_legacy_trace.py --self-test
# Stdlib-only owner-evidence verifier negative controls do not spend Actions time.
python3 tools/test_verify_owner_evidence.py

echo "=== ACTUAL SDK ==="
dotnet --version

echo "=== RESTORE ==="
dotnet restore MiniMacro2.sln --verbosity minimal

echo "=== RELEASE BUILD ALL 9 SOLUTION PROJECTS ==="
dotnet build MiniMacro2.sln -c Release --no-restore --verbosity minimal

echo "=== SMOKE POSITIVE/NEGATIVE E2E ==="
smoke_output="$(timeout --signal=TERM --kill-after=5s 240s dotnet run --project tests/MiniMacro2.Smoke/MiniMacro2.Smoke.csproj -c Release --no-build)" || {
  printf '%s\n' "$smoke_output"
  echo 'SMOKE_TEST_EXECUTION_FAILED' >&2
  exit 1
}
printf '%s\n' "$smoke_output"
if ! grep -Eq '^RESULT: [1-9][0-9]* passed, 0 failed$' <<< "$smoke_output"; then
  echo 'SMOKE_TESTS_MISSING_OR_FAILED' >&2
  exit 1
fi

echo "=== INDEPENDENT CORE CONSUMER ==="
consumer_output="$(timeout --signal=TERM --kill-after=5s 120s dotnet run --project tests/MiniMacro2.CoreConsumer/MiniMacro2.CoreConsumer.csproj -c Release --no-build)" || {
  printf '%s\n' "$consumer_output"
  echo 'CORE_CONSUMER_EXECUTION_FAILED' >&2
  exit 1
}
printf '%s\n' "$consumer_output"
grep -Fq 'CoreConsumer PASS:' <<< "$consumer_output" || {
  echo 'CORE_CONSUMER_PASS_MARKER_MISSING' >&2
  exit 1
}

echo "=== PUBLIC CLI INTEGRATION ==="
cli_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- examples/hello.mm2)" || {
  printf '%s\n' "$cli_output"
  echo 'CLI_INTEGRATION_FAILED' >&2
  exit 1
}
printf '%s\n' "$cli_output"
grep -Fq 'Completed:' <<< "$cli_output" && grep -Eq 'RunId=[0-9a-f-]{36}' <<< "$cli_output" || {
  echo 'CLI_NOT_COMPLETED' >&2
  exit 1
}

echo "=== CLI LEXICAL DURATION PRECISION AND UNMATCHED DELIMITER ==="
syntax_positive="$(mktemp --suffix=.mm2)"
syntax_negative="$(mktemp --suffix=.mm2)"
trap 'rm -f "$syntax_positive" "$syntax_negative"' EXIT
printf 'log text(0.000499999999999999999999999s)\nlog text(0.0005s)\n' > "$syntax_positive"
syntax_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$syntax_positive")" || {
  printf '%s\n' "$syntax_output"
  echo 'CLI_DURATION_PRECISION_FAILED' >&2
  exit 1
}
if ! grep -Fxq '0ms' <<< "$syntax_output" || ! grep -Fxq '1ms' <<< "$syntax_output"; then
  printf '%s\n' "$syntax_output"
  echo 'CLI_DURATION_ROUNDING_FAILED' >&2
  exit 1
fi
printf 'log "MUST-NOT-RUN"\nlog (1 +\n' > "$syntax_negative"
set +e
syntax_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$syntax_negative" 2>&1)"
syntax_exit=$?
set -e
if [[ "$syntax_exit" != 1 ]] || ! grep -Fq 'MM2-E-LEX-PAREN' <<< "$syntax_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$syntax_error"; then
  printf '%s\n' "$syntax_error"
  echo 'CLI_UNMATCHED_PAREN_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$syntax_positive" "$syntax_negative"
echo 'CLI_SYNTAX_GATE_PASS: decimal precision and compile-time rejection'

# The CLI must not echo hostile duration suffixes or raw control characters in
# lexical diagnostics. No hosted application effects may start on compilation fail.
lexical_hostile="$(mktemp --suffix=.mm2)"
trap 'rm -f "$lexical_hostile"' EXIT
python3 - "$lexical_hostile" <<'PYLEX'
from pathlib import Path
import sys
Path(sys.argv[1]).write_text("log 'NEVER-EXECUTE'\nwait 1" + "z" * 10000 + "\n")
PYLEX
set +e
lexical_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$lexical_hostile" 2>&1)"
lexical_exit=$?
set -e
if [[ "$lexical_exit" != 1 ]] || ! grep -Fq 'MM2-E-DURATION' <<< "$lexical_error" \
    || [[ "${#lexical_error}" -gt 3000 ]] || grep -Fq 'NEVER-EXECUTE' <<< "$lexical_error"; then
  echo 'CLI_HOSTILE_DURATION_DIAGNOSTIC_FAILED' >&2
  exit 1
fi
rm -f "$lexical_hostile"
echo 'CLI_HOSTILE_LEXER_PASS: bounded redacted duration suffix and no effects'

echo "=== CLI PARSER MATRIX POSITIVE AND MULTI-ERROR NEGATIVE ==="
parser_good="$(mktemp --suffix=.mm2)"
parser_bad="$(mktemp --suffix=.mm2)"
trap 'rm -f "$parser_good" "$parser_bad"' EXIT
cat > "$parser_good" <<'MMPAR'
run Echo(3)
proc Echo(value, extra = 2) { if value + extra == 5 { log "PAR-OK" } else { log "PAR-BAD" } }
MMPAR
parser_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$parser_good")" || {
  printf '%s\n' "$parser_output"
  echo 'CLI_PARSER_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'PAR-OK' <<< "$parser_output" || grep -Fxq 'PAR-BAD' <<< "$parser_output"; then
  printf '%s\n' "$parser_output"
  echo 'CLI_PARSER_POSITIVE_TRACE_FAILED' >&2
  exit 1
fi
cat > "$parser_bad" <<'MMPAR'
log "MUST-NOT-RUN"
local a = )
local b = )
MMPAR
set +e
parser_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$parser_bad" 2>&1)"
parser_exit=$?
set -e
if [[ "$parser_exit" != 1 ]] || [[ "$(grep -c 'MM2-E-PARSE' <<< "$parser_error")" -lt 2 ]] \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$parser_error"; then
  printf '%s\n' "$parser_error"
  echo 'CLI_PARSER_MULTI_ERROR_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$parser_good" "$parser_bad"
echo 'CLI_PARSER_GATE_PASS: scoped positive and two blocked syntax errors'

echo "=== CLI STATIC FLOW POSITIVE AND DEAD-RETURN NEGATIVE ==="
flow_positive="$(mktemp --suffix=.mm2)"
flow_negative="$(mktemp --suffix=.mm2)"
trap 'rm -f "$flow_positive" "$flow_negative"' EXIT
printf 'if true { log "reachable" } else { log "unreachable" }\nwhile false { log "unreachable" }\n' > "$flow_positive"
flow_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$flow_positive")" || {
  printf '%s\n' "$flow_output"
  echo 'CLI_STATIC_FLOW_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'reachable' <<< "$flow_output" || grep -Fxq 'unreachable' <<< "$flow_output" \
    || ! grep -Fq 'Completed:' <<< "$flow_output"; then
  printf '%s\n' "$flow_output"
  echo 'CLI_STATIC_FLOW_TRACE_FAILED' >&2
  exit 1
fi
printf 'log "MUST-NOT-RUN"\nlocal x = Value()\nproc Value() { while false { return 1 } }\n' > "$flow_negative"
set +e
flow_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$flow_negative" 2>&1)"
flow_exit=$?
set -e
if [[ "$flow_exit" != 1 ]] || ! grep -Fq 'MM2-E-NOVALUE' <<< "$flow_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$flow_error"; then
  printf '%s\n' "$flow_error"
  echo 'CLI_STATIC_FLOW_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$flow_positive" "$flow_negative"
echo 'CLI_STATIC_FLOW_GATE_PASS: reachable trace and dead-return compile rejection'

echo "=== CLI CONSTANT-EXPRESSION FLOW: POSITIVE AND BINDING NEGATIVE ==="
constant_positive="$(mktemp --suffix=.mm2)"
constant_negative="$(mktemp --suffix=.mm2)"
trap 'rm -f "$constant_positive" "$constant_negative"' EXIT
printf 'if (2 + 3) == 5 and not false { log "constant-ok" } else { log "constant-bad" }\nrepeat 3 - 3 { log "constant-bad" }\n' > "$constant_positive"
constant_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$constant_positive")" || {
  printf '%s\n' "$constant_output"
  echo 'CLI_CONSTANT_FLOW_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'constant-ok' <<< "$constant_output" || grep -Fxq 'constant-bad' <<< "$constant_output" \
    || ! grep -Fq 'Completed:' <<< "$constant_output"; then
  printf '%s\n' "$constant_output"
  echo 'CLI_CONSTANT_FLOW_TRACE_FAILED' >&2
  exit 1
fi
printf 'log "MUST-NOT-RUN"\nif true and ("x" < 2) { log "bad" }\n' > "$constant_negative"
set +e
constant_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$constant_negative" 2>&1)"
constant_exit=$?
set -e
if [[ "$constant_exit" != 1 ]] || ! grep -Fq 'MM2-E-BINARY-TYPE' <<< "$constant_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$constant_error"; then
  printf '%s\n' "$constant_error"
  echo 'CLI_CONSTANT_FLOW_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$constant_positive" "$constant_negative"
echo 'CLI_CONSTANT_FLOW_GATE_PASS: exact literal flow and compile-time rejection'
echo "=== CLI CONSTANT RETURN-PATH NEGATIVE ==="
printf 'log "MUST-NOT-RUN"\nlocal x = Value()\nproc Value() { if 2 > 3 { return 1 } }\n' > "$constant_negative"
set +e
constant_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$constant_negative" 2>&1)"
constant_exit=$?
set -e
if [[ "$constant_exit" != 1 ]] || ! grep -Fq 'MM2-E-NOVALUE' <<< "$constant_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$constant_error"; then
  printf '%s\n' "$constant_error"
  echo 'CLI_CONSTANT_RETURN_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$constant_negative"
echo 'CLI_CONSTANT_RETURN_GATE_PASS: provably dead return cannot supply a value'

echo "=== CLI GUARANTEED LOOP RETURN: POSITIVE AND FLOW-TYPE NEGATIVE ==="
loop_positive="$(mktemp --suffix=.mm2)"
loop_negative="$(mktemp --suffix=.mm2)"
trap 'rm -f "$loop_positive" "$loop_negative"' EXIT
printf 'log "loop-entry"\nrepeat 1 { return }\nlog "MUST-NOT-REACH"\n' > "$loop_positive"
loop_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$loop_positive")" || {
  printf '%s\n' "$loop_output"
  echo 'CLI_COMPULSORY_LOOP_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'loop-entry' <<< "$loop_output" || grep -Fxq 'MUST-NOT-REACH' <<< "$loop_output" \
    || ! grep -Fq 'Completed:' <<< "$loop_output"; then
  printf '%s\n' "$loop_output"
  echo 'CLI_COMPULSORY_LOOP_TRACE_FAILED' >&2
  exit 1
fi
printf 'log "MUST-NOT-RUN"\nif Value() { log "bad" }\nproc Value() { repeat 1 { return 7 }\nreturn true }\n' > "$loop_negative"
set +e
loop_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$loop_negative" 2>&1)"
loop_exit=$?
set -e
if [[ "$loop_exit" != 1 ]] || ! grep -Fq 'MM2-E-CONDITION-TYPE' <<< "$loop_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$loop_error"; then
  printf '%s\n' "$loop_error"
  echo 'CLI_COMPULSORY_LOOP_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$loop_positive" "$loop_negative"
echo 'CLI_COMPULSORY_LOOP_GATE_PASS: return reachability and typed compile rejection'

echo "=== CLI STRICT UTF-8 NEGATIVE ==="
invalid_source="$(mktemp --suffix=.mm2)"
valid_bom_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source"' EXIT
printf '\377\376' > "$invalid_source"
set +e
cli_negative="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$invalid_source" 2>&1)"
cli_exit=$?
set -e
printf '%s\n' "$cli_negative"
if [[ "$cli_exit" != 2 ]] || ! grep -Fq 'MM2-E-SOURCE-ENCODING' <<< "$cli_negative"; then
  echo 'CLI_UTF8_NEGATIVE_FAILED' >&2
  exit 1
fi

echo "=== CLI UTF-8 PRECISE LOCATION AFTER CRLF AND SUPPLEMENTARY CODEPOINT ==="
printf "log '😀'\r\nlog 'ok'\n\377" > "$invalid_source"
set +e
cli_location="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$invalid_source" 2>&1)"
cli_location_exit=$?
set -e
diagnostic_source="$invalid_source"
if command -v cygpath >/dev/null 2>&1; then
  diagnostic_source="$(cygpath -m "$invalid_source")"
fi
if [[ "$cli_location_exit" != 2 ]] || ! grep -Fq "MM2-E-SOURCE-ENCODING $diagnostic_source:3:1" <<< "$cli_location" \
    || grep -Fq 'MUST-NOT-RUN' <<< "$cli_location"; then
  printf '%s\n' "$cli_location"
  echo 'CLI_UTF8_SOURCE_LOCATION_FAILED' >&2
  exit 1
fi
echo 'CLI_UTF8_SOURCE_LOCATION_PASS: exit=2, line=3, column=1'

echo "=== CLI UTF-8 BOM POSITIVE ==="
printf '\357\273\277log "BOM"\n' > "$valid_bom_source"
cli_bom="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$valid_bom_source")" || {
  echo 'CLI_UTF8_BOM_FAILED' >&2
  exit 1
}
printf '%s\n' "$cli_bom"
grep -Fq 'Completed:' <<< "$cli_bom" || { echo 'CLI_UTF8_BOM_NOT_COMPLETED' >&2; exit 1; }

echo "=== CLI NO-VALUE STATIC NEGATIVE ==="
set +e
cli_no_value="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/valueless_call.mm2 2>&1)"
cli_no_value_exit=$?
set -e
printf '%s\n' "$cli_no_value"
if [[ "$cli_no_value_exit" != 1 ]] || ! grep -Fq 'MM2-E-NOVALUE' <<< "$cli_no_value" \
    || grep -Fq 'SHOULD-NOT-RUN' <<< "$cli_no_value" \
    || grep -Fq 'UNREACHABLE-IN-COMPILE-ERROR' <<< "$cli_no_value"; then
  echo 'CLI_NO_VALUE_NEGATIVE_FAILED' >&2
  exit 1
fi

echo "=== CLI FLOW-TYPING AND PARTIAL-OPERAND NEGATIVES ==="
for case in 'partial_operand_invalid.mm2:MM2-E-BOOL-TYPE' 'local_return_invalid.mm2:MM2-E-CONDITION-TYPE' 'branch_join_invalid.mm2:MM2-E-CONDITION-TYPE' 'unicode_identifier_invalid.mm2:MM2-E-LEX'; do
  fixture="${case%%:*}"
  expected="${case#*:}"
  set +e
  output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "tests/Fixtures/$fixture" 2>&1)"
  status=$?
  set -e
  printf '%s\n' "$output"
  if [[ "$status" != 1 ]] || ! grep -Fq "$expected" <<< "$output" \
      || grep -Fq 'SHOULD-NOT-RUN' <<< "$output"; then
    echo "CLI_NEGATIVE_FAILED: $fixture" >&2
    exit 1
  fi
done

echo "=== CLI EXACT-INTEGER NEGATIVE AND POSITIVE ==="
set +e
integer_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/random_fractional_invalid.mm2 2>&1)"
integer_exit=$?
set -e
if [[ "$integer_exit" != 1 ]] || ! grep -Fq 'MM2-E-TYPE' <<< "$integer_output" \
    || grep -Fq 'SHOULD-NOT-RUN' <<< "$integer_output"; then
  printf '%s\n' "$integer_output"
  echo 'CLI_RANDOM_FRACTIONAL_NEGATIVE_FAILED' >&2
  exit 1
fi
echo 'CLI_RANDOM_FRACTIONAL_NEGATIVE_PASS: exit=1'

echo "=== CLI RUNTIME POLLING ARGUMENT NEGATIVE AND RUN CORRELATION ==="
poll_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source" "$poll_source"' EXIT
printf 'log text(waituntil(false, 1s, 0ms))\n' > "$poll_source"
set +e
poll_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$poll_source" 2>&1)"
poll_exit=$?
set -e
if [[ "$poll_exit" != 1 ]] || ! grep -Fq 'MM2-E-WAIT' <<< "$poll_output" \
    || ! grep -Eq 'RunId=[0-9a-f-]{36}' <<< "$poll_output"; then
  printf '%s\n' "$poll_output"
  echo 'CLI_POLLING_NEGATIVE_FAILED' >&2
  exit 1
fi
echo 'CLI_POLLING_NEGATIVE_PASS: exit=1 with RunId'

echo "=== CLI COMPILER RESOURCE-BUDGET NEGATIVES ==="
token_flood_source="$(mktemp --suffix=.mm2)"
diagnostic_flood_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source" "$token_flood_source" "$diagnostic_flood_source" "$poll_source"' EXIT
python3 - "$token_flood_source" "$diagnostic_flood_source" <<'PYBUDGET'
import pathlib
import sys
pathlib.Path(sys.argv[1]).write_text("x " * 200_001, encoding="utf-8")
pathlib.Path(sys.argv[2]).write_text("@" * 400, encoding="utf-8")
PYBUDGET
for case in "$token_flood_source:MM2-E-TOKEN-BUDGET" "$diagnostic_flood_source:MM2-E-DIAGNOSTIC-BUDGET"; do
  fixture="${case%%:*}"
  expected="${case#*:}"
  set +e
  output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$fixture" 2>&1)"
  status=$?
  set -e
  if [[ "$status" != 2 ]] || ! grep -Fq "$expected" <<< "$output"; then
    printf '%s\n' "$output"
    echo "CLI_RESOURCE_NEGATIVE_FAILED: $expected exit=$status" >&2
    exit 1
  fi
  echo "CLI_RESOURCE_NEGATIVE_PASS: $expected exit=2"
done

echo "=== CLI SEMANTIC DIAGNOSTIC-BUDGET NEGATIVE ==="
semantic_flood_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source" "$token_flood_source" "$diagnostic_flood_source" "$semantic_flood_source" "$poll_source"' EXIT
python3 - "$semantic_flood_source" <<'PYSEMANTIC'
import pathlib
import sys
pathlib.Path(sys.argv[1]).write_text(
    "".join(f"log missing_{i}\n" for i in range(400)), encoding="utf-8")
PYSEMANTIC
set +e
semantic_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$semantic_flood_source" 2>&1)"
semantic_exit=$?
set -e
if [[ "$semantic_exit" != 2 ]] || ! grep -Fq 'MM2-E-DIAGNOSTIC-BUDGET' <<< "$semantic_output"; then
  printf '%s\n' "$semantic_output"
  echo "CLI_SEMANTIC_BUDGET_NEGATIVE_FAILED: exit=$semantic_exit" >&2
  exit 1
fi
echo "CLI_SEMANTIC_BUDGET_PASS: exit=2"


echo "=== CLI TYPED ENTRY ARGUMENTS POSITIVE ==="
entry_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/entry_arguments.mm2 Greet --arg=string:World --arg=number:3)" || {
  printf '%s\n' "$entry_output"
  echo 'CLI_ENTRY_ARGUMENTS_POSITIVE_FAILED' >&2
  exit 1
}
printf '%s\n' "$entry_output"
if ! grep -Fxq 'World' <<< "$entry_output" || ! grep -Fxq '4' <<< "$entry_output" \
  || ! grep -Fq 'Completed:' <<< "$entry_output"; then
  echo 'CLI_ENTRY_ARGUMENTS_TRACE_FAILED' >&2
  exit 1
fi

echo "=== CLI ENTRY DEFAULTS POSITIVE ==="
default_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/entry_arguments.mm2 Greet --arg=string:Default)" || {
  printf '%s\n' "$default_output"
  echo 'CLI_ENTRY_DEFAULT_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'Default' <<< "$default_output" || ! grep -Fxq '3' <<< "$default_output"; then
  echo 'CLI_ENTRY_DEFAULT_TRACE_FAILED' >&2
  exit 1
fi

echo "=== CLI BOOLEAN AND DURATION ENTRY POSITIVE ==="
waiter_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/entry_arguments.mm2 Waiter --arg=bool:true --arg=duration:1ms)" || {
  printf '%s\n' "$waiter_output"
  echo 'CLI_ENTRY_TYPED_VALUES_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'tick' <<< "$waiter_output" || ! grep -Fq 'Completed:' <<< "$waiter_output"; then
  echo 'CLI_ENTRY_TYPED_VALUES_TRACE_FAILED' >&2
  exit 1
fi

echo "=== CLI ENTRY ARGUMENT NEGATIVES ==="
for case in 'Greet:1:MM2-E-ENTRY-ARGS' 'Greet --arg=string:ok --arg=number:3 --arg=number:4:1:MM2-E-ENTRY-ARGS' 'Greet --arg=number:NaN:2:MM2-E-CLI-ARG' 'Greet --arg=duration:-1s:2:MM2-E-CLI-ARG' 'Waiter --arg=bool:TRUE:2:MM2-E-CLI-ARG'; do
  # Colon appears inside typed values; take exit/error expectations from the final two fields.
  expected="${case##*:}"
  prefix="${case%:*}"
  expected_exit="${prefix##*:}"
  arguments="${prefix%:*}"
  read -r -a cli_args <<< "$arguments"
  set +e
  output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- tests/Fixtures/entry_arguments.mm2 "${cli_args[@]}" 2>&1)"
  status=$?
  set -e
  if [[ "$status" != "$expected_exit" ]] || ! grep -Fq "$expected" <<< "$output" \
      || grep -Fq 'Completed:' <<< "$output"; then
    printf '%s\n' "$output"
    echo "CLI_ENTRY_ARGUMENTS_NEGATIVE_FAILED: $case exit=$status" >&2
    exit 1
  fi
  echo "CLI_ENTRY_ARGUMENTS_NEGATIVE_PASS: exit=$status error=$expected"
done

echo "=== CLI HOST OPERATION AND REQUESTED WAIT QUOTAS ==="
quota_source="$(mktemp --suffix=.mm2)"
wait_quota_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source" "$token_flood_source" "$diagnostic_flood_source" "$semantic_flood_source" "$poll_source" "$quota_source" "$wait_quota_source"' EXIT
printf 'log "one"\nlog "two"\n' > "$quota_source"
printf 'wait 20ms\nlog "unreachable"\n' > "$wait_quota_source"
set +e
quota_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$quota_source" --max-host-ops=1 2>&1)"
quota_exit=$?
wait_quota_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$wait_quota_source" --max-wait-ms=10 2>&1)"
wait_quota_exit=$?
invalid_quota_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$quota_source" --max-host-ops=0 2>&1)"
invalid_quota_exit=$?
set -e
if [[ "$quota_exit" != 1 ]] || ! grep -Fq 'MM2-E-HOST-BUDGET' <<< "$quota_output" \
    || [[ "$(grep -Fxc 'one' <<< "$quota_output")" != 1 ]] || grep -Fxq 'two' <<< "$quota_output"; then
  printf '%s\n' "$quota_output"
  echo 'CLI_HOST_QUOTA_NEGATIVE_FAILED' >&2
  exit 1
fi
if [[ "$wait_quota_exit" != 1 ]] || ! grep -Fq 'MM2-E-WAIT-BUDGET' <<< "$wait_quota_output" \
    || grep -Fq 'unreachable' <<< "$wait_quota_output"; then
  printf '%s\n' "$wait_quota_output"
  echo 'CLI_WAIT_QUOTA_NEGATIVE_FAILED' >&2
  exit 1
fi
if [[ "$invalid_quota_exit" != 2 ]] || ! grep -Fq 'MM2-E-CLI-ARG' <<< "$invalid_quota_output"; then
  printf '%s\n' "$invalid_quota_output"
  echo 'CLI_QUOTA_VALIDATION_FAILED' >&2
  exit 1
fi
quota_positive="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$quota_source" --max-host-ops=2)" || {
  printf '%s\n' "$quota_positive"
  echo 'CLI_HOST_QUOTA_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'one' <<< "$quota_positive" || ! grep -Fxq 'two' <<< "$quota_positive" \
    || ! grep -Fq 'Completed:' <<< "$quota_positive"; then
  printf '%s\n' "$quota_positive"
  echo 'CLI_HOST_QUOTA_POSITIVE_TRACE_FAILED' >&2
  exit 1
fi
echo 'CLI_HOST_QUOTAS_PASS: positive and negative exit codes verified'

echo "=== CLI LIVE MEMORY POSITIVE, NEGATIVE, ARGUMENT VALIDATION ==="
memory_fixture="tests/Fixtures/live_memory_budget.mm2"
set +e
memory_denied="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$memory_fixture" --max-live-bytes=5 --trace 2>&1)"
memory_denied_exit=$?
bindings_denied="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$memory_fixture" --max-live-bindings=1 2>&1)"
bindings_denied_exit=$?
invalid_memory="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$memory_fixture" --max-live-bytes=0 2>&1)"
invalid_memory_exit=$?
duplicate_memory="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$memory_fixture" --max-live-bytes=6 --max-live-bytes=6 2>&1)"
duplicate_memory_exit=$?
set -e
if [[ "$memory_denied_exit" != 1 ]] || ! grep -Fq 'MM2-E-MEMORY-BUDGET' <<< "$memory_denied" \
    || grep -Fxq 'memory-ok' <<< "$memory_denied" \
    || ! grep -Fq 'peakStringBytes=3' <<< "$memory_denied"; then
  printf '%s\n' "$memory_denied"
  echo 'CLI_MEMORY_BYTES_NEGATIVE_FAILED' >&2
  exit 1
fi
if [[ "$bindings_denied_exit" != 1 ]] || ! grep -Fq 'MM2-E-MEMORY-BUDGET' <<< "$bindings_denied" \
    || grep -Fxq 'memory-ok' <<< "$bindings_denied"; then
  printf '%s\n' "$bindings_denied"
  echo 'CLI_MEMORY_BINDINGS_NEGATIVE_FAILED' >&2
  exit 1
fi
for invalid in "$invalid_memory_exit:$invalid_memory" "$duplicate_memory_exit:$duplicate_memory"; do
  if [[ "${invalid%%:*}" != 2 ]] || [[ "$invalid" != *'MM2-E-CLI-ARG'* ]]; then
    echo 'CLI_MEMORY_OPTION_VALIDATION_FAILED' >&2
    exit 1
  fi
done
memory_allowed="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$memory_fixture" --max-live-bytes=6 --max-live-bindings=2 --trace)" || {
  printf '%s\n' "$memory_allowed"
  echo 'CLI_MEMORY_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fxq 'memory-ok' <<< "$memory_allowed" \
    || ! grep -Fq 'Completed:' <<< "$memory_allowed" \
    || ! grep -Fq 'peakStringBytes=6' <<< "$memory_allowed" \
    || ! grep -Fq 'peakBindings=2' <<< "$memory_allowed"; then
  printf '%s\n' "$memory_allowed"
  echo 'CLI_MEMORY_USAGE_FAILED' >&2
  exit 1
fi
echo 'CLI_MEMORY_GATE_PASS: positive, negative, binding cap and option validation'

echo "=== CLI SAFE OPT-IN TRACE AND RESOURCE USAGE ==="
trace_source="$(mktemp --suffix=.mm2)"
trap 'rm -f "$invalid_source" "$valid_bom_source" "$token_flood_source" "$diagnostic_flood_source" "$semantic_flood_source" "$poll_source" "$quota_source" "$wait_quota_source" "$trace_source"' EXIT
printf 'log "secret_987"\nwait 1ms\n' > "$trace_source"
trace_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$trace_source" --trace)" || {
  printf '%s\n' "$trace_output"
  echo 'CLI_TRACE_POSITIVE_FAILED' >&2
  exit 1
}
if ! grep -Fq 'TRACE LogAttempt' <<< "$trace_output" \
    || ! grep -Fq 'TRACE WaitCompleted' <<< "$trace_output" \
    || ! grep -Fq 'TRACE_SUMMARY events=7 truncated=False' <<< "$trace_output" \
    || ! grep -Fq 'hostOps=2' <<< "$trace_output" \
    || ! grep -Fq 'hostCompleted=2' <<< "$trace_output" \
    || ! grep -Fq 'actions=0 functions=0 waits=1 logs=1' <<< "$trace_output" \
    || grep -E '^TRACE .*secret_987' <<< "$trace_output"; then
  printf '%s\n' "$trace_output"
  echo 'CLI_TRACE_OUTPUT_FAILED' >&2
  exit 1
fi
set +e
trace_invalid="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$trace_source" --trace --trace 2>&1)"
trace_invalid_exit=$?
set -e
if [[ "$trace_invalid_exit" != 2 ]] || ! grep -Fq 'MM2-E-CLI-ARG' <<< "$trace_invalid"; then
  printf '%s\n' "$trace_invalid"
  echo 'CLI_TRACE_DUPLICATE_NEGATIVE_FAILED' >&2
  exit 1
fi
printf 'CLI_TRACE_GATE_PASS: opt-in safe metadata, usage and duplicate flag rejection\n'


echo "=== CLI SEMANTIC MATRIX POSITIVE AND NEGATIVE ==="
sem_good="$(mktemp --suffix=.mm2)"
sem_bad="$(mktemp --suffix=.mm2)"
trap 'rm -f "$sem_good" "$sem_bad"' EXIT
cat > "$sem_good" <<'MMSEM'
local n = 1
if true { local n = 3
log text(n) }
log text(n)
proc Add(a, b = 4) { return a + b }
log text(Add(3))
MMSEM
sem_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$sem_good")" || {
  printf '%s\n' "$sem_output"
  echo 'CLI_SEM_POSITIVE_FAILED' >&2
  exit 1
}
if [[ "$(printf '%s\n' "$sem_output" | grep -Ec '^(3|1|7)$')" != 3 ]]; then
  printf '%s\n' "$sem_output"
  echo 'CLI_SEM_POSITIVE_TRACE_FAILED' >&2
  exit 1
fi
cat > "$sem_bad" <<'MMSEM'
log "SHOULD-NOT-RUN"
local x = 1 + "wrong"
if 1 { log "SHOULD-NOT-RUN" }
MMSEM
set +e
sem_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$sem_bad" 2>&1)"
sem_exit=$?
set -e
if [[ "$sem_exit" != 1 ]] || ! grep -Fq 'MM2-E-BINARY-TYPE' <<< "$sem_error" \
  || ! grep -Fq 'MM2-E-CONDITION-TYPE' <<< "$sem_error" \
  || grep -Fxq 'SHOULD-NOT-RUN' <<< "$sem_error"; then
  printf '%s\n' "$sem_error"
  echo 'CLI_SEM_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$sem_good" "$sem_bad"
echo 'CLI_SEMANTIC_MATRIX_GATE_PASS: lexical scopes, typed defaults and blocked invalid program'



# RUN000092: exact CLI traces and host-budget denial, independently of test assemblies.
echo '=== CLI EXECUTION MATRIX POSITIVE AND HOST BUDGET NEGATIVE ==='
exe_good="$(mktemp --suffix=.mm2)"
exe_bad="$(mktemp --suffix=.mm2)"
trap 'rm -f "$exe_good" "$exe_bad"' EXIT
cat > "$exe_good" <<'MMEXE'
log 'first'
run Nested()
log 'last'
proc Nested() { log 'inner' }
MMEXE
exe_output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$exe_good")" || {
  printf '%s\n' "$exe_output"
  echo 'CLI_EXE_NESTED_POSITIVE_FAILED' >&2
  exit 1
}
exe_trace="$(printf '%s\n' "$exe_output" | grep -E '^(first|inner|last)$')"
if [[ "$exe_trace" != $'first\ninner\nlast' ]] || ! grep -Fq 'Completed:' <<< "$exe_output"; then
  printf '%s\n' "$exe_output"
  echo 'CLI_EXE_NESTED_ORDER_FAILED' >&2
  exit 1
fi
printf 'log "allowed"\nlog "NOT_EXECUTED"\n' > "$exe_bad"
set +e
exe_failure="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$exe_bad" --max-host-ops=1 2>&1)"
exe_exit=$?
set -e
if [[ "$exe_exit" != 1 ]] || ! grep -Fq 'MM2-E-HOST-BUDGET' <<< "$exe_failure" \
    || ! grep -Fxq 'allowed' <<< "$exe_failure" || grep -Fxq 'NOT_EXECUTED' <<< "$exe_failure"; then
  printf '%s\n' "$exe_failure"
  echo 'CLI_EXE_HOST_BUDGET_NEGATIVE_FAILED' >&2
  exit 1
fi
rm -f "$exe_good" "$exe_bad"
echo 'CLI_EXECUTION_MATRIX_GATE_PASS: ordered nested procedure and no effects after host limit'


# A legacy XML document may never run through the new-language CLI, even when
# it contains strings resembling valid MiniMacro2 source code.
legacy_xml="$(mktemp --suffix=.xml)"
trap 'rm -f "$legacy_xml"' EXIT
printf '<Macro><Main>log "MUST-NOT-RUN"</Main></Macro>\n' > "$legacy_xml"
set +e
legacy_error="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "$legacy_xml" 2>&1)"
legacy_exit=$?
set -e
if [[ "$legacy_exit" != 2 ]] || ! grep -Fq 'MM2-E-LEGACY-ROUTE' <<< "$legacy_error" \
    || grep -Fxq 'MUST-NOT-RUN' <<< "$legacy_error"; then
  echo 'CLI_LEGACY_ROUTING_GUARD_FAILED' >&2
  printf '%s\n' "$legacy_error"
  exit 1
fi
rm -f "$legacy_xml"
echo 'CLI_LEGACY_ROUTING_GATE_PASS: historical XML rejected without evaluation'


# Documentation examples remain a behavioral part of the shipped API.
echo "=== DOCUMENTED CLI EXAMPLES AND NEGATIVE EXIT CODES ==="
quickstart="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- examples/hello.mm2)" || {
  printf '%s\n' "$quickstart"; echo 'DOC_QUICKSTART_FAILED' >&2; exit 1;
}
for text in 'Count: 1' 'Count: 2' 'Count: 3' 'Completed:'; do
  if ! grep -Fq "$text" <<< "$quickstart"; then
    printf '%s\n' "$quickstart"; echo 'DOC_QUICKSTART_TRACE_FAILED' >&2; exit 1;
  fi
done
for item in 'unknown_command:MM2-E-UNKNOWN-COMMAND' 'invalid_type:MM2-E-BINARY-TYPE' 'invalid_syntax:MM2-E-PARSE'; do
  file="${item%%:*}"; code="${item#*:}"
  set +e
  output="$(dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release --no-build -- "examples/negative/${file}.mm2" 2>&1)"
  result=$?
  set -e
  if [[ "$result" != 1 ]] || ! grep -Fq "$code" <<< "$output" \
      || grep -Fxq 'NEVER-RUN' <<< "$output"; then
    printf '%s\n' "$output"; echo 'DOC_NEGATIVE_EXAMPLE_FAILED' >&2; exit 1
  fi
done
echo 'DOC_CLI_EXAMPLES_PASS: quickstart positive and three negative diagnostic gates'

bash scripts/ci-native-quality.sh

echo 'FULL_LINUX_CI_PASS (build, smoke, negative, CoreConsumer, CLI and documented fixtures)'
