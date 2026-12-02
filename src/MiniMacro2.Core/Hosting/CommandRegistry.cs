using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Host-owned registry with transactional provider installs and session-safe removal.</summary>
    public sealed class CommandRegistry
    {
        /// <summary>Maximum exports in one catalog; protects untrusted host registrations.</summary>
        public const int MaxCatalogCommands = 4096;
        /// <summary>Default concurrent sessions per registry, independently of host callback count.</summary>
        public const int DefaultConcurrentSessionLimit = 128;
        /// <summary>Largest configurable admission limit; host applications may choose a lower limit.</summary>
        public const int MaximumConcurrentSessionLimit = 4096;
        /// <summary>Upper bound for opted-in capacity waiters to avoid unbounded host memory use.</summary>
        public const int MaximumAdmissionWaiters = 4096;
        public const int DefaultAdmissionWaiterLimit = 256;
        private readonly int _concurrentSessionLimit;
        private readonly RegistryExecutionAdmission _executionAdmission;
        /// <summary>The immutable capacity selected by the owning host.</summary>
        public int ConcurrentSessionLimit => _concurrentSessionLimit;
        /// <summary>Maximum pending opt-in sessions awaiting a registry slot.</summary>
        public int AdmissionWaiterLimit => _executionAdmission.WaiterLimit;

        // Preserve the old parameterless constructor at the binary ABI boundary.
        public CommandRegistry() : this(DefaultConcurrentSessionLimit, DefaultAdmissionWaiterLimit) { }

        public CommandRegistry(int maxConcurrentSessions)
            : this(maxConcurrentSessions, DefaultAdmissionWaiterLimit) { }

        public CommandRegistry(int maxConcurrentSessions, int maxAdmissionWaiters)
        {
            if (maxConcurrentSessions <= 0 || maxConcurrentSessions > MaximumConcurrentSessionLimit)
                throw new ArgumentOutOfRangeException(nameof(maxConcurrentSessions));
            if (maxAdmissionWaiters <= 0 || maxAdmissionWaiters > MaximumAdmissionWaiters)
                throw new ArgumentOutOfRangeException(nameof(maxAdmissionWaiters));
            _concurrentSessionLimit = maxConcurrentSessions;
            _executionAdmission = new RegistryExecutionAdmission(this, _gate, _sessions,
                _concurrentSessionLimit, maxAdmissionWaiters);
        }

        private readonly object _gate = new object();
        private Dictionary<string, CommandDescriptor> _commands =
            new Dictionary<string, CommandDescriptor>(StringComparer.Ordinal);
        private readonly RegistrySessionTracker _sessions = new RegistrySessionTracker();
        private bool _unsafeCleanup;
        private readonly Guid _registryId = Guid.NewGuid();
        private long _generation;
        private readonly ProviderMutationGeneration _mutationGeneration = new ProviderMutationGeneration();
        // Immutable, revision-scoped snapshot. Catalog hashing and provider inventory
        // are O(exports); no run admission may rebuild them for every invocation.
        // Access is guarded by _gate, including all catalog writers and readers.
        private CommandCatalog? _currentCatalog;
        private readonly ProviderMaintenanceGate _maintenance = new ProviderMaintenanceGate();
        private readonly RegistryShutdownGate _shutdown = new RegistryShutdownGate();

        /// <summary>
        /// Permanently close this registry to new executions and provider mutations,
        /// wake every queued admission waiter, then wait for active sessions and
        /// their cleanup to finish. This does not cancel existing sessions.
        /// Cancellation stops only the caller's wait, never the shutdown itself.
        /// Repeated calls share the same terminal drain.
        /// </summary>
        public async Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _shutdown.Begin(_sessions.Count, _executionAdmission.PendingCount, _maintenance.Active);
                PulseCapacityUnderLock();
            }
            await ProviderMaintenanceGate.WaitForQuiescenceAsync(_shutdown.Drained, cancellationToken)
                .ConfigureAwait(false);
            // A drained session count does not prove a plugin may be unloaded:
            // a failed host cleanup or lease release can leave native input held.
            // The latch is written before the affected session is removed.
            EnsureSafeTerminalDrain();
        }

        /// <summary>
        /// Permanently close admission, request cancellation of current macro
        /// sessions, and wait for callback and cleanup completion. Host callbacks
        /// that ignore cancellation can keep this task pending indefinitely.
        /// A failed cancellation callback never reopens the registry.
        /// </summary>
        public async Task ShutdownAndCancelAsync(CancellationToken cancellationToken = default)
        {
            RegistrySessionLease[] sessions;
            lock (_gate)
            {
                _shutdown.Begin(_sessions.Count, _executionAdmission.PendingCount, _maintenance.Active);
                sessions = _sessions.Snapshot();
                foreach (var session in sessions) session.RequestCancellationIntent();
                PulseCapacityUnderLock();
            }
            bool callbacksSucceeded = await RegistryCancellationDispatcher
                .RequestAllAsync(sessions, cancellationToken).ConfigureAwait(false);
            await ProviderMaintenanceGate.WaitForQuiescenceAsync(_shutdown.Drained, cancellationToken)
                .ConfigureAwait(false);
            EnsureSafeTerminalDrain();
            if (!callbacksSucceeded)
                throw new InvalidOperationException("Session cancellation callback failed during shutdown");
        }

        private void EnsureSafeTerminalDrain()
        {
            lock (_gate)
            {
                if (_unsafeCleanup)
                    throw new HostRecoveryRequiredException();
            }
        }

        /// <summary>
        /// After terminal shutdown and externally verified resource recovery,
        /// explicitly clear a failed-cleanup latch so a subsequent ShutdownAsync
        /// can certify quiescence. This NEVER reopens execution or catalog writes.
        /// It is not permission to ignore a failed or still-running host callback.
        /// </summary>
        public void AcknowledgeTerminalCleanupRecovery()
        {
            lock (_gate)
            {
                if (!_shutdown.IsShutdown)
                    throw new InvalidOperationException("Terminal shutdown must begin before terminal recovery");
                if (_sessions.Count != 0 || _executionAdmission.PendingCount != 0 || _maintenance.Active)
                    throw new InvalidOperationException("Cannot confirm terminal recovery while leases or maintenance remain active");
                if (!_unsafeCleanup)
                    throw new InvalidOperationException("No pending unsafe cleanup to acknowledge");
                _unsafeCleanup = false;
                // The shutdown latch stays set. Even an old compiled program
                // cannot acquire a session after terminal recovery.
            }
        }

        /// <summary>
        /// Close admission to new runs, then asynchronously await all existing
        /// provider callbacks and resource cleanup before exposing an update lease.
        /// The host is responsible for cooperative cancellation of existing runs.
        /// </summary>
        public Task<CommandCatalogMaintenance> BeginMaintenanceAsync(
            CancellationToken cancellationToken = default)
            => BeginMaintenanceCoreAsync(false, cancellationToken);

        /// <summary>
        /// Close admission, request cooperative cancellation of all active runtime
        /// sessions, then wait for their callbacks and cleanup before granting an
        /// exclusive update lease. Does not forcibly interrupt a noncooperative host.
        /// </summary>
        public Task<CommandCatalogMaintenance> BeginMaintenanceAndCancelAsync(
            CancellationToken cancellationToken = default)
            => BeginMaintenanceCoreAsync(true, cancellationToken);

        private async Task<CommandCatalogMaintenance> BeginMaintenanceCoreAsync(
            bool cancelSessions, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CommandCatalogMaintenance lease;
            Task quiescence;
            RegistrySessionLease[] sessions;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _shutdown.EnsureOpen();
                EnsureCleanupRecovered();
                (lease, quiescence) = _maintenance.Begin(this, _sessions.Count);
                _mutationGeneration.Advance();
                sessions = cancelSessions ? _sessions.Snapshot() : Array.Empty<RegistrySessionLease>();
                // The admission gate and cancellation intent become visible
                // atomically. Async dispatch may lag behind a late host grant;
                // the runtime must still refuse that grant before any effect.
                foreach (var session in sessions) session.RequestCancellationIntent();
                PulseCapacityUnderLock();
            }
            try
            {
                // Cancellation dispatch owns host callback scheduling and fault
                // isolation; this registry owns the exclusive maintenance gate.
                bool callbacksSucceeded = !cancelSessions ||
                    await RegistryCancellationDispatcher.RequestAllAsync(sessions, cancellationToken)
                        .ConfigureAwait(false);
                await ProviderMaintenanceGate.WaitForQuiescenceAsync(quiescence, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!callbacksSucceeded)
                    throw new InvalidOperationException("Session cancellation callback failed; catalog remains unchanged");
                lock (_gate)
                {
                    _shutdown.EnsureOpen();
                    EnsureCleanupRecovered();
                }
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        internal void EndMaintenance(CommandCatalogMaintenance lease)
        {
            lock (_gate)
            {
                if (_maintenance.End(lease))
                    _mutationGeneration.Advance();
                // Terminal completion must observe disposal of the exclusive
                // provider update lease, not merely zero running sessions.
                PulseCapacityUnderLock();
            }
        }

        private void EnsureMaintenanceLease(CommandCatalogMaintenance lease)
        {
            _shutdown.EnsureOpen();
            _maintenance.EnsureOwner(this, lease, _sessions.Count);
            EnsureCleanupRecovered();
        }

        internal bool ApplyMaintainedChanges(CommandCatalogMaintenance lease, CatalogRevision expected,
            ProviderCatalogChanges changes)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            lock (_gate)
            {
                EnsureMaintenanceLease(lease);
                return TryApplyChangesCore(expected, changes);
            }
        }

        internal bool CommitMaintainedPlan(CommandCatalogMaintenance lease, ProviderCatalogPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            lock (_gate)
            {
                EnsureMaintenanceLease(lease);
                return TryCommitPlanCore(plan);
            }
        }

        internal bool ReplaceMaintainedCatalog(CommandCatalogMaintenance lease, CatalogRevision expected,
            IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            // Refuse a disposed/superseded update lease before calling any
            // application-owned enumerator. Recheck under the lock at commit.
            lock (_gate)
            {
                EnsureMaintenanceLease(lease);
                if (!expected.Matches(_registryId, _generation)) return false;
            }
            // Snapshot caller-owned iterables before taking the registry lock; user
            // enumeration may be slow, throw or reenter the registry.
            var batches = ProviderTransactionInput.SnapshotProviders(providers, allowEmpty: true);
            lock (_gate)
            {
                EnsureMaintenanceLease(lease);
                return TryReplaceCatalogCore(expected, batches);
            }
        }


        public void Register(CommandDescriptor descriptor)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            RegisterProvider(new[] { descriptor });
        }

        /// <summary>
        /// Atomically register all exports of one provider. If any name, stable ID or
        /// provider version collides, the existing catalog remains unchanged.
        /// </summary>
        public void RegisterProvider(IEnumerable<CommandDescriptor> exports)
        {
            if (exports == null) throw new ArgumentNullException(nameof(exports));
            var stamp = EnsureProviderInputAdmitted();
            var batch = ProviderTransactionInput.SnapshotBatch(exports);
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                ProviderCatalogBuilder.AddBatch(candidate, batch);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Atomically install several independent providers. A collision in any
        /// provider rolls back the entire batch, including catalog generation.
        /// This supports host startup without exposing partially loaded plugins.
        /// </summary>
        public void RegisterProviders(IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            var stamp = EnsureProviderInputAdmitted();
            var batches = ProviderTransactionInput.SnapshotProviders(providers);
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                ProviderCatalogBuilder.AddBatches(candidate, batches);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Atomically upgrade several installed providers as one catalog generation.
        /// A missing provider, duplicate provider, collision or invalid export
        /// rejects the whole transaction without changing runnable snapshots.
        /// </summary>
        public void ReplaceProviders(IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            var stamp = EnsureProviderInputAdmitted();
            var batches = ProviderTransactionInput.SnapshotProviders(providers);
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                foreach (var batch in batches)
                    ProviderCatalogMutation.RemoveRequired(candidate, batch[0].ProviderId);
                ProviderCatalogBuilder.AddBatches(candidate, batches);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Replace the entire provider catalog as one atomic host-controlled reload.
        /// This can install, upgrade and remove providers together, including clearing
        /// the catalog with an empty collection. Existing compiled programs become
        /// stale only after a successful transaction. Active sessions reject reloads.
        /// </summary>
        public void ReplaceCatalog(IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            var stamp = EnsureProviderInputAdmitted();
            var batches = ProviderTransactionInput.SnapshotProviders(providers, allowEmpty: true);
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(StringComparer.Ordinal);
                ProviderCatalogBuilder.AddBatches(candidate, batches);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Atomically unload several installed providers without exposing a
        /// partially removed catalog. Unlike legacy RemoveProvider, a missing
        /// provider in a batch is an error and leaves the catalog unchanged.
        /// </summary>
        public void RemoveProviders(IEnumerable<string> providerIds)
        {
            if (providerIds == null) throw new ArgumentNullException(nameof(providerIds));
            var stamp = EnsureProviderInputAdmitted();
            var ids = ProviderTransactionInput.SnapshotProviderIds(providerIds);
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                foreach (string id in ids) ProviderCatalogMutation.RemoveRequired(candidate, id);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Replace an existing provider's exports atomically, without a partially
        /// updated catalog. Active sessions must terminate before replacement.
        /// Compiled scripts from previous generations require recompilation.
        /// </summary>
        public void ReplaceProvider(string providerId, IEnumerable<CommandDescriptor> exports)
        {
            ProviderIdentity.ValidateId(providerId, nameof(providerId));
            if (exports == null) throw new ArgumentNullException(nameof(exports));
            var stamp = EnsureProviderInputAdmitted();
            var batch = ProviderTransactionInput.SnapshotBatch(exports);
            if (!string.Equals(providerId, batch[0].ProviderId, StringComparison.Ordinal))
                throw new ArgumentException("Replacement provider ID mismatch", nameof(exports));
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                ProviderCatalogMutation.RemoveRequired(candidate, providerId);
                ProviderCatalogBuilder.AddBatch(candidate, batch);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Replace a provider only if its currently installed version matches the
        /// expected version. Delayed plugin updates cannot overwrite a newer build.
        /// Failed checks preserve both catalog generation and runnable snapshots.
        /// </summary>
        public void ReplaceProviderIfVersion(string providerId, string expectedVersion,
            IEnumerable<CommandDescriptor> exports)
        {
            ProviderIdentity.ValidateId(providerId, nameof(providerId));
            ProviderIdentity.ValidateVersion(expectedVersion, nameof(expectedVersion));
            if (exports == null) throw new ArgumentNullException(nameof(exports));
            // A delayed or already-superseded update must not even enumerate
            // the old plugin's exports. The commit path repeats this check.
            ProviderMutationStamp stamp;
            lock (_gate)
            {
                EnsureInactive();
                ProviderCatalogMutation.RequireVersion(_commands, providerId, expectedVersion);
                stamp = _mutationGeneration.Capture(_generation);
            }
            var batch = ProviderTransactionInput.SnapshotBatch(exports);
            if (!string.Equals(batch[0].ProviderId, providerId, StringComparison.Ordinal))
                throw new ArgumentException("Replacement provider ID mismatch", nameof(exports));
            lock (_gate)
            {
                EnsureProviderMutationStamp(stamp);
                ProviderCatalogMutation.RequireVersion(_commands, providerId, expectedVersion);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                ProviderCatalogMutation.RemoveRequired(candidate, providerId);
                ProviderCatalogBuilder.AddBatch(candidate, batch);
                Commit(candidate);
            }
        }

        public void RemoveProvider(string providerId)
        {
            ProviderIdentity.ValidateId(providerId, nameof(providerId));
            lock (_gate)
            {
                _shutdown.EnsureOpen();
                if (_maintenance.Active) EnsureInactive();
                if (_sessions.Count != 0)
                    throw new InvalidOperationException("Provider unload refused: active sessions");
                EnsureCleanupRecovered();
                if (ProviderCatalogMutation.TryRemove(_commands, providerId, out var candidate))
                    Commit(candidate);
            }
        }

        /// <summary>
        /// Atomically remove a provider only when its installed version matches the
        /// host's expectation. Prevents a delayed unload from removing a newer plugin.
        /// </summary>
        public void RemoveProviderIfVersion(string providerId, string expectedVersion)
        {
            ProviderIdentity.ValidateId(providerId, nameof(providerId));
            ProviderIdentity.ValidateVersion(expectedVersion, nameof(expectedVersion));
            lock (_gate)
            {
                EnsureInactive();
                ProviderCatalogMutation.RequireVersion(_commands, providerId, expectedVersion, removal: true);
                var candidate = new Dictionary<string, CommandDescriptor>(_commands, StringComparer.Ordinal);
                ProviderCatalogMutation.RemoveRequired(candidate, providerId);
                Commit(candidate);
            }
        }

        /// <summary>
        /// Apply a mixed add/replace/remove transaction only if the host's catalog
        /// revision is still current. Returns false on a stale or foreign revision,
        /// without changing callbacks, generation or compiled programs. Invalid
        /// operations throw and roll back; active sessions refuse all mutations.
        /// </summary>
        public bool TryApplyChanges(CatalogRevision expected, ProviderCatalogChanges changes)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            lock (_gate)
            {
                EnsureInactive();
                return TryApplyChangesCore(expected, changes);
            }
        }

        private bool TryApplyChangesCore(CatalogRevision expected, ProviderCatalogChanges changes)
        {
            if (!expected.Matches(_registryId, _generation)) return false;
            if (changes.IsEmpty) return true;
            if (!ProviderCatalogMutation.TryBuild(_commands, changes, out var candidate)) return false;
            Commit(candidate);
            return true;
        }

        /// <summary>
        /// Validate an immutable prospective catalog and return callback-free provider
        /// metadata. Stale revisions/version guards return false without changing state.
        /// Planning is permitted during an active session; committing is not.
        /// </summary>
        public bool TryPlanChanges(CatalogRevision expected, ProviderCatalogChanges changes,
            out ProviderCatalogPlan? plan)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            lock (_gate)
            {
                _shutdown.EnsureOpen();
                plan = null;
                return ProviderCatalogPlanner.TryPrepare(expected, _registryId, _generation,
                    _mutationGeneration.Capture(_generation), _commands, changes, out plan);
            }
        }

        /// <summary>
        /// Commit the already-validated plan, atomically and only once per revision.
        /// A plan from another registry or superseded callback revision is rejected.
        /// </summary>
        public bool TryCommitPlan(ProviderCatalogPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            lock (_gate)
            {
                EnsureInactive();
                return TryCommitPlanCore(plan);
            }
        }

        private bool TryCommitPlanCore(ProviderCatalogPlan plan)
        {
            if (!ProviderCatalogPlanner.IsCurrent(plan, _registryId, _generation,
                _mutationGeneration)) return false;
            if (!plan.IsEmpty) Commit(plan.CopyCandidate());
            return true;
        }

        /// <summary>
        /// Replace all providers with optimistic concurrency protection. Even a
        /// same-metadata callback reload advances the revision on success.
        /// </summary>
        public bool TryReplaceCatalog(CatalogRevision expected,
            IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            ProviderMutationStamp stamp;
            lock (_gate)
            {
                EnsureInactive();
                if (!expected.Matches(_registryId, _generation)) return false;
                stamp = _mutationGeneration.Capture(_generation);
            }
            var batches = ProviderTransactionInput.SnapshotProviders(providers, allowEmpty: true);
            lock (_gate)
            {
                EnsureInactive();
                if (!_mutationGeneration.IsCurrent(stamp, _generation)) return false;
                return TryReplaceCatalogCore(expected, batches);
            }
        }

        private bool TryReplaceCatalogCore(CatalogRevision expected,
            IEnumerable<CommandDescriptor[]> batches)
        {
            if (!expected.Matches(_registryId, _generation)) return false;
            var candidate = new Dictionary<string, CommandDescriptor>(StringComparer.Ordinal);
            ProviderCatalogBuilder.AddBatches(candidate, batches);
            Commit(candidate);
            return true;
        }

        public CommandCatalog Snapshot()
        {
            lock (_gate) return CurrentCatalogUnderLock();
        }

        /// <summary>Host UI counters; informational, never an authorization to unload.</summary>
        public ProviderActivitySnapshot ActivitySnapshot()
        {
            lock (_gate)
                return new ProviderActivitySnapshot(_sessions.Count, _maintenance.Active,
                    new CatalogRevision(_registryId, _generation), _unsafeCleanup, _shutdown.IsShutdown,
                    _concurrentSessionLimit, _executionAdmission.CapacityRefusals,
                    _executionAdmission.PendingCount, _executionAdmission.WaiterRefusals,
                    _executionAdmission.WaiterLimit);
        }

        public IDisposable Acquire(CommandCatalog compiled) => AcquireExecution(compiled);

        internal RegistrySessionLease AcquireExecution(CommandCatalog compiled)
            => _executionAdmission.AcquireExecution(compiled);

        internal Task<RegistrySessionLease> AcquireExecutionWhenAvailableAsync(
            CommandCatalog compiled, CancellationToken token)
            => _executionAdmission.AcquireExecutionWhenAvailableAsync(compiled, token);

        internal void EnsureExecutableCatalogUnderLock(CommandCatalog compiled)
        {
            _shutdown.EnsureOpen();
            if (_maintenance.Active) throw new CatalogMaintenanceException();
            if (_unsafeCleanup) throw new HostRecoveryRequiredException();
            var actual = CurrentCatalogUnderLock();
            if (compiled.RegistryId != actual.RegistryId || compiled.Generation != actual.Generation
                || compiled.Fingerprint != actual.Fingerprint)
                throw new InvalidOperationException("Provider catalog changed; recompile macro before execution");
        }

        internal void PulseCapacityUnderLock()
        {
            _executionAdmission.PulseUnderLock(_shutdown.IsShutdown || _maintenance.Active || _unsafeCleanup);
            _shutdown.Changed(_sessions.Count, _executionAdmission.PendingCount, _maintenance.Active);
        }

        /// <summary>
        /// Deny obviously invalid provider mutations before touching a host/plugin
        /// enumerable. Never hold the registry lock while enumerating third-party
        /// code; every writer rechecks the gate before publishing its candidate.
        /// </summary>
        private ProviderMutationStamp EnsureProviderInputAdmitted()
        {
            lock (_gate)
            {
                EnsureInactive();
                return _mutationGeneration.Capture(_generation);
            }
        }

        private void EnsureProviderMutationStamp(ProviderMutationStamp stamp)
        {
            EnsureInactive();
            _mutationGeneration.RequireCurrent(stamp, _generation);
        }

        private void EnsureInactive()
        {
            _shutdown.EnsureOpen();
            _maintenance.EnsureWritable(_sessions.Count);
            EnsureCleanupRecovered();
        }

        private void EnsureCleanupRecovered()
        {
            if (_unsafeCleanup)
                throw new InvalidOperationException("Host cleanup was unsafe; acknowledge recovery before catalog mutation");
        }

        /// <summary>
        /// Explicit host-owned recovery acknowledgment after physical resources have
        /// been safely released. Never clears the latch while any session is active.
        /// </summary>
        public void AcknowledgeCleanupRecovery()
        {
            lock (_gate)
            {
                _shutdown.EnsureOpen();
                if (_sessions.Count != 0 || _executionAdmission.PendingCount != 0 || _maintenance.Active)
                    throw new InvalidOperationException("Cannot acknowledge recovery while sessions, waiters or maintenance remain active");
                if (_unsafeCleanup)
                {
                    _unsafeCleanup = false;
                    _mutationGeneration.Advance();
                }
            }
        }

        /// <summary>
        /// A failing host cancellation callback may have left physical resources
        /// in an indeterminate state. Latch this even if the awaiting host has
        /// already cancelled its maintenance attempt.
        /// </summary>
        internal void ReportUnsafeCancellation()
        {
            lock (_gate)
            {
                _unsafeCleanup = true;
                _mutationGeneration.Advance();
                PulseCapacityUnderLock();
            }
        }

        internal void ReportUnsafeCleanup(RegistrySessionLease lease)
        {
            lock (_gate)
            {
                if (_sessions.Contains(lease))
                {
                    _unsafeCleanup = true;
                    _mutationGeneration.Advance();
                    PulseCapacityUnderLock();
                }
            }
        }


        private CommandCatalog CurrentCatalogUnderLock()
            => _currentCatalog ??= new CommandCatalog(_commands.Values, _registryId, _generation);

        private void Commit(Dictionary<string, CommandDescriptor> candidate)
        {
            // Construct the new immutable inventory and hash before publishing any
            // mutation. If snapshot construction fails, leave the old revision and
            // callbacks untouched; readers see the two fields under one lock.
            long generation = checked(_generation + 1);
            var next = new CommandCatalog(candidate.Values, _registryId, generation);
            // All callers supply a fresh transaction-local dictionary. Swap it
            // instead of clearing/repopulating the live index (which both costs
            // O(exports) and risks a partially published catalog on failure).
            _commands = candidate;
            _generation = generation;
            _currentCatalog = next;
        }

        internal void Release(RegistrySessionLease lease)
        {
            // CancellationTokenSource.Cancel invokes host callbacks synchronously.
            // A callback can cause the run to complete and dispose its session
            // before other cancellation callbacks have returned. Keep the session
            // counted until cancellation resources and callbacks are fully drained.
            lease.ReleaseCancellationResources(() =>
            {
                lock (_gate)
                {
                    if (!_sessions.Remove(lease)) return;
                    _maintenance.SessionReleased(_sessions.Count);
                    PulseCapacityUnderLock();
                }
            });
        }

    }
}
