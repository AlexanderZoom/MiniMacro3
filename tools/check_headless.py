#!/usr/bin/env python3
"""Fail closed on new interactive permission or GUI escape hatches in headless MiniMacro2."""
from pathlib import Path
import re
import sys

root = Path(__file__).resolve().parents[1]
# Keep all checks independent of the working directory and OS.
forbidden_source = {
    'blocking console user prompt': re.compile(r'\bConsole\s*\.\s*Read(?:Line|Key)\s*\('),
    'dialog or user prompt': re.compile(r'\b(?:MessageBox|OpenFileDialog|SaveFileDialog|FolderBrowserDialog|InputBox)\s*\.'),
    'interactive dialog': re.compile(r'\bShowDialog\s*\('),
    'WinForms or WPF dependency': re.compile(r'\b(?:System\.Windows\.|Microsoft\.Win32\.OpenFileDialog)'),
    'suppressed compiler warnings': re.compile(r'#\s*pragma\s+warning\s+disable'),
}
forbidden_ci = {
    'interactive restore': re.compile(r'--interactive|RestoreInteractive\s*=\s*true'),
    'sudo invocation': re.compile(r'(?m)^\s*sudo\s+'),
    'manual approval prompt': re.compile(r'(?m)^\s*read\s+-p\b|gh\s+auth\s+login'),
}

def violations(content, patterns):
    return [name for name, pattern in patterns.items() if pattern.search(content)]

# Regression self-tests verify that each forbidden primitive is actually rejected.
control_samples = {
    'Console.ReadLine()': forbidden_source,
    'MessageBox.Show("Approve")': forbidden_source,
    'dialog.ShowDialog()': forbidden_source,
    'System.Windows.Forms.Form': forbidden_source,
    '#pragma warning disable CS0219': forbidden_source,
    'dotnet restore --interactive': forbidden_ci,
    'sudo dotnet test': forbidden_ci,
    'read -p "Approve?"': forbidden_ci,
}
for sample, patterns in control_samples.items():
    if not violations(sample, patterns):
        print('HEADLESS_SELF_TEST_FAILED:', sample)
        sys.exit(1)
failures = []
files = sorted((root / 'src').rglob('*.cs'))
files += sorted((root / 'tools/MiniMacro2.Cli').rglob('*.cs'))
for file in files:
    for issue in violations(file.read_text(encoding='utf-8'), forbidden_source):
        failures.append(f'{file.relative_to(root)}: {issue}')
for file in [root / 'scripts/ci-dotnet.sh', root / '.github/workflows/dotnet-ci.yml']:
    for issue in violations(file.read_text(encoding='utf-8'), forbidden_ci):
        failures.append(f'{file.relative_to(root)}: {issue}')
# The pipeline itself must be bounded and read-only; it must never acquire
# broad write permissions in order to work around denied host capabilities.
workflow = (root / '.github/workflows/dotnet-ci.yml').read_text(encoding='utf-8')
if 'contents: read' not in workflow or 'timeout-minutes:' not in workflow:
    failures.append('workflow lost read-only permissions or time limit')
if 'runs-on: ubuntu-24.04' not in workflow:
    failures.append('headless Linux runner must remain pinned')
print(f'HEADLESS_AUDIT source_files={len(files)} negative_controls={len(control_samples)} '
      f'issues={len(failures)}')
for failure in failures:
    print('HEADLESS_FAIL:', failure)
sys.exit(1 if failures else 0)
