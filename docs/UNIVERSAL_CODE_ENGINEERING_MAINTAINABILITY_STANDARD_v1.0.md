# UNIVERSAL CODE ENGINEERING & MAINTAINABILITY STANDARD

**Version:** 1.0  
**Status:** Normative Addendum  
**Applicability:** Any software development project, programming language, framework, repository, or architecture.

---

# 1. Purpose

This document defines mandatory engineering constraints for implementation work performed under the primary project specification.

Its purpose is to ensure that generated and modified code remains:

- readable;
- modular;
- maintainable;
- testable;
- extensible;
- replaceable;
- debuggable;
- reviewable;
- safe to update;
- resistant to uncontrolled growth and architectural degradation.

This document specifically exists to prevent:

- extremely large source files;
- God Objects / God Classes;
- giant services, managers, controllers, ViewModels, modules, or components;
- unrelated functionality accumulating in the same file;
- architectural coupling that makes future changes dangerous;
- duplication instead of reuse;
- hidden dependencies;
- fragile modifications where one change breaks unrelated functionality;
- artificial splitting that changes file count but does not improve architecture;
- code that technically works but becomes impractical to maintain.

Functional correctness alone is NOT sufficient for task completion.

Maintainability is a mandatory part of correctness.

---

# 2. Requirement terminology

The following terms are normative:

**MUST** — mandatory requirement.

**MUST NOT** — prohibited.

**SHOULD** — expected unless there is a concrete technical reason not to follow it.

**SHOULD NOT** — normally prohibited unless justified.

**MAY** — optional.

When this document conflicts with an explicit requirement of the primary project specification, the explicit project requirement takes precedence.

Otherwise, this standard applies automatically.

The implementation agent MUST NOT invent an exception to a MUST or MUST NOT requirement merely for convenience.

---

# 3. General engineering rule

Code MUST be divided according to:

- responsibility;
- domain;
- layer;
- feature;
- component boundary;
- ownership of state;
- ownership of behavior.

Code MUST NOT be divided merely to satisfy numerical file-size limits.

A system consisting of many small files containing tightly coupled fragments of one God Object is still considered a violation.

The goal is architectural decomposition, not cosmetic file splitting.

---

# 4. Source-file size limits

For ordinary handwritten production source code:

### Preferred size

A source file SHOULD remain below:

**300 lines**

### Refactoring threshold

A source file exceeding:

**500 lines**

SHOULD trigger an architectural review and decomposition where reasonable.

### Hard limit

A handwritten production source file MUST NOT exceed:

**800 lines**

unless the primary specification explicitly defines an exception.

The implementation agent MUST NOT silently exceed this limit.

If a file approaches the hard limit, functionality MUST be decomposed into coherent components before additional unrelated functionality is added.

Files MUST NOT be allowed to grow indefinitely because:

> "the existing code is already there."

Existing architectural debt is not justification for increasing that debt.

---

# 5. Exceptions to source-file limits

The numerical file-size limits MAY be relaxed for inherently declarative or machine-produced artifacts such as:

- generated code;
- generated parsers;
- generated API clients;
- database migrations;
- generated serialization models;
- generated protocol definitions;
- machine-generated bindings;
- large static lookup tables;
- vendor code;
- third-party code;
- lock files;
- generated UI resources;
- generated designer files.

Generated code MUST be clearly distinguishable from manually maintained production code.

Generated code MUST NOT be manually expanded into a dumping ground for application logic.

A manually written file MUST NOT be labeled "generated" merely to avoid this standard.

---

# 6. Line-count interpretation

Line limits apply to normally formatted source code.

The implementation MUST NOT evade file-size requirements through:

- minification;
- placing multiple statements on one line;
- removing whitespace;
- removing useful formatting;
- collapsing code into unreadable expressions;
- excessive use of regions;
- excessive use of local functions;
- excessive use of nested anonymous functions.

Code SHOULD be evaluated after application of the language's normal formatter.

---

# 7. One responsibility per component

Each significant type, class, module, service, function group, or component MUST have a coherent responsibility.

A component MUST NOT become responsible simultaneously for unrelated concerns such as:

- storage;
- UI rendering;
- networking;
- validation;
- business rules;
- compilation;
- serialization;
- logging;
- plugin management;
- configuration;
- execution;
- persistence.

Where responsibilities are independently changeable, they SHOULD normally be independently represented.

---

# 8. God Objects are prohibited

The following architectural pattern is prohibited:

```text
ApplicationManager
    LoadProject
    SaveProject
    RenderUI
    ValidateData
    ExecuteGraph
    CompileCode
    ManagePlugins
    HandleNetwork
    WriteLogs
    ReadSettings
    UpdateDatabase
    ExportProject
    ...
```

Large generic classes with names such as:

```text
Manager
Helper
Utils
Common
CoreService
MainService
ApplicationService
Global
Everything
Processor
Engine
Controller
```

MUST NOT become uncontrolled containers for unrelated behavior.

Such names are not themselves prohibited.

Their scope MUST simply remain explicit and coherent.

---

# 9. Type and class size

A normal handwritten class/type SHOULD generally remain below approximately:

**300 lines**

A type exceeding approximately:

**500 lines**

SHOULD be reviewed for decomposition.

A type MUST NOT be allowed to grow indefinitely simply because its methods have been moved into multiple files.

---

# 10. Artificial use of partial classes is prohibited

Language features equivalent to C# `partial class` MUST NOT be used merely to disguise an oversized class.

For example, replacing:

```text
MegaService.cs
7000 lines
```

with:

```text
MegaService.Loading.cs
MegaService.Rendering.cs
MegaService.Network.cs
MegaService.Database.cs
MegaService.Validation.cs
MegaService.Serialization.cs
```

while retaining one giant class and one giant state space does NOT satisfy this standard.

Partial types MAY be used where architecturally appropriate, including:

- generated code integration;
- framework-required patterns;
- clearly cohesive UI definitions;
- intentionally separated representations of one coherent responsibility.

---

# 11. Function and method size

Functions and methods SHOULD normally remain below:

**40 lines**

Methods exceeding:

**60 lines**

SHOULD be reviewed for decomposition.

Methods exceeding:

**80 lines**

MUST have a strong structural reason to remain intact.

Large methods MUST NOT be created merely because the implementation agent finds them easier to generate.

Methods SHOULD express one meaningful operation at one abstraction level.

---

# 12. Complexity limits

Cyclomatic complexity SHOULD normally remain:

**≤ 10 per function**

Complexity above:

**15**

SHOULD trigger decomposition or explicit review.

Deeply nested control flow SHOULD be avoided.

Normal nesting SHOULD remain:

**≤ 3 levels**

More than:

**4 levels**

SHOULD normally be refactored using techniques such as:

- guard clauses;
- extracted methods;
- strategy objects;
- state machines;
- polymorphism;
- explicit pipeline stages.

---

# 13. Function parameters

Functions SHOULD generally have no more than:

**5 parameters**

Functions with more than:

**7 parameters**

SHOULD normally use:

- a parameter object;
- a configuration object;
- a domain object;
- another explicit structured representation.

Boolean parameter collections such as:

```text
Execute(true, false, true, false, true)
```

SHOULD NOT be used.

Prefer explicit semantic types or options.

---

# 14. File ownership

Each normal source file SHOULD contain one primary logical unit.

Where the language uses explicit top-level types, normally:

**one primary top-level type per file**

is preferred.

File names SHOULD correspond to their primary responsibility or primary type.

Unrelated types MUST NOT be accumulated into generic files merely to reduce file count.

---

# 15. Architecture boundaries

Architectural layers and modules MUST have explicit responsibilities.

Code SHOULD depend toward stable abstractions rather than arbitrarily across the repository.

Cross-layer dependencies MUST NOT be introduced merely because accessing another component directly is easier.

Circular dependencies between modules SHOULD be treated as architectural defects.

New dependencies MUST be intentional.

---

# 16. Thin orchestration

High-level coordinators MAY orchestrate lower-level components.

However, orchestration components SHOULD remain thin.

For example:

```text
ProjectService
    -> ProjectLoader
    -> ProjectValidator
    -> ProjectCompiler
    -> ProjectExecutor
```

is preferable to implementing all four responsibilities directly inside `ProjectService`.

The orchestrator coordinates behavior.

It SHOULD NOT absorb the implementation of all subordinate systems.

---

# 17. No dumping-ground files

Existing files MUST NOT become default destinations for new functionality merely because they already exist.

Before adding significant functionality, the implementation agent MUST determine:

1. which subsystem owns the behavior;
2. which component owns the relevant state;
3. whether an existing abstraction is appropriate;
4. whether a new cohesive component is warranted.

Files named:

```text
Utils
Helpers
Misc
Common
Shared
Extensions
General
```

MUST NOT be used as unrestricted dumping grounds.

---

# 18. Duplication

Copy-paste implementation SHOULD NOT be used when behavior represents the same semantic operation.

Duplicated business logic MUST be consolidated where practical.

However, abstraction MUST NOT be introduced merely because two short pieces of code happen to look similar.

Abstraction SHOULD follow shared semantics, not superficial textual similarity.

---

# 19. Separation of concerns

The implementation SHOULD separate, where applicable:

- domain logic;
- application orchestration;
- persistence;
- infrastructure;
- presentation/UI;
- transport/API;
- serialization;
- configuration;
- external integrations.

Framework-specific requirements MAY alter exact layer boundaries.

The underlying separation of responsibilities remains mandatory.

---

# 20. Public contracts

Public APIs, interfaces, serialized formats, persistent data formats, protocol contracts, and externally consumed behavior MUST NOT be changed accidentally.

Breaking changes MUST be intentional.

When compatibility is required, the implementation MUST preserve it or provide an explicit migration path.

---

# 21. Change locality

A normal feature change SHOULD affect the smallest coherent architectural area possible.

A minor feature SHOULD NOT require modification of dozens of unrelated components.

If a small requirement forces widespread unrelated changes, the implementation agent SHOULD inspect whether the architecture has excessive coupling.

---

# 22. Existing large files

When modifying an existing file that already violates this standard:

The implementation agent MUST NOT make the violation substantially worse.

If practical within the task scope, touched functionality SHOULD be decomposed.

However, a narrowly scoped change MUST NOT trigger an uncontrolled repository-wide rewrite unless such refactoring is necessary for correctness.

The preferred strategy is:

**do not increase architectural debt; reduce it locally where safe.**

---

# 23. Refactoring safety

Refactoring MUST preserve externally observable behavior unless behavioral change is explicitly required.

Large architectural refactoring MUST NOT be mixed unnecessarily with unrelated feature development.

Prefer incremental transformations that remain buildable and testable.

---

# 24. Updateability requirement

Code MUST be structured so that future modification of one feature does not require understanding the entire application.

Important subsystems SHOULD expose explicit boundaries.

Internal implementation details SHOULD remain encapsulated.

State ownership MUST be understandable.

Hidden global dependencies SHOULD be avoided.

---

# 25. Global mutable state

Uncontrolled global mutable state SHOULD NOT be introduced.

Shared state MUST have clear ownership and lifecycle.

Global service locators and implicit dependency access SHOULD NOT replace explicit dependency relationships without a strong architectural reason.

---

# 26. Dependency injection

Where appropriate for the language and architecture, dependencies SHOULD be explicit.

Dependency injection MAY be used.

However, excessive abstraction and one-interface-per-class patterns MUST NOT be introduced mechanically.

Interfaces SHOULD represent meaningful boundaries, contracts, replaceable implementations, or testing seams.

---

# 27. Error handling

Errors MUST NOT be silently swallowed.

Empty error handlers are prohibited unless explicitly justified.

Equivalent patterns to:

```text
try
{
    ...
}
catch
{
}
```

MUST NOT be introduced in production code.

Errors SHOULD preserve enough diagnostic information to identify:

- what failed;
- where it failed;
- relevant context;
- underlying cause.

Exceptions MUST NOT be used as ordinary control flow where a clearer mechanism exists.

---

# 28. Logging

Logging SHOULD record meaningful events, not arbitrary noise.

Logs SHOULD provide enough context for diagnosis.

Sensitive information, credentials, secrets, authentication tokens, and private keys MUST NOT be written to logs.

Repeated high-frequency operations SHOULD NOT produce uncontrolled log floods.

---

# 29. Configuration

Environment-specific values SHOULD NOT be hard-coded into application logic.

Configuration, policy, and implementation logic SHOULD remain distinguishable.

Magic constants SHOULD be replaced by named semantic constants where doing so improves understanding.

---

# 30. Secrets

Credentials and secrets MUST NOT be committed into source code.

This includes:

- passwords;
- API keys;
- private keys;
- access tokens;
- production credentials.

Use the project's approved secret/configuration mechanism.

---

# 31. Dead code

New production code MUST NOT contain large blocks of commented-out obsolete implementation.

Unused code SHOULD be removed rather than permanently commented out.

Version control is the historical record.

Temporary compatibility code SHOULD be clearly identifiable if removal is expected later.

---

# 32. TODO markers

TODO/FIXME markers MAY be used only for concrete unresolved work.

They MUST NOT replace implementation of functionality required for task completion.

A required feature containing placeholder implementation MUST NOT be reported as complete.

---

# 33. Formatting

The language's normal canonical formatter SHOULD be used where available.

Examples include equivalent tools such as:

```text
dotnet format
clang-format
gofmt
rustfmt
Prettier
Ruff formatter
Black
```

The exact tool depends on the project.

Code MUST NOT contain large amounts of avoidable formatting inconsistency.

---

# 34. Static analysis

Where mature analyzers exist for the selected technology, the project SHOULD enable them.

Examples include:

- compiler warnings;
- language analyzers;
- linters;
- type checkers;
- architecture analyzers;
- security analyzers.

Important maintainability violations SHOULD be treated as build or CI failures where practical.

Analyzer warnings MUST NOT be globally disabled merely to obtain a green build.

Individual suppressions require a concrete reason.

---

# 35. Warning policy

New code SHOULD NOT introduce new compiler or analyzer warnings.

Warnings introduced by the current task MUST be fixed unless explicitly accepted by the project specification.

A successful build containing newly introduced serious warnings MUST NOT automatically be considered successful implementation.

---

# 36. Tests

Behavior changed by the implementation SHOULD be covered by appropriate automated tests where the project supports testing.

Important bug fixes SHOULD include regression tests when practical.

Tests MUST verify behavior rather than merely execute lines of code.

Large implementation changes without any validation MUST NOT be considered equivalent to tested implementation.

---

# 37. Test architecture

Test code is also subject to maintainability requirements.

A single enormous test file containing unrelated subsystems SHOULD be decomposed.

Reusable test infrastructure MAY be shared.

Tests SHOULD remain understandable independently.

---

# 38. Generated code

Generated code MUST remain clearly separated from handwritten domain and application logic.

If generated code requires customization, prefer:

- extension points;
- partial hooks where appropriate;
- adapters;
- wrappers;
- composition;

instead of manually editing generated output whenever possible.

---

# 39. Repository structure

Repository organization SHOULD make major subsystems discoverable.

Directory structure SHOULD reflect architectural ownership rather than arbitrary history.

A repository SHOULD NOT devolve into:

```text
src/
    hundreds of unrelated files
```

without meaningful grouping.

At the same time, directory nesting SHOULD NOT become unnecessarily deep.

---

# 40. Naming

Names MUST communicate intent.

Avoid meaningless identifiers such as:

```text
data2
temp123
obj
thing
stuff
helper2
managerNew
finalFinal
```

except for extremely local and obvious contexts.

Public and architectural identifiers SHOULD use domain terminology consistently.

---

# 41. No architecture by convenience

The implementation agent MUST NOT choose an architecture solely because it minimizes the amount of code it needs to generate.

The following rationale is invalid:

> "Putting everything in one class is simpler."

The relevant criterion is long-term system maintainability.

---

# 42. No overengineering

This standard MUST NOT be interpreted as requiring maximum abstraction.

The implementation SHOULD use the simplest architecture that preserves:

- separation of concerns;
- maintainability;
- extensibility appropriate to known requirements;
- testability;
- understandable ownership.

Do NOT create unnecessary:

- interfaces;
- factories;
- repositories;
- managers;
- wrappers;
- abstraction layers;

without a real architectural purpose.

Both monolithic code and abstraction explosion are undesirable.

---

# 43. No premature framework creation

Repeated functionality MAY justify reusable infrastructure.

A single feature does not automatically justify creating a new framework.

Prefer local, understandable abstractions until repeated requirements demonstrate a stable general pattern.

---

# 44. Modification protocol

Before implementing a non-trivial change, the implementation agent SHOULD inspect:

1. existing repository structure;
2. relevant modules;
3. existing abstractions;
4. dependency direction;
5. existing tests;
6. applicable coding conventions.

The agent SHOULD reuse the existing architecture when that architecture is sound.

It MUST NOT create a parallel architecture simply because it did not inspect the existing one.

---

# 45. Implementation sequence

For non-trivial development tasks, the preferred sequence is:

```text
Understand
↓
Locate ownership
↓
Design minimal coherent change
↓
Implement
↓
Format
↓
Analyze
↓
Build
↓
Test
↓
Review architecture
↓
Report
```

---

# 46. Architectural self-review

Before marking a task complete, the implementation agent MUST inspect the resulting changes for:

- oversized files;
- oversized classes;
- oversized methods;
- excessive nesting;
- excessive coupling;
- duplicated logic;
- mixed responsibilities;
- accidental public API changes;
- architectural boundary violations;
- newly introduced warnings;
- placeholder implementations;
- dead code.

---

# 47. Hard anti-monolith rule

The implementation MUST NOT create handwritten source files containing thousands or tens of thousands of lines as a normal development strategy.

In particular, files on the scale of:

```text
5,000 lines
10,000 lines
50,000 lines
100,000 lines
```

are categorically unacceptable for ordinary handwritten production logic.

When such growth begins to occur, the implementation MUST be architecturally decomposed long before reaching that scale.

---

# 48. No limit evasion

The following are explicitly prohibited as methods of bypassing this standard:

- partial classes used only to hide class size;
- giant nested classes;
- giant local functions;
- giant anonymous functions;
- giant switch statements moved into separate files without architectural decomposition;
- arbitrary `Utils` classes;
- multiple unrelated types placed into one file;
- source-code minification;
- code generation used to conceal handwritten application logic;
- moving complexity from one giant file into one giant method;
- splitting a God Object into files while keeping the God Object.

Compliance is evaluated semantically, not cosmetically.

---

# 49. Quality Gate

A development task MUST NOT be marked COMPLETE if the current change:

- introduces a handwritten production file exceeding the hard size limit;
- introduces a clear God Object;
- introduces severe responsibility mixing;
- creates unresolved build failures;
- creates failing required tests;
- introduces required functionality only as placeholders;
- knowingly breaks required compatibility;
- bypasses architecture merely to reduce implementation effort.

---

# 50. Completion report

For substantial development tasks, the implementation report SHOULD include:

```text
Implementation status
Build status
Test status
Analyzer/linter status
Major files added/changed
Architectural changes
Known limitations
Exceptions to this standard, if any
```

Exceptions MUST be explicit.

An exception MUST NOT be hidden.

---

# 51. Exception policy

A hard requirement in this document MAY be overridden only by:

1. an explicit requirement in the primary specification;
2. an explicit architecture decision recorded by the project;
3. an inherent generated/vendor artifact that falls under the defined exclusions.

The implementation agent itself MUST NOT silently authorize an exception for convenience.

If a requirement cannot reasonably be satisfied, the agent MUST report the conflict instead of pretending full compliance.

---

# 52. Technology-specific standards

This document supplements rather than replaces language-specific standards.

The implementation SHOULD additionally follow applicable official or established ecosystem conventions.

Examples:

```text
C#          .NET conventions, Roslyn analyzers
C/C++       compiler warnings, clang-format, clang-tidy
Rust        rustfmt, Clippy
Go          gofmt, go vet
Python      Ruff / equivalent tooling and typing policy
Java        project formatter and static analyzers
TypeScript  TypeScript compiler, ESLint, formatter
```

Exact tooling is determined by the project.

The architectural rules in this document remain applicable regardless of tooling.

---

# 53. Primary principle

When choosing between:

```text
code that works today but is difficult to modify tomorrow
```

and:

```text
code that works today and has clear architectural boundaries
```

the implementation MUST prefer the second solution unless doing so would introduce unjustified complexity.

---

# 54. Final acceptance principle

A feature is considered correctly implemented only when it is:

```text
functionally correct
+
architecturally coherent
+
maintainable
+
testable where appropriate
+
safe to modify
+
consistent with the existing project
```

"Build succeeds" alone is NOT sufficient evidence of engineering completion.

---

# END OF UNIVERSAL CODE ENGINEERING & MAINTAINABILITY STANDARD