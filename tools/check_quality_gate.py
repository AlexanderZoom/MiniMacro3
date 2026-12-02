#!/usr/bin/env python3
"""Fail-closed source/quality policy audit and adversarial evidence controls.

This static check does not claim that native formatting or analyzers ran.
The separate ci-native-quality.sh must execute these tools for such claims.
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
ALLOWLIST = {'MiniMacro2.Core': {'1591'}}
PROJECTS = {
    'MiniMacro2.Core', 'MiniMacro2.Automation', 'MiniMacro2.Compatibility',
    'MiniMacro2.Cli', 'MiniMacro2.Smoke', 'MiniMacro2.CoreConsumer',
    'MiniMacro2.LegacyInterop', 'MiniMacro2.DpiAcceptance', 'MiniMacro2.Storage',
    'MiniMacro2.Net48Consumer', 'MiniMacro2.Coordination', 'MiniMacro2.DiagnosticSmoke',
}


def verify_attestation(data, sha):
    """Reject assertions without every mandatory native proof and exact SHA."""
    fields = ('sha', 'restore', 'build', 'smoke', 'consumer', 'cli',
              'format_whitespace', 'format_analyzers', 'analyzers',
              'errors', 'warnings', 'failed', 'skipped')
    if any(k not in data for k in fields) or data['sha'] != sha:
        return False
    if any(data[k] != 'PASS' for k in fields[1:9]):
        return False
    if any(type(data[k]) is not int or data[k] != 0 for k in fields[9:]):
        return False
    return True


def negative_controls():
    sha = 'deadbeef' * 5
    good = dict.fromkeys(('restore', 'build', 'smoke', 'consumer', 'cli',
                          'format_whitespace', 'format_analyzers', 'analyzers'), 'PASS')
    good.update(sha=sha, errors=0, warnings=0, failed=0, skipped=0)
    assert verify_attestation(good, sha)
    variants = [
        ({**good, 'sha': 'wrong'}, sha),
        ({**good, 'format_whitespace': 'NOT_EXECUTED'}, sha),
        ({**good, 'format_analyzers': 'FAIL'}, sha),
        ({**good, 'analyzers': 'SKIPPED'}, sha),
        ({**good, 'smoke': 'PASS', 'failed': 1}, sha),
        ({**good, 'warnings': 1}, sha),
        ({**good, 'skipped': 1}, sha),
        ({k: v for k, v in good.items() if k != 'cli'}, sha),
        ({**good, 'errors': '0'}, sha),
    ]
    for datum, expected in variants:
        if verify_attestation(datum, expected):
            raise AssertionError('False PASS proof was accepted')
    return len(variants)


def audit():
    failures = []
    projects = list(ROOT.rglob('*.csproj'))
    found = {p.parent.name for p in projects}
    if found != PROJECTS:
        failures.append('Missing or extra SDK project: ' + repr(sorted(found ^ PROJECTS)))
    for project in projects:
        name = project.parent.name
        source = project.read_text(encoding='utf-8')
        if re.search(r'<(RunAnalyzersDuringBuild|EnableNETAnalyzers)>\s*false\s*</', source, re.I):
            failures.append(f'{name}: analyzers disabled')
        if re.search(r'<(WarningsNotAsErrors|NoWarn)>', source):
            matches = re.findall(r'<NoWarn>\s*([^<]+)\s*</NoWarn>', source)
            allowed = ALLOWLIST.get(name, set())
            if matches and set(re.split(r'[;,\s]+', ','.join(matches))) - allowed:
                failures.append(f'{name}: unapproved warning suppression')
            if '<WarningsNotAsErrors>' in source:
                failures.append(f'{name}: warnings exempted from errors')
    for path in list((ROOT / 'src').rglob('*.cs')) + list((ROOT / 'tools' / 'MiniMacro2.Cli').rglob('*.cs')) + list((ROOT / 'tools' / 'MiniMacro2.DpiAcceptance').rglob('*.cs')):
        source = path.read_text(encoding='utf-8')
        if re.search(r'#pragma\s+warning\s+disable|SuppressMessage\s*\(', source):
            failures.append(f'{path.relative_to(ROOT)}: undocumented local suppression')
        if re.search(r'\b(NotImplementedException|TODO|FIXME)\b', source):
            failures.append(f'{path.relative_to(ROOT)}: incomplete production logic')
        if len(source.splitlines()) > 800:
            failures.append(f'{path.relative_to(ROOT)}: handwritten production over 800 lines')
    doc = (ROOT / 'docs' / '53_NATIVE_QUALITY_AND_TRUST_GATE.md').read_text(encoding='utf-8')
    if 'CS1591' not in doc or 'public XML documentation' not in doc:
        failures.append('Core CS1591 exception is not explicitly documented')
    native = (ROOT / 'scripts' / 'ci-native-quality.sh').read_text(encoding='utf-8')
    for phrase in ('dotnet format whitespace', 'dotnet format analyzers',
                   'EnableNETAnalyzers=true', 'QUALITY_NATIVE_GATES_PASS'):
        if phrase not in native:
            failures.append('Missing native quality command: ' + phrase)
    controls = negative_controls()
    print(f'QUALITY_POLICY_AUDIT projects={len(projects)} negative_controls={controls} issues={len(failures)}')
    for msg in failures:
        print('FAIL:', msg)
    return 1 if failures else 0


if __name__ == '__main__':
    sys.exit(audit())
