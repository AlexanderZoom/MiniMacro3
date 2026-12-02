using System;
using System.Collections.Generic;
using System.Text;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    internal enum HostOperationKind { Action, Function, Wait, Log }

    /// <summary>Per-run UTF-8 size and strict sliding-window log limits.</summary>
    internal sealed class ExecutionResourceBudget
    {
        internal const int DefaultStringBytes = 1_048_576;
        internal const int DefaultLogEventsPerMinute = 1000;
        internal const int DefaultHostOperations = 10_000;
        internal const int DefaultLiveBindings = 4096;
        internal const int DefaultLiveStringBytes = 8_388_608;
        internal const int DefaultValueCollectionElements = 65_536;
        internal const int DefaultValueCollectionDepth = 64;
        internal static readonly TimeSpan DefaultRequestedWait = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan LogWindow = TimeSpan.FromMinutes(1);
        private readonly int _maxStringBytes;
        private readonly int _maxLogs;
        private readonly ExecutionClock _clock;
        private readonly int _maxHostOperations;
        private readonly int _maxLiveBindings;
        private readonly int _maxLiveStringBytes;
        private int _liveBindings;
        private long _liveStringBytes;
        internal int PeakLiveBindings { get; private set; }
        internal long PeakLiveStringBytes { get; private set; }
        private readonly TimeSpan _maxRequestedWait;
        private int _hostOperations;
        private int _completedHostOperations;
        private int _actionAttempts;
        private int _functionAttempts;
        private int _waitAttempts;
        private int _logAttempts;
        private TimeSpan _requestedWait;
        private readonly Queue<TimeSpan> _recentLogs = new Queue<TimeSpan>();
        internal int HostOperations => _hostOperations;
        internal int CompletedHostOperations => _completedHostOperations;
        internal int ActionAttempts => _actionAttempts;
        internal int FunctionAttempts => _functionAttempts;
        internal int WaitAttempts => _waitAttempts;
        internal int LogAttempts => _logAttempts;
        internal TimeSpan RequestedWait => _requestedWait;

        internal ExecutionResourceBudget(int maxStringBytes, int maxLogs, ExecutionClock clock,
            int maxHostOperations = DefaultHostOperations, TimeSpan? maxRequestedWait = null,
            int maxLiveBindings = DefaultLiveBindings, int maxLiveStringBytes = DefaultLiveStringBytes)
        {
            _maxStringBytes = maxStringBytes;
            _maxLogs = maxLogs;
            _clock = clock;
            _maxHostOperations = maxHostOperations;
            _maxLiveBindings = maxLiveBindings;
            _maxLiveStringBytes = maxLiveStringBytes;
            _maxRequestedWait = maxRequestedWait ?? DefaultRequestedWait;
        }

        /// <summary>Charge each live lexical binding, including aliases, conservatively.</summary>
        internal void ReserveBinding(MacroValue value, SourceSpan span)
        {
            long bytes = MeasureValue(value, span);
            if (_liveBindings >= _maxLiveBindings || bytes > _maxLiveStringBytes - _liveStringBytes)
                throw MemoryExceeded(span);
            _liveBindings++;
            _liveStringBytes += bytes;
            PeakLiveBindings = Math.Max(PeakLiveBindings, _liveBindings);
            PeakLiveStringBytes = Math.Max(PeakLiveStringBytes, _liveStringBytes);
        }

        /// <summary>Replacement is atomic: failed assignments leave old bindings intact.</summary>
        internal void ReplaceBinding(MacroValue oldValue, MacroValue newValue, SourceSpan span)
        {
            long projected = _liveStringBytes - StringBytesUnchecked(oldValue) + MeasureValue(newValue, span);
            if (projected > _maxLiveStringBytes) throw MemoryExceeded(span);
            _liveStringBytes = projected;
            PeakLiveStringBytes = Math.Max(PeakLiveStringBytes, projected);
        }

        internal void ReleaseBinding(MacroValue value)
        {
            _liveBindings--;
            _liveStringBytes -= StringBytesUnchecked(value);
        }

        private long MeasureValue(MacroValue value, SourceSpan span)
        {
            int elements = 0;
            return MeasureValue(value, span, 0, ref elements);
        }

        private long MeasureValue(MacroValue value, SourceSpan span, int depth, ref int elements)
        {
            if (value.Kind == MacroValueKind.String)
            {
                int bytes = Encoding.UTF8.GetByteCount(value.AsString());
                if (bytes > _maxStringBytes)
                    throw new MacroFault("MM2-E-STRING-BUDGET",
                        "String exceeds the execution size limit", span);
                return bytes;
            }
            if (value.Kind != MacroValueKind.Array && value.Kind != MacroValueKind.Dictionary) return 0;
            if (depth >= DefaultValueCollectionDepth)
                throw new MacroFault("MM2-E-COLLECTION-BUDGET", "Collection nesting limit exceeded", span);
            long bytesTotal = 0;
            if (value.Kind == MacroValueKind.Array)
            {
                var items = value.AsArray();
                if (items.Count > DefaultValueCollectionElements - elements)
                    throw new MacroFault("MM2-E-COLLECTION-BUDGET", "Collection element budget exceeded", span);
                elements += items.Count;
                foreach (var item in items)
                    bytesTotal += MeasureValue(item, span, depth + 1, ref elements);
                return bytesTotal;
            }
            var dictionary = value.AsDictionary();
            if (dictionary.Count > DefaultValueCollectionElements - elements)
                throw new MacroFault("MM2-E-COLLECTION-BUDGET", "Collection element budget exceeded", span);
            elements += dictionary.Count;
            foreach (var pair in dictionary)
            {
                int keyBytes = Encoding.UTF8.GetByteCount(pair.Key);
                if (keyBytes > _maxStringBytes)
                    throw new MacroFault("MM2-E-STRING-BUDGET",
                        "Dictionary key exceeds the execution size limit", span);
                bytesTotal += keyBytes;
                bytesTotal += MeasureValue(pair.Value, span, depth + 1, ref elements);
            }
            return bytesTotal;
        }

        private static long StringBytesUnchecked(MacroValue value)
        {
            if (value.Kind == MacroValueKind.String) return Encoding.UTF8.GetByteCount(value.AsString());
            if (value.Kind != MacroValueKind.Array && value.Kind != MacroValueKind.Dictionary) return 0;
            long total = 0;
            if (value.Kind == MacroValueKind.Array)
            {
                foreach (var item in value.AsArray()) total += StringBytesUnchecked(item);
                return total;
            }
            foreach (var pair in value.AsDictionary())
            {
                total += Encoding.UTF8.GetByteCount(pair.Key);
                total += StringBytesUnchecked(pair.Value);
            }
            return total;
        }

        private static MacroFault MemoryExceeded(SourceSpan span)
            => new MacroFault("MM2-E-MEMORY-BUDGET", "Live local value budget exceeded", span);

        /// <summary>Reserve one external operation before invoking host-owned code.</summary>
        internal void BeforeHostOperation(SourceSpan span, HostOperationKind kind)
        {
            if (_hostOperations >= _maxHostOperations)
                throw new MacroFault("MM2-E-HOST-BUDGET", "Host operation budget exceeded", span);
            _hostOperations++;
            switch (kind)
            {
                case HostOperationKind.Action: _actionAttempts++; break;
                case HostOperationKind.Function: _functionAttempts++; break;
                case HostOperationKind.Wait: _waitAttempts++; break;
                case HostOperationKind.Log: _logAttempts++; break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        /// <summary>Count only a host result accepted after cancellation and contract checks.</summary>
        internal void CompleteHostOperation() => _completedHostOperations++;

        /// <summary>Bound cumulative requested waits even when virtual time advances instantly.</summary>
        internal void BeforeWait(TimeSpan duration, SourceSpan span)
        {
            if (duration < TimeSpan.Zero || duration > _maxRequestedWait - _requestedWait)
                throw new MacroFault("MM2-E-WAIT-BUDGET", "Requested wait budget exceeded", span);
            BeforeHostOperation(span, HostOperationKind.Wait);
            _requestedWait += duration;
        }

        internal void CheckValue(MacroValue value, SourceSpan span)
        {
            long retainedBytes = MeasureValue(value, span);
            if ((value.Kind == MacroValueKind.Array || value.Kind == MacroValueKind.Dictionary)
                && retainedBytes > _maxLiveStringBytes)
                throw MemoryExceeded(span);
        }

        internal void CheckString(string value, SourceSpan span)
        {
            if (Encoding.UTF8.GetByteCount(value) > _maxStringBytes)
                throw new MacroFault("MM2-E-STRING-BUDGET", "String exceeds the execution size limit", span);
        }

        internal MacroValue Concatenate(string left, string right, SourceSpan span)
        {
            long total = (long)Encoding.UTF8.GetByteCount(left) + Encoding.UTF8.GetByteCount(right);
            if (total > _maxStringBytes)
                throw new MacroFault("MM2-E-STRING-BUDGET", "String exceeds the execution size limit", span);
            return MacroValue.From(left + right);
        }

        internal void BeforeLog(SourceSpan span)
        {
            // Validate both independent quotas before reserving either one.
            // Rejected logs must not consume an operation or advance the rate window.
            if (_hostOperations >= _maxHostOperations)
                throw new MacroFault("MM2-E-HOST-BUDGET", "Host operation budget exceeded", span);
            TimeSpan now = _clock.Read(span);
            while (_recentLogs.Count != 0 && now.Ticks - _recentLogs.Peek().Ticks >= LogWindow.Ticks)
                _recentLogs.Dequeue();
            if (_recentLogs.Count >= _maxLogs)
                throw new MacroFault("MM2-E-LOG-BUDGET", "Log event rate limit exceeded", span);
            _recentLogs.Enqueue(now);
            // The quota and clock checks above are complete: reserve exactly one log.
            BeforeHostOperation(span, HostOperationKind.Log);
        }
    }
}
