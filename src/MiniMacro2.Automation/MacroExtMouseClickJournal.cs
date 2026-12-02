namespace MiniMacro2.Automation
{
    /// <summary>
    /// Conservative recovery journal for the event adapter's left-button click.
    /// The owning host serializes access through its physical-input lock.
    /// A callback failure may mean that native mouse-down was already injected.
    /// </summary>
    internal sealed class MacroExtMouseClickJournal
    {
        private bool _pending;

        internal bool HasPendingClick => _pending;
        internal void MarkPending() => _pending = true;
        internal void Complete() => _pending = false;
    }
}
