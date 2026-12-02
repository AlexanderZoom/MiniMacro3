#!/usr/bin/env bash
# Execute only after restore, build, executable Smoke, independent consumer and CLI succeed.
set -euo pipefail
cd "$(dirname "$0")/.."

echo '=== NATIVE QUALITY: ALL PROJECTS, TREAT COMPILER WARNINGS AS ERRORS ==='
dotnet build MiniMacro2.sln -c Release --no-restore --verbosity minimal \
  -warnaserror -p:EnableNETAnalyzers=true -p:RunAnalyzersDuringBuild=true

echo '=== NATIVE QUALITY: FULL SOLUTION WHITESPACE ==='
if ! dotnet format whitespace MiniMacro2.sln --verify-no-changes --no-restore --verbosity minimal; then
  echo 'QUALITY_FORMAT_WHITESPACE_FAIL: preserving safe formatter proposal for review' >&2
  dotnet format whitespace MiniMacro2.sln --no-restore --verbosity minimal
  git diff --binary > format_whitespace.patch
  test -s format_whitespace.patch || echo 'FORMATTER_PROPOSAL_UNAVAILABLE' >&2
  exit 2
fi

echo '=== NATIVE QUALITY: FULL SOLUTION ANALYZER DIAGNOSTICS ==='
if ! dotnet format analyzers MiniMacro2.sln --verify-no-changes --no-restore --verbosity minimal; then
  echo 'QUALITY_ANALYZER_FORMAT_FAIL: preserving safe formatter proposal for review' >&2
  dotnet format analyzers MiniMacro2.sln --no-restore --verbosity minimal
  git diff --binary > format_analyzers.patch
  exit 2
fi

echo 'QUALITY_NATIVE_GATES_PASS: compiler warnings-as-errors, Roslyn analyzer build, full-solution whitespace and analyzer format'
