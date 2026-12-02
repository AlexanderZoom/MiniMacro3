# Host-owned provider catalog planning (source candidate; native validation pending)

MiniMacro2.Core provides a public read-only inspector inventory and a two-phase,
revision-guarded catalog transaction. The host remains responsible for plugin DLL
loading, permission policy, lifecycle, and canceling active sessions. **Core does not
load assemblies, elevate privileges, or depend on Automation/FastFingers.**

## Discover installed commands without exposing invocation callbacks

```csharp
var registry = new CommandRegistry();
foreach (var provider in registry.Snapshot().Providers)
{
    Console.WriteLine($"{provider.ProviderId} {provider.ProviderVersion}");
    foreach (var command in provider.Commands)
        Console.WriteLine($"{command.SourceName}: {command.Kind} ({command.MinArgs}..{command.MaxArgs})");
}
```

`CatalogProviderInfo`, `CatalogCommandInfo` and their read-only collections are
snapshotted. Unlike `CommandCatalog.Commands`, the metadata view does not expose
callback delegates. Metadata is descriptive, **not permission to execute**. The
host must enforce capabilities and any required host interfaces at runtime.

## Preview → review → atomic commit

```csharp
var before = registry.Snapshot();
var changes = new ProviderCatalogChanges(
    additions: new[] { new[] { newDescriptor } },
    replacements: Array.Empty<CommandDescriptor[]>(),
    removals: Array.Empty<string>());
if (!registry.TryPlanChanges(before.Revision, changes, out var plan))
    throw new InvalidOperationException("Stale catalog or provider version");
// Review plan.Changes, plan.Providers, plan.TargetFingerprint in the host UI/log.
if (!registry.TryCommitPlan(plan!))
    throw new InvalidOperationException("Catalog changed after preview; rebuild plan");
```

Here `newDescriptor` is a valid host-owned `CommandDescriptor` prepared earlier.
No provider callback is invoked during preview. `ProviderChangeInfo` enumerates
added/replaced/removed provider IDs, versions and export counts. A plan is bound to
its **original registry instance and exact revision**. Even replacement with
identical textual metadata invalidates a stale plan. A prior version guard may
cause `TryPlanChanges` to return `false`; invalid transactions (duplicate command
name, missing removal, exceeding the catalog limit) throw instead. Failed
previews never modify the registry.

Planning is non-mutating and permitted while macros execute. `TryCommitPlan`
rejects active sessions. Hosts must coordinate cancellation and cleanup first,
then commit, and then recompile affected macros. A successful nonempty commit
advances the registry revision atomically; the same plan cannot be replayed.
A fully empty transaction does not advance the revision. Existing direct
`TryApplyChanges` uses the same staged validation rules and version guards.

## Verification state

This feature is authored source with positive/negative/concurrency/mocked
Automation and independent CoreConsumer checks. **Do not treat these checks as
PASS until a real .NET SDK compiles and runs tests for the exact commit.**

## Provider lifecycle fencing (RUN000080 source candidate)

A plan is now tied to **both** its source catalog revision and the current
registry-specific provider lifecycle epoch. Entering an exclusive maintenance
window invalidates previously prepared plans, even when no command metadata or
catalog revision changes. Leaving the window invalidates plans prepared but not
committed inside that window. Failed or cancelled maintenance attempts also
invalidate earlier plans. This prevents a delayed preview from publishing
callbacks retained from an unloaded/recovered provider.

Create a new plan **inside the acquired maintenance lease**, inspect it, and
commit it through `lease.TryCommitPlan(plan)` before disposing the lease; or
create a fresh plan after the maintenance operation ends. When the lifecycle
epoch or catalog revision is stale, `TryCommitPlan` returns `false` without
changing the catalog; the host must rebuild its plan from current descriptors.
An empty plan is also lifecycle-bound. A read-only plan created during an
active macro session remains commit-eligible once the session finishes, so long
as neither the catalog revision nor lifecycle epoch changes. Once a registry
begins terminal shutdown, no new plans or commits are accepted; immutable
catalog snapshots remain readable for diagnostics.

A maintenance window alone deliberately does **not** advance the catalog
revision: existing compiled macros remain compatible if the host has not
changed any installed callback. An application that unloads or replaces a
plugin must also commit the corresponding catalog transaction before it permits
new executions; Core cannot determine whether an arbitrary DLL has been unloaded.
