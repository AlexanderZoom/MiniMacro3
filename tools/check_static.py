#!/usr/bin/env python3
"""Static source/manifest audit ONLY. Never represents a compiled/ran .NET test."""
import csv
import pathlib
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter

root = pathlib.Path(__file__).resolve().parents[1]
production = list((root/'src').rglob('*.cs')) + list((root/'tools'/'MiniMacro2.Cli').rglob('*.cs'))
failures = []
for path in production:
    source = path.read_text(encoding='utf-8')
    lines = source.splitlines()
    if len(lines) > 800:
        failures.append(f'{path.relative_to(root)}: exceeds hard 800-line limit ({len(lines)})')
    if '\t' in source:
        failures.append(f'{path.relative_to(root)}: uses tab indentation')
    if re.search(r'\bpartial\s+class\b', source):
        failures.append(f'{path.relative_to(root)}: partial class requires manual review')
    if 'System.Windows.Forms' in source or 'System.Windows.' in source:
        failures.append(f'{path.relative_to(root)}: GUI dependency prohibited')
    if 'MiniMacro2.Core' in path.parts and 'MiniMacro2.Automation' in source:
        failures.append(f'{path.relative_to(root)}: Core -> Automation forbidden')
for path in root.rglob('*.csproj'):
    try:
        project = ET.parse(path)
        references = [x.attrib.get('Include', '') for x in project.iter('ProjectReference')]
        if path.parent.name == 'MiniMacro2.Core' and references:
            failures.append('Core must not reference other projects')
        if path.parent.name == 'MiniMacro2.CoreConsumer' and any('Automation' in x for x in references):
            failures.append('Independent consumer must not reference Automation')
    except ET.ParseError as ex:
        failures.append(f'{path.relative_to(root)}: XML error {ex}')
# Explicit local source-contract guard: this is not a C# compiler, but the
# public snapshot's maintenance boolean must be backed by a real constructor
# parameter and by the live gate state, not an undeclared identifier.
gate = (root/'src'/'MiniMacro2.Core'/'Hosting'/'HostSessionAdmissionGate.cs').read_text(encoding='utf-8')
if not re.search(r'HostSessionAdmissionSnapshot\(int active, int limit, int waiting,\s*'
                 r'int waiterLimit, long refusals, bool isShutdown, bool isInMaintenance\)', gate):
    failures.append('Host gate snapshot constructor must declare its maintenance flag')
if not re.search(r'new HostSessionAdmissionSnapshot\(_active, _limit, _waiters.Count,\s*'
                 r'_waiterLimit, _refusals, _shutdown, _maintenance\)', gate):
    failures.append('Host gate snapshot must receive actual maintenance state')
allowed_statuses = {'DONE', 'IN_PROGRESS', 'TODO', 'BLOCKED'}
with (root/'Engineering'/'TASK_REGISTER.csv').open(
        encoding='utf-8-sig', newline='') as handle:
    acceptance_rows = list(csv.DictReader(handle))
ids = [row.get('id', '') for row in acceptance_rows]
if len(ids) != 76 or len(set(ids)) != 76 or any(not value for value in ids):
    failures.append('TASK_REGISTER must have exactly 76 unique acceptance IDs')
if any(row.get('status') not in allowed_statuses for row in acceptance_rows):
    failures.append('TASK_REGISTER contains a stale or unsupported status')
with (root/'Engineering'/'EXTENSION_TASK_REGISTER.csv').open(
        encoding='utf-8-sig', newline='') as handle:
    extension_rows = list(csv.DictReader(handle))
extension_ids = [row.get('id', '') for row in extension_rows]
if len(extension_ids) != len(set(extension_ids)) or any(not value for value in extension_ids):
    failures.append('EXTENSION_TASK_REGISTER IDs must be unique and nonempty')
if any(row.get('status') not in allowed_statuses for row in extension_rows):
    failures.append('EXTENSION_TASK_REGISTER contains a stale or unsupported status')
with (root/'Engineering'/'NEXT_STAGE_TASK_REGISTER.csv').open(
        encoding='utf-8-sig', newline='') as handle:
    next_stage_rows = list(csv.DictReader(handle))
next_stage_ids = [row.get('id', '') for row in next_stage_rows]
if len(next_stage_ids) != 19 or len(set(next_stage_ids)) != 19 or any(not value for value in next_stage_ids):
    failures.append('NEXT_STAGE_TASK_REGISTER must have exactly 19 unique acceptance IDs')
if any(row.get('status') not in allowed_statuses for row in next_stage_rows):
    failures.append('NEXT_STAGE_TASK_REGISTER contains a stale or unsupported status')
if any('TODO' in path.read_text(encoding='utf-8') or 'NotImplementedException' in path.read_text(encoding='utf-8')
       for path in production):
    failures.append('Production TODO or NotImplementedException requires explicit review')
if any(not path.is_file() for path in [root/'README.md', root/'docs'/'01_LANGUAGE_SPEC.md']):
    failures.append('Missing documentation')
print(f'STATIC_AUDIT source_files={len(production)} max_lines={max(map(lambda p:len(p.read_text(encoding="utf-8").splitlines()),production))} acceptance={len(ids)} issues={len(failures)}')
for failure in failures: print('FAIL:', failure)
sys.exit(1 if failures else 0)
