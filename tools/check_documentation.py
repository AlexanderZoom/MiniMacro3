#!/usr/bin/env python3
"""Fail closed when source diagnostic codes, language grammar or examples drift."""
from pathlib import Path
import re
import sys
root=Path(__file__).resolve().parent.parent
failures=[]
def check(ok, msg):
    if not ok: failures.append(msg)
ref=(root/'docs/DIAGNOSTIC_REFERENCE.md').read_text(encoding='utf-8')
all_cs=list((root/'src').rglob('*.cs'))+list((root/'tools/MiniMacro2.Cli').rglob('*.cs'))
codes=set().union(*(set(re.findall(r'(MM2-E-[A-Z0-9-]+)',p.read_text(encoding='utf-8'))) for p in all_cs))
documented=set(re.findall(r'`(MM2-E-[A-Z0-9-]+)`',ref))
for code in sorted(codes-documented): failures.append('Undocumented shipped diagnostic '+code)
for code in sorted(documented-codes): failures.append('No shipped literal diagnostic '+code)
# A documentation row must name the code and give an explanation; not a stray inline reference.
rows=set(re.findall(r'^\| `(MM2-E-[A-Z0-9-]+)` \| (?!\s*\|)(.+?) \|$',ref,re.M))
row_codes={x[0] for x in rows}
for code in sorted(codes-row_codes): failures.append('Missing explained diagnostic table row '+code)
spec=(root/'docs/01_LANGUAGE_SPEC.md').read_text(encoding='utf-8')
lexer=(root/'src/MiniMacro2.Core/Syntax/Lexer.cs').read_text(encoding='utf-8')
keywords=set(re.findall(r'"([a-z]+)"',lexer.split('LanguageKeywords =',1)[1].split('};',1)[0]))
for word in sorted(keywords):
    check(bool(re.search(r'\b'+re.escape(word)+r'\b',spec)), 'Grammar keyword absent in spec: '+word)
# Concrete grammar constructs must have an explained table row, not merely
# a keyword mention. The executable suite independently covers every AST type.
grammar=(root/'docs/52_COMPLETE_GRAMMAR_MATRIX.md').read_text(encoding='utf-8')
for source in ('Ast.Statements.cs','Ast.Expressions.cs'):
    ast=(root/'src/MiniMacro2.Core/Syntax'/source).read_text(encoding='utf-8')
    for name in re.findall(r'public sealed class (\w+) : (?:Statement|Expression)\b',ast):
        check(bool(re.search(r'^\| `'+re.escape(name)+r'` \|',grammar,re.M)),
              'Grammar AST type missing in documented table: '+name)
for op in ('or','and','==','!=','<','<=','>','>=','+','-','*','/','%','not'):
    check('`'+op+'`' in grammar, 'Grammar operator not documented: '+op)
index=(root/'docs/51_EXECUTABLE_DOCUMENTATION_GATE.md').read_text(encoding='utf-8')
examples=sorted((root/'examples').rglob('*.mm2'))
expected={'hello.mm2','plugin.mm2','cookbook.mm2','negative/unknown_command.mm2','negative/invalid_type.mm2','negative/invalid_syntax.mm2'}
for p in examples:
    relative=p.relative_to(root/'examples').as_posix()
    check(relative in expected, 'Unreviewed example (not in run fixture manifest): '+relative)
    check('examples/'+relative in index, 'Example missing from docs: '+relative)
for relative in expected:
    check((root/'examples'/relative).is_file(), 'Missing executable example '+relative)
check(len(examples)==len(expected), 'Example manifest does not cover all examples')
for name in ['IMPLEMENTATION_GUIDE.md','DIAGNOSTIC_REFERENCE.md','01_LANGUAGE_SPEC.md','03_USER_GUIDE.md',
             '48_HOST_MATRIX_PHYSICAL_DESKTOP_CONTRACT.md','49_LEGACY_ENGINE_ROUTING_AND_MIGRATION_GATES.md',
             '50_STABLE_COMMAND_RENAME_ATOMIC_REFACTOR.md']:
    check((root/'docs'/name).is_file(), 'Missing canonical guide '+name)
print(f'DOC_AUDIT shipped_codes={len(codes)} documented_rows={len(row_codes)} keywords={len(keywords)} examples={len(examples)} issues={len(failures)}')
for problem in failures: print('DOC_FAIL:',problem)
sys.exit(1 if failures else 0)
