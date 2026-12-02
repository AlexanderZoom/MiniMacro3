using System;
using System.Collections.Generic;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>One lexical frame; releases its live-value reservations on every exit path.</summary>
    internal sealed class Scope : IDisposable
    {
        private readonly Dictionary<string, string> _readOnly =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, MacroValue> _values =
            new Dictionary<string, MacroValue>(StringComparer.Ordinal);
        private readonly ExecutionResourceBudget _budget;
        private bool _disposed;

        internal Scope(ExecutionResourceBudget budget, Scope? parent = null)
        {
            _budget = budget;
            Parent = parent;
        }

        internal Scope? Parent { get; }

        internal void Declare(string name, MacroValue value, SourceSpan span, bool readOnly = false,
            string? readOnlyMessage = null)
        {
            if (_values.ContainsKey(name)) throw new InvalidOperationException("Duplicate local: " + name);
            _budget.ReserveBinding(value, span);
            _values.Add(name, value);
            if (readOnly)
                _readOnly.Add(name, readOnlyMessage ?? "Cannot assign to for-loop index");
        }

        internal MacroValue Get(string name)
        {
            if (_values.TryGetValue(name, out var value)) return value;
            if (Parent != null) return Parent.Get(name);
            throw new InvalidOperationException("Unknown variable: " + name);
        }

        internal void Assign(string name, MacroValue value, SourceSpan span)
        {
            if (_values.TryGetValue(name, out var oldValue))
            {
                if (_readOnly.TryGetValue(name, out string? message))
                    throw new InvalidOperationException(message);
                _budget.ReplaceBinding(oldValue, value, span);
                _values[name] = value;
                return;
            }
            if (Parent != null) { Parent.Assign(name, value, span); return; }
            throw new InvalidOperationException("Unknown variable: " + name);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var value in _values.Values) _budget.ReleaseBinding(value);
            _values.Clear();
            _readOnly.Clear();
        }
    }
}
