using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Owns the uncertain keyboard injection state and chord journal. The
    /// MacroExt event host retains the shared input lock, callback admission,
    /// and cleanup ordering across mouse/keyboard. Normal successful holds
    /// remain usable; only failed/cancelled callbacks enter quarantine.
    /// </summary>
    internal sealed class MacroExtKeyboardInput
    {
        private readonly object _gate;
        private readonly Action _begin;
        private readonly Action _end;
        private readonly Func<Action<string[], string>?> _callback;
        private readonly MacroExtHeldKeys _keys = new MacroExtHeldKeys();
        private bool _uncertain;
        private bool _typedTextUncertain;

        internal MacroExtKeyboardInput(object gate, Action begin, Action end,
            Func<Action<string[], string>?> callback)
        {
            _gate = gate;
            _begin = begin;
            _end = end;
            _callback = callback;
        }

        // These members are used under the owner host's _gate lock.
        internal bool HasHeldKeys => _keys.HasHeldKeys;
        internal bool RequiresRecovery => _uncertain;
        // A legacy text callback can inject some characters before throwing.
        // No exact held-key set can be inferred, so require a host-owned
        // verification callback before releasing this separate quarantine.
        internal bool RequiresTypedTextRecovery => _typedTextUncertain;
        internal void ConfirmTextInputRecovered() => _typedTextUncertain = false;
        internal string[] ReverseSnapshot() => _keys.ReverseSnapshot();
        internal void AcknowledgeReleased(string key) => _keys.Remove(new[] { key });
        internal void ClearRecoveryIfReleased()
        {
            if (!_keys.HasHeldKeys) _uncertain = false;
        }

        internal Task TypeAsync(string text, CancellationToken token,
            Func<Action<string>?> handlerFactory)
        {
            token.ThrowIfCancellationRequested();
            var handler = handlerFactory() ??
                throw new InvalidOperationException("Missing host event handler: OnTypeText");
            _begin();
            try
            {
                token.ThrowIfCancellationRequested();
                // Quarantine *before* untrusted input: it may fail after typing
                // or after a keyboard key-down that cannot be reconstructed.
                lock (_gate) _typedTextUncertain = true;
                handler(text);
                token.ThrowIfCancellationRequested();
                lock (_gate) _typedTextUncertain = false;
                return Task.CompletedTask;
            }
            finally { _end(); }
        }

        internal Task DownAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string[] keys = MacroExtKeyChord.Parse(name);
            var handler = _callback() ?? throw Missing();
            token.ThrowIfCancellationRequested();
            _begin();
            try
            {
                lock (_gate) _keys.Mark(keys);
                try
                {
                    token.ThrowIfCancellationRequested();
                    MacroExtCallbackBoundary.DispatchKeyboard(handler, keys, "down");
                    token.ThrowIfCancellationRequested();
                }
                catch
                {
                    lock (_gate) _uncertain = true;
                    throw;
                }
                return Task.CompletedTask;
            }
            finally { _end(); }
        }

        internal Task UpAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string[] keys = MacroExtKeyChord.Parse(name);
            var handler = _callback() ?? throw Missing();
            token.ThrowIfCancellationRequested();
            _begin();
            try
            {
                // Validate ownership atomically before any external release.
                lock (_gate)
                    if (!_keys.ContainsAll(keys))
                        throw new InvalidOperationException("Key was not held by this host session");
                token.ThrowIfCancellationRequested();
                try
                {
                    MacroExtCallbackBoundary.DispatchKeyboard(handler, keys, "up");
                    token.ThrowIfCancellationRequested();
                    lock (_gate) _keys.Remove(keys);
                }
                catch
                {
                    lock (_gate) _uncertain = true;
                    throw;
                }
                return Task.CompletedTask;
            }
            finally { _end(); }
        }

        internal Task PressAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string[] keys = MacroExtKeyChord.Parse(name);
            var handler = _callback() ?? throw Missing();
            token.ThrowIfCancellationRequested();
            _begin();
            try
            {
                string[] newlyHeld;
                lock (_gate) newlyHeld = _keys.Mark(keys);
                try
                {
                    token.ThrowIfCancellationRequested();
                    MacroExtCallbackBoundary.DispatchKeyboard(handler, keys, "press");
                    token.ThrowIfCancellationRequested();
                    // Retain modifiers intentionally held by a previous keydown.
                    lock (_gate) _keys.Remove(newlyHeld);
                }
                catch
                {
                    lock (_gate) _uncertain = true;
                    throw;
                }
                return Task.CompletedTask;
            }
            finally { _end(); }
        }

        private static InvalidOperationException Missing() =>
            new InvalidOperationException("Missing host event handler: OnSendKeyboardKey");
    }
}
