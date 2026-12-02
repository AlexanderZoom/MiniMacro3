using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Core.Hosting
{
    internal enum SharedMutationResult
    {
        Success,
        ComparisonFailed,
        TypeMismatch,
        ResourceLimit
    }

    /// <summary>
    /// Thread-safe in-memory shared values for exactly one application/profile
    /// scope. Instances are owned by the host; Core keeps no static shared store.
    /// </summary>
    public sealed class SharedDataStore
    {
        public const int MaximumEntries = 4096;
        public const int MaximumRetainedBytes = 16 * 1024 * 1024;
        public const int MaximumKeyChars = 256;
        public const int MaximumKeyBytes = 1024;
        public const int MaximumValueBytes = 1024 * 1024;
        public const int MaximumSnapshotKeys = 256;
        private static readonly TimeSpan MaximumChangeWait = TimeSpan.FromMinutes(10);
        private const int MaximumValueDepth = 64;
        private const int MaximumValueElements = 65_536;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly object _gate = new object();
        private readonly Dictionary<string, MacroValue> _values =
            new Dictionary<string, MacroValue>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _weights =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly int _maxEntries;
        private readonly int _maxRetainedBytes;
        private readonly string _instanceId = Guid.NewGuid().ToString("N");
        private TaskCompletionSource<bool> _changeSignal = NewChangeSignal();
        private long _revision;
        private int _retainedBytes;

        public SharedDataStore(string scopeId, int maxEntries = 1024,
            int maxRetainedBytes = 4 * 1024 * 1024)
        {
            ValidateScope(scopeId);
            if (maxEntries <= 0 || maxEntries > MaximumEntries)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            if (maxRetainedBytes <= 0 || maxRetainedBytes > MaximumRetainedBytes)
                throw new ArgumentOutOfRangeException(nameof(maxRetainedBytes));
            ScopeId = scopeId;
            _maxEntries = maxEntries;
            _maxRetainedBytes = maxRetainedBytes;
        }

        public string ScopeId { get; }
        public int MaxEntries => _maxEntries;
        public int MaxRetainedBytes => _maxRetainedBytes;
        public int Count { get { lock (_gate) return _values.Count; } }
        public int RetainedBytes { get { lock (_gate) return _retainedBytes; } }

        /// <summary>
        /// Atomically capture a bounded set of existing values plus an opaque,
        /// instance-bound revision token suitable for WaitForChangeAsync.
        /// Missing keys are omitted from the values dictionary.
        /// </summary>
        public MacroValue Snapshot(IReadOnlyList<string> keys)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            if (keys.Count > MaximumSnapshotKeys)
                throw new ArgumentOutOfRangeException(nameof(keys), "Snapshot key count exceeds limit");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            var frozen = new string[keys.Count];
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                ValidateKey(key);
                if (!unique.Add(key))
                    throw new ArgumentException("Snapshot keys must be unique", nameof(keys));
                frozen[i] = key;
            }

            lock (_gate)
            {
                var selected = new Dictionary<string, MacroValue>(StringComparer.Ordinal);
                foreach (string key in frozen)
                    if (_values.TryGetValue(key, out MacroValue? value))
                        selected.Add(key, value);
                var result = MacroValue.FromDictionary(
                    new Dictionary<string, MacroValue>(StringComparer.Ordinal)
                    {
                        ["revision"] = MacroValue.From(RevisionTokenLocked()),
                        ["values"] = MacroValue.FromDictionary(selected)
                    });
                if (!TryMeasureValue(result, out _))
                    throw new ArgumentOutOfRangeException(nameof(keys),
                        "Snapshot exceeds shared-data value limit");
                return result;
            }
        }

        /// <summary>
        /// Await a semantic change after an opaque snapshot revision. This is
        /// event-driven; cancellation never becomes a normal timeout result.
        /// </summary>
        public async Task<bool> WaitForChangeAsync(string revisionToken, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (revisionToken == null) throw new ArgumentNullException(nameof(revisionToken));
            if (timeout < TimeSpan.Zero || timeout > MaximumChangeWait)
                throw new ArgumentOutOfRangeException(nameof(timeout));
            cancellationToken.ThrowIfCancellationRequested();

            Task changed;
            lock (_gate)
            {
                long observed = ParseRevisionTokenLocked(revisionToken);
                if (observed != _revision) return true;
                if (timeout == TimeSpan.Zero) return false;
                changed = _changeSignal.Task;
            }

            Task delay = Task.Delay(timeout, cancellationToken);
            Task completed = await Task.WhenAny(changed, delay).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return completed == changed;
        }

        public bool TryGet(string key, out MacroValue? value)
        {
            ValidateKey(key);
            lock (_gate) return _values.TryGetValue(key, out value);
        }

        public bool Contains(string key)
        {
            ValidateKey(key);
            lock (_gate) return _values.ContainsKey(key);
        }

        public bool Remove(string key)
        {
            ValidateKey(key);
            TaskCompletionSource<bool>? signal;
            lock (_gate)
            {
                if (!_values.Remove(key)) return false;
                _retainedBytes -= _weights[key];
                _weights.Remove(key);
                signal = AdvanceRevisionLocked();
            }
            signal.TrySetResult(true);
            return true;
        }

        public void Clear()
        {
            TaskCompletionSource<bool>? signal = null;
            lock (_gate)
            {
                if (_values.Count == 0) return;
                _values.Clear();
                _weights.Clear();
                _retainedBytes = 0;
                signal = AdvanceRevisionLocked();
            }
            signal.TrySetResult(true);
        }

        /// <summary>
        /// Atomically add or replace one immutable value. False means a configured
        /// entry, value, or retained-memory resource limit would be exceeded.
        /// </summary>
        public bool TrySet(string key, MacroValue value)
        {
            ValidateKey(key);
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (value.Kind == MacroValueKind.Unit)
                throw new ArgumentException("Shared data cannot store unit", nameof(value));
            if (!TryWeight(key, value, out int weight)) return false;

            TaskCompletionSource<bool>? signal = null;
            lock (_gate)
            {
                if (!CanStoreLocked(key, weight)) return false;
                if (_values.TryGetValue(key, out MacroValue? existing)
                    && CollectionValueOperations.StructuralEquals(existing, value))
                    return true;
                SetLocked(key, value, weight);
                signal = AdvanceRevisionLocked();
            }
            signal.TrySetResult(true);
            return true;
        }

        internal SharedMutationResult AddNumber(string key, double delta, out MacroValue? result)
        {
            ValidateKey(key);
            result = null;
            if (double.IsNaN(delta) || double.IsInfinity(delta))
                return SharedMutationResult.TypeMismatch;

            lock (_gate)
            {
                double current = 0;
                if (_values.TryGetValue(key, out MacroValue? existing))
                {
                    if (existing.Kind != MacroValueKind.Number)
                        return SharedMutationResult.TypeMismatch;
                    current = existing.AsNumber();
                }
                double next = current + delta;
                if (double.IsNaN(next) || double.IsInfinity(next))
                    return SharedMutationResult.TypeMismatch;
                var value = MacroValue.From(next);
                if (!TryWeight(key, value, out int weight) || !CanStoreLocked(key, weight))
                    return SharedMutationResult.ResourceLimit;
                bool changed = !_values.TryGetValue(key, out MacroValue? before)
                    || !CollectionValueOperations.StructuralEquals(before, value);
                SetLocked(key, value, weight);
                result = value;
                if (!changed) return SharedMutationResult.Success;
                var signal = AdvanceRevisionLocked();
                ThreadPool.QueueUserWorkItem(_ => signal.TrySetResult(true));
                return SharedMutationResult.Success;
            }
        }

        internal SharedMutationResult CompareExchange(string key, MacroValue expected,
            MacroValue replacement)
        {
            ValidateKey(key);
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            if (replacement == null) throw new ArgumentNullException(nameof(replacement));
            if (expected.Kind == MacroValueKind.Unit || replacement.Kind == MacroValueKind.Unit)
                return SharedMutationResult.TypeMismatch;
            if (!TryWeight(key, replacement, out int weight))
                return SharedMutationResult.ResourceLimit;

            lock (_gate)
            {
                if (!_values.TryGetValue(key, out MacroValue? existing))
                    return SharedMutationResult.ComparisonFailed;
                if (!CollectionValueOperations.StructuralEquals(existing, expected))
                    return SharedMutationResult.ComparisonFailed;
                if (!CanStoreLocked(key, weight))
                    return SharedMutationResult.ResourceLimit;
                if (CollectionValueOperations.StructuralEquals(existing, replacement))
                    return SharedMutationResult.Success;
                SetLocked(key, replacement, weight);
                var signal = AdvanceRevisionLocked();
                ThreadPool.QueueUserWorkItem(_ => signal.TrySetResult(true));
                return SharedMutationResult.Success;
            }
        }

        private static TaskCompletionSource<bool> NewChangeSignal()
            => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource<bool> AdvanceRevisionLocked()
        {
            _revision = checked(_revision + 1);
            var previous = _changeSignal;
            _changeSignal = NewChangeSignal();
            return previous;
        }

        private string RevisionTokenLocked()
            => _instanceId + ":" + _revision.ToString(CultureInfo.InvariantCulture);

        private long ParseRevisionTokenLocked(string token)
        {
            string prefix = _instanceId + ":";
            if (!token.StartsWith(prefix, StringComparison.Ordinal))
                throw new ArgumentException("Shared-data revision belongs to another store",
                    nameof(token));
            string number = token.Substring(prefix.Length);
            if (!long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture,
                out long revision) || revision < 0 || revision > _revision)
                throw new ArgumentException("Invalid shared-data revision", nameof(token));
            return revision;
        }

        private bool CanStoreLocked(string key, int weight)
        {
            bool exists = _values.ContainsKey(key);
            if (!exists && _values.Count >= _maxEntries) return false;
            int oldWeight = exists ? _weights[key] : 0;
            return (long)_retainedBytes - oldWeight + weight <= _maxRetainedBytes;
        }

        private void SetLocked(string key, MacroValue value, int weight)
        {
            int oldWeight = _weights.TryGetValue(key, out int old) ? old : 0;
            _values[key] = value;
            _weights[key] = weight;
            _retainedBytes = checked(_retainedBytes - oldWeight + weight);
        }

        private static bool TryWeight(string key, MacroValue value, out int weight)
        {
            if (!TryMeasureValue(value, out int valueBytes))
            {
                weight = 0;
                return false;
            }
            try
            {
                weight = checked(StrictUtf8.GetByteCount(key) + valueBytes);
                return true;
            }
            catch (OverflowException)
            {
                weight = 0;
                return false;
            }
        }

        private static void ValidateScope(string scopeId)
        {
            if (string.IsNullOrWhiteSpace(scopeId) || scopeId.Length > 256)
                throw new ArgumentException("Shared-data scope must be nonempty and bounded",
                    nameof(scopeId));
            ValidateUnicode(scopeId, nameof(scopeId));
        }

        private static void ValidateKey(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key.Length == 0)
                throw new ArgumentException("Shared-data key cannot be empty", nameof(key));
            ValidateUnicode(key, nameof(key));
            if (key.Length > MaximumKeyChars || StrictUtf8.GetByteCount(key) > MaximumKeyBytes)
                throw new ArgumentOutOfRangeException(nameof(key),
                    "Shared-data key exceeds size limit");
        }

        private static void ValidateUnicode(string value, string parameter)
        {
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Invalid Unicode", parameter, error);
            }
        }

        private static bool TryMeasureValue(MacroValue value, out int bytes)
        {
            int elements = 0;
            long measured = Measure(value, 0, ref elements);
            if (measured < 0 || measured > MaximumValueBytes)
            {
                bytes = 0;
                return false;
            }
            bytes = (int)measured;
            return true;
        }

        private static long Measure(MacroValue value, int depth, ref int elements)
        {
            if (depth > MaximumValueDepth) return -1;
            switch (value.Kind)
            {
                case MacroValueKind.Number:
                case MacroValueKind.Bool:
                case MacroValueKind.Duration:
                    return 16;
                case MacroValueKind.String:
                    return 16L + StrictUtf8.GetByteCount(value.AsString());
                case MacroValueKind.Array:
                    {
                        var values = value.AsArray();
                        if (values.Count > MaximumValueElements - elements) return -1;
                        elements += values.Count;
                        long total = 16L + 8L * values.Count;
                        foreach (var item in values)
                        {
                            long child = Measure(item, depth + 1, ref elements);
                            if (child < 0 || (total += child) > MaximumValueBytes) return -1;
                        }
                        return total;
                    }
                case MacroValueKind.Dictionary:
                    {
                        var values = value.AsDictionary();
                        if (values.Count > MaximumValueElements - elements) return -1;
                        elements += values.Count;
                        long total = 16L + 16L * values.Count;
                        foreach (var pair in values)
                        {
                            long child = Measure(pair.Value, depth + 1, ref elements);
                            if (child < 0) return -1;
                            total += StrictUtf8.GetByteCount(pair.Key) + child;
                            if (total > MaximumValueBytes) return -1;
                        }
                        return total;
                    }
                default:
                    return -1;
            }
        }
    }

    /// <summary>
    /// Optional host-independent provider bound to one explicit SharedDataStore.
    /// Persistence is intentionally outside this provider.
    /// </summary>
    public static class SharedDataProvider
    {
        private const string ProviderId = "org.minimacro2.shared";

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors(SharedDataStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            string version = ScopeBoundVersion(store.ScopeId);
            var descriptors = new List<CommandDescriptor>
            {
                new CommandDescriptor(ProviderId, version, "get", "shared_get",
                    CommandKind.Function, 1, 2, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if (store.TryGet(args[0].AsString(), out MacroValue? value))
                                return Task.FromResult(value!);
                            if (args.Count == 2) return Task.FromResult(args[1]);
                            throw new ProviderCommandException(
                                "MM2-E-PROVIDER-SHARED-KEY",
                                "Shared-data key was not found");
                        }
                        catch (ProviderCommandException) { throw; }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data key exceeds its resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data key");
                        }
                    }, "Read one value or return the supplied default", hasEffects: false),
                Exists(version, store, "exists", "shared_exists"),
                // Compatibility alias retained from the first extension build.
                Exists(version, store, "has", "shared_has"),
                new CommandDescriptor(ProviderId, version, "set", "shared_set",
                    CommandKind.Action, 2, 2, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            string key = args[0].AsString();
                            if (!store.TrySet(key, args[1]))
                                throw Budget("Shared-data store resource limit exceeded");
                            token.ThrowIfCancellationRequested();
                            return Task.FromResult(MacroValue.Unit);
                        }
                        catch (ProviderCommandException) { throw; }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data resource limit exceeded");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data key or value");
                        }
                    }, "Set one immutable value in the registered shared-data scope"),
                new CommandDescriptor(ProviderId, version, "remove", "shared_remove",
                    CommandKind.Action, 1, 1, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try { store.Remove(args[0].AsString()); }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data key exceeds its resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data key");
                        }
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(MacroValue.Unit);
                    }, "Remove one key from the registered shared-data scope",
                    new[] { MacroValueKind.String }),
                new CommandDescriptor(ProviderId, version, "clear", "shared_clear",
                    CommandKind.Action, 0, 0, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        store.Clear();
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(MacroValue.Unit);
                    }, "Atomically clear the registered shared-data scope"),
                new CommandDescriptor(ProviderId, version, "add", "shared_add",
                    CommandKind.Function, 2, 2, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        SharedMutationResult status;
                        MacroValue? value;
                        try
                        {
                            status = store.AddNumber(args[0].AsString(),
                                args[1].AsNumber(), out value);
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data key exceeds its resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data counter arguments");
                        }
                        if (status == SharedMutationResult.ResourceLimit)
                            throw Budget("Shared-data counter exceeds a resource limit");
                        if (status == SharedMutationResult.TypeMismatch)
                            throw Data("Shared-data counter must contain a finite number");
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(value!);
                    }, "Atomically add a numeric delta; a missing counter starts at zero",
                    new[] { MacroValueKind.String, MacroValueKind.Number },
                    MacroValueKind.Number),
                new CommandDescriptor(ProviderId, version, "compare-exchange",
                    "shared_compare_exchange", CommandKind.Function, 3, 3, "",
                    (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        SharedMutationResult status;
                        try
                        {
                            status = store.CompareExchange(args[0].AsString(), args[1], args[2]);
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data key exceeds its resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data compare-exchange arguments");
                        }
                        if (status == SharedMutationResult.ResourceLimit)
                            throw Budget("Shared-data conditional update exceeds a resource limit");
                        if (status == SharedMutationResult.TypeMismatch)
                            throw Data("Shared-data conditional update requires normal values");
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(
                            MacroValue.From(status == SharedMutationResult.Success));
                    }, "Atomically replace a value only when it structurally equals expected",
                    resultKind: MacroValueKind.Bool),
                new CommandDescriptor(ProviderId, version, "snapshot", "shared_snapshot",
                    CommandKind.Function, 1, 1, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            MacroValue result = store.Snapshot(SnapshotKeys(args[0]));
                            token.ThrowIfCancellationRequested();
                            return Task.FromResult(result);
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Shared-data snapshot exceeds a resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data snapshot request");
                        }
                    }, "Atomically capture selected existing values and an opaque store revision",
                    new[] { MacroValueKind.Array }, MacroValueKind.Dictionary, false),
                new CommandDescriptor(ProviderId, version, "wait-change", "shared_wait_change",
                    CommandKind.Function, 2, 2, "", async (args, token) =>
                    {
                        try
                        {
                            bool changed = await store.WaitForChangeAsync(args[0].AsString(),
                                args[1].AsDuration(), token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            return MacroValue.From(changed);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Data("Shared-data change wait timeout must be 0..10 minutes");
                        }
                        catch (Exception error) when (error is ArgumentException ||
                            error is InvalidOperationException)
                        {
                            throw Data("Invalid shared-data revision or wait arguments");
                        }
                    }, "Wait without polling until the shared store revision changes or timeout expires",
                    new[] { MacroValueKind.String, MacroValueKind.Duration },
                    MacroValueKind.Bool, false)
            };
            SharedDataEditorMetadata.Apply(descriptors);
            return Array.AsReadOnly(descriptors.ToArray());
        }

        private static IReadOnlyList<string> SnapshotKeys(MacroValue value)
        {
            var items = value.AsArray();
            if (items.Count > SharedDataStore.MaximumSnapshotKeys)
                throw new ArgumentOutOfRangeException(nameof(value));
            var keys = new string[items.Count];
            for (int i = 0; i < items.Count; i++)
                keys[i] = items[i].AsString();
            return Array.AsReadOnly(keys);
        }

        public static void Register(CommandRegistry registry, SharedDataStore store)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors(store));
        }

        private static CommandDescriptor Exists(string version, SharedDataStore store,
            string commandId, string sourceName)
            => new CommandDescriptor(ProviderId, version, commandId, sourceName,
                CommandKind.Function, 1, 1, "", (args, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        return Task.FromResult(
                            MacroValue.From(store.Contains(args[0].AsString())));
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        throw Budget("Shared-data key exceeds its resource limit");
                    }
                    catch (Exception error) when (error is ArgumentException ||
                        error is InvalidOperationException)
                    {
                        throw Data("Invalid shared-data key");
                    }
                }, "Check one key in the registered shared-data scope",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false);

        private static ProviderCommandException Data(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-SHARED-DATA", message);

        private static ProviderCommandException Budget(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-SHARED-BUDGET", message);

        private static string ScopeBoundVersion(string scopeId)
        {
            byte[] digest;
            using (var sha = SHA256.Create())
                digest = sha.ComputeHash(Encoding.UTF8.GetBytes(scopeId));
            var builder = new StringBuilder("2-");
            for (int i = 0; i < 12; i++)
                builder.Append(digest[i].ToString("x2"));
            return builder.ToString();
        }
    }
}
