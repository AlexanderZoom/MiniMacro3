namespace MiniMacro2.Automation
{
    /// <summary>
    /// Immutable, read-only diagnostic from one physical event host. It describes
    /// the host's conservative journal, NOT the actual native keyboard or mouse
    /// state. A caller cannot use this snapshot to authorize new input; the
    /// host independently rechecks its lock and session admission on every call.
    /// </summary>
    public sealed class MacroExtInputRecoverySnapshot
    {
        internal MacroExtInputRecoverySnapshot(bool mouseReleasePending,
            bool keyboardRecoveryRequired, bool textInputRecoveryRequired,
            bool hasHeldKeys, bool inputCallbackActive,
            bool maintenance, bool shutdown)
        {
            MouseReleasePending = mouseReleasePending;
            KeyboardRecoveryRequired = keyboardRecoveryRequired;
            TextInputRecoveryRequired = textInputRecoveryRequired;
            HasHeldKeys = hasHeldKeys;
            InputCallbackActive = inputCallbackActive;
            Maintenance = maintenance;
            Shutdown = shutdown;
        }

        /// <summary>An external click callback may have left the left button pressed.</summary>
        public bool MouseReleasePending { get; }
        /// <summary>A keyboard callback may have partially injected or released a chord.</summary>
        public bool KeyboardRecoveryRequired { get; }
        /// <summary>Text callback may have left an unknown physical key held.
        /// Host-confirmed native recovery is required.</summary>
        public bool TextInputRecoveryRequired { get; }
        /// <summary>Includes deliberate, successfully held keys (not automatically an error).</summary>
        public bool HasHeldKeys { get; }
        /// <summary>One input callback or cleanup already owns the host input boundary.</summary>
        public bool InputCallbackActive { get; }
        public bool Maintenance { get; }
        public bool Shutdown { get; }
        /// <summary>Emergency cleanup must succeed before any new physical input.</summary>
        public bool RecoveryQuarantined => MouseReleasePending || KeyboardRecoveryRequired ||
            TextInputRecoveryRequired;
        /// <summary>
        /// Immediate session admission is denied by a recorded input condition.
        /// This is observational only; another session may concurrently acquire
        /// admission, so false does not grant a permission or lease.
        /// </summary>
        public bool LocalInputUnavailable => RecoveryQuarantined || HasHeldKeys ||
            InputCallbackActive || Maintenance || Shutdown;
    }
}
