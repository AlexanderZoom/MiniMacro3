using System;
using System.Collections.Generic;

namespace MiniMacro2.Automation
{
    /// <summary>Order-preserving held-key journal. All calls are guarded by the owning
    /// MacroExtEventHost's session lock; a failed release retains the key for retry.</summary>
    internal sealed class MacroExtHeldKeys
    {
        private readonly HashSet<string> _held = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _pressOrder = new List<string>();

        internal bool HasHeldKeys => _pressOrder.Count != 0;

        internal string[] Mark(IEnumerable<string> keys)
        {
            var added = new List<string>();
            foreach (var key in keys)
            {
                if (!_held.Add(key)) continue;
                _pressOrder.Add(key);
                added.Add(key);
            }
            return added.ToArray();
        }

        internal bool ContainsAll(IEnumerable<string> keys)
        {
            foreach (var key in keys)
                if (!_held.Contains(key)) return false;
            return true;
        }

        internal void Remove(IEnumerable<string> keys)
        {
            foreach (var key in keys)
                if (_held.Remove(key)) _pressOrder.Remove(key);
        }

        internal string[] ReverseSnapshot()
        {
            var result = _pressOrder.ToArray();
            Array.Reverse(result);
            return result;
        }
    }
}
