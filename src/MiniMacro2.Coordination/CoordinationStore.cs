using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Coordination
{
    internal enum CoordinationSendResult
    {
        Sent,
        ResourceLimit
    }

    internal sealed class CoordinationLimitException : Exception
    {
        internal CoordinationLimitException(string message) : base(message) { }
    }

    /// <summary>
    /// Host-owned, thread-safe in-memory coordination scope. No process-global bus
    /// is created; independent hosts communicate only when given the same store.
    /// </summary>
    public sealed class CoordinationStore
    {
        public const int MaximumQueueNames = 4096;
        public const int MaximumSignalNames = 4096;
        public const int MaximumMessagesPerQueue = 4096;
        public const int MaximumRetainedMessages = 65_536;
        public const int MaximumWaiters = 4096;
        public const int MaximumRetainedBytes = 16 * 1024 * 1024;
        public const int MaximumMessageBytes = 1024 * 1024;
        public const int MaximumNameChars = 256;
        public const int MaximumNameBytes = 1024;

        private const int MaximumValueDepth = 64;
        private const int MaximumValueElements = 65_536;
        private static readonly TimeSpan MaximumWait = TimeSpan.FromMinutes(10);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly object _gate = new object();
        private readonly Dictionary<string, MessageQueueState> _queues =
            new Dictionary<string, MessageQueueState>(StringComparer.Ordinal);
        private readonly Dictionary<string, SignalState> _signals =
            new Dictionary<string, SignalState>(StringComparer.Ordinal);
        private readonly int _maxQueueNames;
        private readonly int _maxSignalNames;
        private readonly int _maxMessagesPerQueue;
        private readonly int _maxRetainedMessages;
        private readonly int _maxWaiters;
        private readonly int _maxRetainedBytes;
        private int _retainedMessages;
        private int _retainedBytes;
        private int _waiters;

        public CoordinationStore(string scopeId, int maxQueueNames = 128,
            int maxSignalNames = 1024, int maxMessagesPerQueue = 256,
            int maxRetainedMessages = 4096, int maxWaiters = 1024,
            int maxRetainedBytes = 4 * 1024 * 1024)
        {
            ValidateScope(scopeId);
            ValidateLimit(maxQueueNames, MaximumQueueNames, nameof(maxQueueNames));
            ValidateLimit(maxSignalNames, MaximumSignalNames, nameof(maxSignalNames));
            ValidateLimit(maxMessagesPerQueue, MaximumMessagesPerQueue,
                nameof(maxMessagesPerQueue));
            ValidateLimit(maxRetainedMessages, MaximumRetainedMessages,
                nameof(maxRetainedMessages));
            ValidateLimit(maxWaiters, MaximumWaiters, nameof(maxWaiters));
            ValidateLimit(maxRetainedBytes, MaximumRetainedBytes, nameof(maxRetainedBytes));
            ScopeId = scopeId;
            _maxQueueNames = maxQueueNames;
            _maxSignalNames = maxSignalNames;
            _maxMessagesPerQueue = maxMessagesPerQueue;
            _maxRetainedMessages = maxRetainedMessages;
            _maxWaiters = maxWaiters;
            _maxRetainedBytes = maxRetainedBytes;
        }

        public string ScopeId { get; }

        internal CoordinationSendResult Send(string queueName, MacroValue value)
        {
            ValidateName(queueName, nameof(queueName));
            if (value == null || value.Kind == MacroValueKind.Unit)
                throw new ArgumentException("Messages require a normal MiniMacro2 value",
                    nameof(value));
            if (!TryMeasure(value, out int weight))
                return CoordinationSendResult.ResourceLimit;

            MessageWaiter? delivery = null;
            lock (_gate)
            {
                MessageQueueState state = GetOrCreateQueueLocked(queueName);
                if (state.Waiters.Count != 0)
                {
                    delivery = state.Waiters.First!.Value;
                    state.Waiters.RemoveFirst();
                    delivery.Node = null;
                    _waiters--;
                    RemoveQueueIfUnusedLocked(queueName, state);
                }
                else
                {
                    if (state.Messages.Count >= _maxMessagesPerQueue
                        || _retainedMessages >= _maxRetainedMessages
                        || weight > _maxRetainedBytes - _retainedBytes)
                        return CoordinationSendResult.ResourceLimit;
                    state.Messages.Enqueue(new RetainedMessage(value, weight));
                    _retainedMessages++;
                    _retainedBytes += weight;
                }
            }
            delivery?.Completion.TrySetResult(value);
            return CoordinationSendResult.Sent;
        }

        internal MacroValue? Receive(string queueName)
        {
            ValidateName(queueName, nameof(queueName));
            lock (_gate)
            {
                if (!_queues.TryGetValue(queueName, out MessageQueueState? state)
                    || state.Messages.Count == 0)
                    return null;
                RetainedMessage message = state.Messages.Dequeue();
                _retainedMessages--;
                _retainedBytes -= message.Weight;
                RemoveQueueIfUnusedLocked(queueName, state);
                return message.Value;
            }
        }

        internal async Task<MacroValue?> WaitForMessageAsync(string queueName,
            TimeSpan timeout, CancellationToken cancellationToken)
        {
            ValidateName(queueName, nameof(queueName));
            ValidateTimeout(timeout);
            cancellationToken.ThrowIfCancellationRequested();

            MessageWaiter waiter;
            lock (_gate)
            {
                if (_queues.TryGetValue(queueName, out MessageQueueState? current)
                    && current.Messages.Count != 0)
                {
                    RetainedMessage message = current.Messages.Dequeue();
                    _retainedMessages--;
                    _retainedBytes -= message.Weight;
                    RemoveQueueIfUnusedLocked(queueName, current);
                    return message.Value;
                }
                if (timeout == TimeSpan.Zero) return null;
                if (_waiters >= _maxWaiters)
                    throw new CoordinationLimitException("Coordination waiter limit exceeded");
                MessageQueueState state = GetOrCreateQueueLocked(queueName);
                waiter = new MessageWaiter(queueName);
                waiter.Node = state.Waiters.AddLast(waiter);
                _waiters++;
            }

            using (cancellationToken.Register(() => CancelMessageWaiter(waiter)))
            using (var timerStop = new CancellationTokenSource())
            {
                Task timer = Task.Delay(timeout, timerStop.Token);
                Task completed = await Task.WhenAny(waiter.Completion.Task, timer)
                    .ConfigureAwait(false);
                if (completed == timer) TimeoutMessageWaiter(waiter);
                else timerStop.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                return await waiter.Completion.Task.ConfigureAwait(false);
            }
        }

        internal void SetSignal(string name)
        {
            ValidateName(name, nameof(name));
            SignalWaiter[] wake;
            lock (_gate)
            {
                SignalState state = GetOrCreateSignalLocked(name);
                if (state.IsSet) return;
                state.IsSet = true;
                wake = new SignalWaiter[state.Waiters.Count];
                state.Waiters.CopyTo(wake, 0);
                foreach (SignalWaiter waiter in wake) waiter.Node = null;
                state.Waiters.Clear();
                _waiters -= wake.Length;
            }
            foreach (SignalWaiter waiter in wake)
                waiter.Completion.TrySetResult(true);
        }

        internal void ResetSignal(string name)
        {
            ValidateName(name, nameof(name));
            lock (_gate)
            {
                if (!_signals.TryGetValue(name, out SignalState? state)) return;
                state.IsSet = false;
                RemoveSignalIfUnusedLocked(name, state);
            }
        }

        internal bool IsSignalSet(string name)
        {
            ValidateName(name, nameof(name));
            lock (_gate)
                return _signals.TryGetValue(name, out SignalState? state) && state.IsSet;
        }

        internal async Task<bool> WaitForSignalAsync(string name, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            ValidateName(name, nameof(name));
            ValidateTimeout(timeout);
            cancellationToken.ThrowIfCancellationRequested();

            SignalWaiter waiter;
            lock (_gate)
            {
                if (_signals.TryGetValue(name, out SignalState? current) && current.IsSet)
                    return true;
                if (timeout == TimeSpan.Zero) return false;
                if (_waiters >= _maxWaiters)
                    throw new CoordinationLimitException("Coordination waiter limit exceeded");
                SignalState state = GetOrCreateSignalLocked(name);
                waiter = new SignalWaiter(name);
                waiter.Node = state.Waiters.AddLast(waiter);
                _waiters++;
            }

            using (cancellationToken.Register(() => CancelSignalWaiter(waiter)))
            using (var timerStop = new CancellationTokenSource())
            {
                Task timer = Task.Delay(timeout, timerStop.Token);
                Task completed = await Task.WhenAny(waiter.Completion.Task, timer)
                    .ConfigureAwait(false);
                if (completed == timer) TimeoutSignalWaiter(waiter);
                else timerStop.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                return await waiter.Completion.Task.ConfigureAwait(false);
            }
        }

        private MessageQueueState GetOrCreateQueueLocked(string name)
        {
            if (_queues.TryGetValue(name, out MessageQueueState? state)) return state;
            if (_queues.Count >= _maxQueueNames)
                throw new CoordinationLimitException("Coordination queue-name limit exceeded");
            state = new MessageQueueState();
            _queues.Add(name, state);
            return state;
        }

        private SignalState GetOrCreateSignalLocked(string name)
        {
            if (_signals.TryGetValue(name, out SignalState? state)) return state;
            if (_signals.Count >= _maxSignalNames)
                throw new CoordinationLimitException("Coordination signal-name limit exceeded");
            state = new SignalState();
            _signals.Add(name, state);
            return state;
        }

        private void CancelMessageWaiter(MessageWaiter waiter)
        {
            bool removed = false;
            lock (_gate)
            {
                if (waiter.Node != null
                    && _queues.TryGetValue(waiter.Name, out MessageQueueState? state))
                {
                    state.Waiters.Remove(waiter.Node);
                    waiter.Node = null;
                    _waiters--;
                    RemoveQueueIfUnusedLocked(waiter.Name, state);
                    removed = true;
                }
            }
            if (removed) waiter.Completion.TrySetCanceled();
        }

        private void TimeoutMessageWaiter(MessageWaiter waiter)
        {
            bool removed = false;
            lock (_gate)
            {
                if (waiter.Node != null
                    && _queues.TryGetValue(waiter.Name, out MessageQueueState? state))
                {
                    state.Waiters.Remove(waiter.Node);
                    waiter.Node = null;
                    _waiters--;
                    RemoveQueueIfUnusedLocked(waiter.Name, state);
                    removed = true;
                }
            }
            if (removed) waiter.Completion.TrySetResult(null);
        }

        private void CancelSignalWaiter(SignalWaiter waiter)
        {
            bool removed = false;
            lock (_gate)
            {
                if (waiter.Node != null
                    && _signals.TryGetValue(waiter.Name, out SignalState? state))
                {
                    state.Waiters.Remove(waiter.Node);
                    waiter.Node = null;
                    _waiters--;
                    RemoveSignalIfUnusedLocked(waiter.Name, state);
                    removed = true;
                }
            }
            if (removed) waiter.Completion.TrySetCanceled();
        }

        private void TimeoutSignalWaiter(SignalWaiter waiter)
        {
            bool removed = false;
            lock (_gate)
            {
                if (waiter.Node != null
                    && _signals.TryGetValue(waiter.Name, out SignalState? state))
                {
                    state.Waiters.Remove(waiter.Node);
                    waiter.Node = null;
                    _waiters--;
                    RemoveSignalIfUnusedLocked(waiter.Name, state);
                    removed = true;
                }
            }
            if (removed) waiter.Completion.TrySetResult(false);
        }

        private void RemoveQueueIfUnusedLocked(string name, MessageQueueState state)
        {
            if (state.Messages.Count == 0 && state.Waiters.Count == 0)
                _queues.Remove(name);
        }

        private void RemoveSignalIfUnusedLocked(string name, SignalState state)
        {
            if (!state.IsSet && state.Waiters.Count == 0)
                _signals.Remove(name);
        }

        private static void ValidateScope(string scopeId)
        {
            if (string.IsNullOrWhiteSpace(scopeId) || scopeId.Length > 256)
                throw new ArgumentException("Coordination scope must be nonempty and bounded",
                    nameof(scopeId));
            ValidateUnicode(scopeId, nameof(scopeId));
        }

        private static void ValidateName(string name, string parameter)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("Coordination name cannot be empty", parameter);
            ValidateUnicode(name, parameter);
            if (name.Length > MaximumNameChars || StrictUtf8.GetByteCount(name) > MaximumNameBytes)
                throw new ArgumentOutOfRangeException(parameter,
                    "Coordination name exceeds size limit");
        }

        private static void ValidateUnicode(string value, string parameter)
        {
            try { StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Invalid Unicode", parameter, error);
            }
        }

        private static void ValidateLimit(int value, int maximum, string parameter)
        {
            if (value <= 0 || value > maximum)
                throw new ArgumentOutOfRangeException(parameter);
        }

        private static void ValidateTimeout(TimeSpan timeout)
        {
            if (timeout < TimeSpan.Zero || timeout > MaximumWait)
                throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        private static bool TryMeasure(MacroValue value, out int bytes)
        {
            int elements = 0;
            long measured = Measure(value, 0, ref elements);
            if (measured < 0 || measured > MaximumMessageBytes)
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
                    var array = value.AsArray();
                    if (array.Count > MaximumValueElements - elements) return -1;
                    elements += array.Count;
                    long arrayTotal = 16L + 8L * array.Count;
                    foreach (MacroValue item in array)
                    {
                        long child = Measure(item, depth + 1, ref elements);
                        if (child < 0 || (arrayTotal += child) > MaximumMessageBytes) return -1;
                    }
                    return arrayTotal;
                case MacroValueKind.Dictionary:
                    var map = value.AsDictionary();
                    if (map.Count > MaximumValueElements - elements) return -1;
                    elements += map.Count;
                    long mapTotal = 16L + 16L * map.Count;
                    foreach (var pair in map)
                    {
                        long child = Measure(pair.Value, depth + 1, ref elements);
                        if (child < 0) return -1;
                        mapTotal += StrictUtf8.GetByteCount(pair.Key) + child;
                        if (mapTotal > MaximumMessageBytes) return -1;
                    }
                    return mapTotal;
                default:
                    return -1;
            }
        }

        private sealed class MessageQueueState
        {
            internal Queue<RetainedMessage> Messages { get; } = new Queue<RetainedMessage>();
            internal LinkedList<MessageWaiter> Waiters { get; } = new LinkedList<MessageWaiter>();
        }

        private sealed class SignalState
        {
            internal bool IsSet { get; set; }
            internal LinkedList<SignalWaiter> Waiters { get; } = new LinkedList<SignalWaiter>();
        }

        private sealed class MessageWaiter
        {
            internal MessageWaiter(string name) { Name = name; }
            internal string Name { get; }
            internal LinkedListNode<MessageWaiter>? Node { get; set; }
            internal TaskCompletionSource<MacroValue?> Completion { get; } =
                new TaskCompletionSource<MacroValue?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class SignalWaiter
        {
            internal SignalWaiter(string name) { Name = name; }
            internal string Name { get; }
            internal LinkedListNode<SignalWaiter>? Node { get; set; }
            internal TaskCompletionSource<bool> Completion { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class RetainedMessage
        {
            internal RetainedMessage(MacroValue value, int weight)
            {
                Value = value;
                Weight = weight;
            }
            internal MacroValue Value { get; }
            internal int Weight { get; }
        }
    }
}
