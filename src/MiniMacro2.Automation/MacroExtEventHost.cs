using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Standalone, headless bridge for the legacy MacroExt event shape. The owning
    /// application supplies event handlers; no legacy assembly or UI is loaded.
    /// Create one instance per physical input resource shared by its sessions.
    /// </summary>
    public sealed class MacroExtEventHost : IExecutionHost, IExecutionCleanup,
        IAutomationActions, IExtendedInputActions, IScreenQueryActions, IRuleCommandActions,
        IAsyncExecutionSessionLease, IPhysicalCursorActions
    {
        private readonly object _gate = new object();
        private readonly HostSessionAdmissionGate _sessionGate;
        private readonly PhysicalPixelBounds? _physicalBounds;
        private readonly PhysicalMonitorLayout? _physicalLayout;
        private readonly bool _trustedCursorOnly;
        private readonly WindowsPhysicalDesktopSnapshot? _strictCursorSnapshot;
        private readonly IWindowsPhysicalCursorSource? _strictCursorSource;
        private bool _inputBusy;
        // Keyboard injection and uncertain-state ownership are isolated from
        // callback admission and the mouse release journal.
        private readonly MacroExtKeyboardInput _keyboardInput;
        private bool _shutdownFinalized;
        private TaskCompletionSource<bool>? _inputDrained;
        private int _activeCallbacks;
        private TaskCompletionSource<bool>? _callbacksDrained;

        // A host-owned callback may outlive the method that invoked it (OnWaitAsync).
        // Maintenance must drain all such calls before a provider can be unloaded.
        private IDisposable EnterCallback()
        {
            lock (_gate)
            {
                var admission = _sessionGate.Snapshot();
                if (admission.IsInMaintenance || admission.IsShutdown)
                    throw new InvalidOperationException(
                        "Host callbacks are closed for maintenance or shutdown");
                if (_activeCallbacks++ == 0)
                    _callbacksDrained = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                return new CallbackLease(this);
            }
        }

        private void LeaveCallback()
        {
            lock (_gate)
            {
                if (--_activeCallbacks == 0)
                {
                    _callbacksDrained?.TrySetResult(true);
                    _callbacksDrained = null;
                }
            }
        }

        private Task WaitForCallbacksAsync(CancellationToken token)
        {
            Task pending;
            lock (_gate) pending = _callbacksDrained?.Task ?? Task.CompletedTask;
            return MacroExtCallbackBoundary.WaitForDrainAsync(pending, token);
        }

        private Task WaitForInputAsync(CancellationToken token)
        {
            Task pending;
            lock (_gate) pending = _inputDrained?.Task ?? Task.CompletedTask;
            return MacroExtCallbackBoundary.WaitForDrainAsync(pending, token);
        }

        private sealed class CallbackLease : IDisposable
        {
            private MacroExtEventHost? _owner;
            internal CallbackLease(MacroExtEventHost owner) { _owner = owner; }
            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.LeaveCallback();
        }

        /// <summary>Preserve the public parameterless host constructor.</summary>
        public MacroExtEventHost() : this(256) { }

        /// <summary>
        /// Create a physical-input host with a bounded FIFO wait queue. Only one
        /// macro may own the host; the limit controls pending sessions, not active
        /// input concurrency. The runtime waits only when explicitly opted in.
        /// </summary>
        public MacroExtEventHost(int maxPendingSessions) : this(maxPendingSessions, null) { }

        /// <summary>
        /// Optionally enforce the immutable physical virtual-desktop rectangle
        /// declared by the application. Logical DPI coordinates are never
        /// inferred or converted by this host or by MiniMacro2.Core.
        /// </summary>
        public MacroExtEventHost(int maxPendingSessions, PhysicalPixelBounds? physicalBounds)
        {
            if (maxPendingSessions <= 0 ||
                maxPendingSessions > HostSessionAdmissionGate.MaximumPendingWaiters)
                throw new ArgumentOutOfRangeException(nameof(maxPendingSessions));
            _sessionGate = new HostSessionAdmissionGate(1, maxPendingSessions);
            _physicalBounds = physicalBounds;
            _keyboardInput = new MacroExtKeyboardInput(_gate,
                () => BeginInputOperation(), EndInputOperation, () => OnSendKeyboardKey);
        }

        /// <summary>
        /// Explicit multi-monitor physical bounds and coordinate-unit declaration.
        /// Logical input units are denied rather than silently scaled or misrouted.
        /// </summary>
        public MacroExtEventHost(PhysicalMonitorLayout physicalLayout, int maxPendingSessions = 256)
            : this(maxPendingSessions, (PhysicalPixelBounds?)null)
        {
            _physicalLayout = physicalLayout ?? throw new ArgumentNullException(nameof(physicalLayout));
        }

        /// <summary>
        /// Opt-in hardened adapter for OS-sourced cursor positions. Coordinates supplied
        /// as raw integers (including language actions) are not provably physical and
        /// are rejected before invoking any mouse/pixel callback. Use snapshot-bound
        /// WindowsPhysicalCursorSample operations directly on this host instead.
        /// </summary>
        public static MacroExtEventHost CreateStrictCursorHost(
            WindowsPhysicalDesktopSnapshot snapshot, int maxPendingSessions = 256) =>
            new MacroExtEventHost(snapshot, maxPendingSessions, true);

        private MacroExtEventHost(WindowsPhysicalDesktopSnapshot snapshot,
            int maxPendingSessions, bool trustedCursorOnly)
            : this(snapshot, maxPendingSessions, trustedCursorOnly, new Win32PhysicalCursorSource()) { }

        private MacroExtEventHost(WindowsPhysicalDesktopSnapshot snapshot,
            int maxPendingSessions, bool trustedCursorOnly, IWindowsPhysicalCursorSource source)
            : this(snapshot?.Layout ?? throw new ArgumentNullException(nameof(snapshot)), maxPendingSessions)
        {
            _trustedCursorOnly = trustedCursorOnly;
            _strictCursorSnapshot = snapshot;
            _strictCursorSource = source ?? throw new ArgumentNullException(nameof(source));
        }

        // Only test code within this assembly's explicit friend tests can inject
        // a native source. Public callers always use GetPhysicalCursorPos.
        internal static MacroExtEventHost CreateStrictCursorHost(
            WindowsPhysicalDesktopSnapshot snapshot, IWindowsPhysicalCursorSource source) =>
            new MacroExtEventHost(snapshot, 256, true, source);

        /// <summary>Read-only host admission counters; not permission to unload a provider.</summary>
        public HostSessionAdmissionSnapshot AdmissionSnapshot => _sessionGate.Snapshot();

        /// <summary>
        /// Conservatively report held-key and failed-input recovery state without
        /// granting admission or revealing an external device's actual OS state.
        /// Callers must still obtain a host lease and let BeginInputOperation
        /// revalidate conditions under the input lock before sending any input.
        /// </summary>
        public MacroExtInputRecoverySnapshot InputRecoverySnapshot
        {
            get
            {
                lock (_gate)
                {
                    var gate = _sessionGate.Snapshot();
                    return new MacroExtInputRecoverySnapshot(_mouseClicks.HasPendingClick,
                        _keyboardInput.RequiresRecovery, _keyboardInput.RequiresTypedTextRecovery,
                        _keyboardInput.HasHeldKeys,
                        _inputBusy, gate.IsInMaintenance, gate.IsShutdown || _shutdownFinalized);
                }
            }
        }

        // Do not invoke external callbacks while holding _gate. Keyboard, text,
        // mouse and cleanup share one non-reentrant input boundary so a callback
        // cannot overlap physical input with cleanup or a second input action.
        private void BeginInputOperation(bool shutdownRecovery = false)
        {
            lock (_gate)
            {
                if (_inputBusy)
                    throw new InvalidOperationException("Concurrent input operation or keyboard cleanup is not supported");
                // A partially injected click may have left the physical button down.
                // Reject *all* new input (keyboard, text, move, wheel, click), not
                // just a second click. Only the host-owned cleanup path may send
                // the compensating mouse-up before more input is admitted.
                if (!shutdownRecovery)
                {
                    if (_mouseClicks.HasPendingClick)
                        throw new InvalidOperationException("Mouse click recovery required");
                    if (_keyboardInput.RequiresRecovery)
                        throw new InvalidOperationException("Keyboard recovery required");
                    if (_keyboardInput.RequiresTypedTextRecovery)
                        throw new InvalidOperationException("Text input recovery required");
                }
                // Legacy direct callers do not own a session lease. Prevent
                // them from starting physical input after maintenance closes
                // admission, even when no runtime macro is currently active.
                var admission = _sessionGate.Snapshot();
                if (admission.IsInMaintenance || _shutdownFinalized ||
                    (admission.IsShutdown && !shutdownRecovery))
                    throw new InvalidOperationException("Host admission is closed for maintenance or shutdown");
                _inputBusy = true;
                _inputDrained = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        private void ValidateCurrentMouseDesktop()
        {
            if (_physicalLayout != null && !_physicalLayout.IsCurrentPhysicalDesktop)
                throw new InvalidOperationException("Native physical desktop provenance changed");
        }

        private void ValidatePhysicalPixel(int x, int y)
        {
            _physicalLayout?.ValidatePhysical(x, y);
            if (_physicalBounds.HasValue && !_physicalBounds.Value.Contains(x, y))
                throw new InvalidOperationException("Physical coordinates outside declared desktop bounds");
        }

        private void EndInputOperation()
        {
            lock (_gate)
            {
                _inputBusy = false;
                _inputDrained?.TrySetResult(true);
                _inputDrained = null;
            }
        }

        private bool InputRequiresRecovery =>
            _inputBusy || _keyboardInput.HasHeldKeys || _mouseClicks.HasPendingClick ||
            _keyboardInput.RequiresRecovery || _keyboardInput.RequiresTypedTextRecovery;

        /// <summary>Immediate admission remains fail-fast, including recovery quarantine.</summary>
        public IDisposable? TryAcquireSession()
        {
            lock (_gate)
                return InputRequiresRecovery ? null : _sessionGate.TryAcquire();
        }

        /// <summary>
        /// Cooperatively wait for the same exclusive physical host. The gate
        /// transfers its lease only after earlier cleanup and release. A pending
        /// physical-input recovery refuses admission rather than granting an
        /// unsafe lease; recovery is the responsibility of the owning host.
        /// </summary>
        public async Task<IDisposable?> AcquireSessionAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IDisposable? lease = await _sessionGate.AcquireAsync(cancellationToken)
                .ConfigureAwait(false);
            if (lease == null) return null;
            bool transferred = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (InputRequiresRecovery) return null;
                    transferred = true;
                    return lease;
                }
            }
            finally
            {
                if (!transferred) lease.Dispose();
            }
        }

        /// <summary>
        /// Pause host admission until every existing physical session has released
        /// its lease. Refuse an update while an unleased callback or uncertain
        /// keyboard/mouse input still needs cleanup. This does not suspend the
        /// provider registry; use MacroExtProviderUpdate for coordinated unload.
        /// </summary>
        public async Task<HostSessionGateMaintenance> BeginAdmissionMaintenanceAsync(
            CancellationToken cancellationToken = default)
        {
            var lease = await _sessionGate.BeginMaintenanceAsync(cancellationToken)
                .ConfigureAwait(false);
            try
            {
                // Admission is closed, so no new direct callbacks can begin.
                // Await callbacks that entered before the gate closed, including
                // asynchronous waits that have not yet finished.
                await WaitForCallbacksAsync(cancellationToken).ConfigureAwait(false);
                await WaitForInputAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (InputRequiresRecovery)
                        throw new InvalidOperationException(
                            "Physical input recovery required before host maintenance");
                }
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Permanently stop this physical host. Drain session leases, direct
        /// callbacks (including asynchronous waits), and active input operations.
        /// A cancelled wait does not reopen admission. If input remains
        /// potentially held, the caller must recover it before unloading its DLL.
        /// </summary>
        public async Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            await _sessionGate.ShutdownAsync(cancellationToken).ConfigureAwait(false);
            await WaitForCallbacksAsync(cancellationToken).ConfigureAwait(false);
            await WaitForInputAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (InputRequiresRecovery)
                    throw new InvalidOperationException(
                        "Physical input recovery required before host provider unload");
                _shutdownFinalized = true;
            }
        }

        private readonly MacroExtMouseClickJournal _mouseClicks = new MacroExtMouseClickJournal();

        /// <summary>
        /// Observational signal that keyboard or mouse input may still be held.
        /// Does not prove the physical state of an external device and is not an
        /// admission permit. Hosts must await cleanup and acquire a session lease.
        /// </summary>
        public bool HasPotentiallyHeldInput
        {
            get
            {
                lock (_gate) return _keyboardInput.HasHeldKeys ||
                    _keyboardInput.RequiresTypedTextRecovery || _mouseClicks.HasPendingClick;
            }
        }

        public event Action<string[], string>? OnSendKeyboardKey;
        public event Action<string, string>? OnSendMouseKey;
        public event Action<string>? OnTypeText;
        /// <summary>
        /// Optional trusted host verification after a partially executed text
        /// callback. Return true only after ensuring no physical keyboard key
        /// remains held. The host cannot undo text already entered.
        /// Without this callback, uncertain text input stays quarantined.
        /// </summary>
        public event Func<bool>? OnRecoverTypedInput;
        public event Action<int, int>? OnMouseMove;
        public event Action<int, bool>? OnMouseWheel;
        public event Func<string, bool>? OnCheckKeyboardKey;
        public event Func<string, bool>? OnCheckMouseKey;
        // Portable #RRGGBB rather than System.Drawing.Color (not a Core dependency).
        public event Func<int, int, string>? OnGetPixel;
        public event Action<string, string>? OnScreenRuleExecute;
        public event Func<string, string, string, string>? OnScreenRuleResult;
        public event Action<string>? OnTestOut;

        // Explicit extensions to MacroExt's original event surface.
        public event Func<string, string>? OnReadOcr;
        public event Func<string, bool>? OnRuleState;
        public event Func<string, bool>? OnWindowActive;
        public event Func<TimeSpan, CancellationToken, Task>? OnWaitAsync;

        /// <summary>Only complete groups are advertised; missing handlers never imply success.</summary>
        public IReadOnlyCollection<string> Capabilities
        {
            get
            {
                var available = new List<string>();
                // The runtime already enforces a lease before preflight; expose
                // the same conservative unavailability to direct consumers of
                // the public capability list. A *deliberately* held key is not
                // an error and must not hide capabilities during a legal chord.
                bool commandsAdmitted;
                bool queriesAdmitted;
                lock (_gate)
                {
                    var gate = _sessionGate.Snapshot();
                    queriesAdmitted = !gate.IsInMaintenance && !gate.IsShutdown &&
                        !_shutdownFinalized;
                    commandsAdmitted = queriesAdmitted && !_inputBusy &&
                        !_mouseClicks.HasPendingClick && !_keyboardInput.RequiresRecovery &&
                        !_keyboardInput.RequiresTypedTextRecovery;
                }
                if (commandsAdmitted && OnSendKeyboardKey != null && OnTypeText != null)
                    available.Add("keyboard");
                // Strict hosts reject all raw-coordinate script entrypoints; avoid
                // expensive native monitor enumeration just to say unavailable.
                bool physical = !_trustedCursorOnly && _physicalLayout?.IsCurrentPhysicalDesktop != false;
                // Scripts only pass numeric coordinates, not provenance-bearing
                // samples. Do not advertise these capabilities on a strict host:
                // Core preflight must deny the whole script before even log actions.
                if (commandsAdmitted && physical && !_trustedCursorOnly && OnMouseMove != null &&
                    OnSendMouseKey != null && OnMouseWheel != null)
                    available.Add("mouse");
                if (queriesAdmitted && physical && !_trustedCursorOnly &&
                    MacroExtSingleHandler.IsAvailable(OnGetPixel))
                    available.Add("screen");
                // Separate opt-in, OS-origin command pack. A script cannot
                // forge the required coordinate provenance using raw integers.
                if (_trustedCursorOnly && _physicalLayout?.IsCurrentPhysicalDesktop == true)
                {
                    if (commandsAdmitted && OnMouseMove != null) available.Add("physicalcursor.move");
                    if (commandsAdmitted && OnMouseMove != null && OnSendMouseKey != null)
                        available.Add("physicalcursor.click");
                    if (commandsAdmitted && OnMouseWheel != null) available.Add("physicalcursor.scroll");
                    if (queriesAdmitted && MacroExtSingleHandler.IsAvailable(OnGetPixel))
                        available.Add("physicalcursor.pixel");
                }
                if (commandsAdmitted && MacroExtSingleHandler.IsAvailable(OnWindowActive))
                    available.Add("windows");
                if (commandsAdmitted && MacroExtSingleHandler.IsAvailable(OnReadOcr))
                    available.Add("ocr");
                if (commandsAdmitted && MacroExtSingleHandler.IsAvailable(OnRuleState) &&
                    OnScreenRuleExecute != null &&
                    MacroExtSingleHandler.IsAvailable(OnScreenRuleResult))
                    available.Add("screenrule");
                return available.AsReadOnly();
            }
        }

        public async Task WaitAsync(TimeSpan duration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
            using var callback = EnterCallback();
            var handler = OnWaitAsync;
            if (handler == null)
                await Task.Delay(duration, token).ConfigureAwait(false);
            else
            {
                var wait = MacroExtSingleHandler.Require(handler, "OnWaitAsync")(duration, token);
                await (wait ?? throw Missing("OnWaitAsync task")).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
        }

        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            var handler = OnTestOut ?? throw Missing("OnTestOut");
            handler(message);
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task KeyAsync(string name, CancellationToken token) =>
            _keyboardInput.PressAsync(name, token);

        public Task KeyDownAsync(string key, CancellationToken token) =>
            _keyboardInput.DownAsync(key, token);

        public Task KeyUpAsync(string key, CancellationToken token) =>
            _keyboardInput.UpAsync(key, token);

        public Task TypeAsync(string text, CancellationToken token) =>
            _keyboardInput.TypeAsync(text, token, () => OnTypeText);

        /// <summary>
        /// Execute a trusted, OS-sourced cursor observation ONLY through the
        /// original physical desktop snapshot. Another host's snapshot is refused,
        /// even when its numeric coordinates happen to be identical.
        /// </summary>
        public Task MouseClickAsync(WindowsPhysicalCursorSample sample, CancellationToken token)
        {
            ValidateCursorSample(sample, token);
            return MouseClickCoreAsync(sample.X, sample.Y, token, true);
        }

        public Task MoveAsync(WindowsPhysicalCursorSample sample, CancellationToken token)
        {
            ValidateCursorSample(sample, token);
            return MoveCoreAsync(sample.X, sample.Y, token, true);
        }

        public Task<string> PixelAsync(WindowsPhysicalCursorSample sample, CancellationToken token)
        {
            ValidateCursorSample(sample, token);
            return PixelCoreAsync(sample.X, sample.Y, token, true);
        }

        private void ValidateCursorSample(WindowsPhysicalCursorSample sample, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (sample == null) throw new ArgumentNullException(nameof(sample));
            if (_physicalLayout == null || !ReferenceEquals(_physicalLayout, sample.Layout))
                throw new InvalidOperationException("Physical cursor sample belongs to another desktop snapshot");
            ValidatePhysicalPixel(sample.X, sample.Y);
        }

        /// <summary>Scroll only after validating an OS cursor sample in strict mode.</summary>
        public Task ScrollAsync(WindowsPhysicalCursorSample sample, int delta, CancellationToken token)
        {
            ValidateCursorSample(sample, token);
            return ScrollCoreAsync(delta, token, true);
        }

        private WindowsPhysicalCursorSample SampleForScript(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!_trustedCursorOnly || _strictCursorSnapshot == null || _strictCursorSource == null)
                throw new InvalidOperationException("Physical cursor script requires strict OS-origin host");
            return WindowsPhysicalCursor.Capture(_strictCursorSnapshot, _strictCursorSource, token);
        }

        private WindowsPhysicalCursorSample SampleForInput(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Avoid even a native cursor query once a previous click requires
            // emergency release. BeginInputOperation rechecks under the input
            // lock to protect against state changes after this observation.
            lock (_gate)
            {
                if (_mouseClicks.HasPendingClick)
                    throw new InvalidOperationException("Mouse click recovery required");
                if (_keyboardInput.RequiresRecovery)
                    throw new InvalidOperationException("Keyboard recovery required");
                if (_keyboardInput.RequiresTypedTextRecovery)
                    throw new InvalidOperationException("Text input recovery required");
            }
            return SampleForScript(token);
        }

        public Task MoveAtCursorAsync(CancellationToken token) => MoveAsync(SampleForInput(token), token);
        public Task ClickAtCursorAsync(CancellationToken token) => MouseClickAsync(SampleForInput(token), token);
        public Task ScrollAtCursorAsync(int delta, CancellationToken token) =>
            ScrollAsync(SampleForInput(token), delta, token);
        public Task<string> PixelAtCursorAsync(CancellationToken token) => PixelAsync(SampleForScript(token), token);

        private void DenyUntrustedCoordinates(bool verifiedSample)
        {
            if (_trustedCursorOnly && !verifiedSample)
                throw new InvalidOperationException(
                    "Strict physical host requires an OS-provenance cursor sample");
        }

        public Task MouseClickAsync(int x, int y, CancellationToken token) =>
            MouseClickCoreAsync(x, y, token, false);

        private Task MouseClickCoreAsync(int x, int y, CancellationToken token, bool verifiedSample)
        {
            token.ThrowIfCancellationRequested();
            DenyUntrustedCoordinates(verifiedSample);
            ValidatePhysicalPixel(x, y);
            // Validate both handlers before the first external effect.
            var move = OnMouseMove ?? throw Missing("OnMouseMove");
            var click = OnSendMouseKey ?? throw Missing("OnSendMouseKey");
            BeginInputOperation();
            try
            {
                // A previous callback may have left the physical left button
                // pressed. Never let a new click erase that recovery journal.
                lock (_gate)
                    if (_mouseClicks.HasPendingClick)
                        throw new InvalidOperationException("Mouse click recovery required");
                token.ThrowIfCancellationRequested();
                ValidatePhysicalPixel(x, y);
                move(x, y);
                token.ThrowIfCancellationRequested();
                // A callback can change the monitor layout or thread DPI context;
                // never press the mouse button against an invalidated coordinate.
                ValidatePhysicalPixel(x, y);
                // The legacy click callback may press the button before failing.
                // Record that uncertain ownership before entering untrusted code.
                lock (_gate) _mouseClicks.MarkPending();
                click("left", "click");
                if (!token.IsCancellationRequested)
                    lock (_gate) _mouseClicks.Complete();
                token.ThrowIfCancellationRequested();
                // A callback may change DPI/topology while injecting a click.
                // We cannot undo that effect, but must never report it as safe.
                ValidatePhysicalPixel(x, y);
                return Task.CompletedTask;
            }
            finally { EndInputOperation(); }
        }

        public Task MoveAsync(int x, int y, CancellationToken token) =>
            MoveCoreAsync(x, y, token, false);

        private Task MoveCoreAsync(int x, int y, CancellationToken token, bool verifiedSample)
        {
            token.ThrowIfCancellationRequested();
            DenyUntrustedCoordinates(verifiedSample);
            ValidatePhysicalPixel(x, y);
            var handler = OnMouseMove ?? throw Missing("OnMouseMove");
            BeginInputOperation();
            try
            {
                token.ThrowIfCancellationRequested();
                ValidatePhysicalPixel(x, y);
                handler(x, y);
                token.ThrowIfCancellationRequested();
                // Do not silently succeed after callback-induced DPI drift.
                ValidatePhysicalPixel(x, y);
                return Task.CompletedTask;
            }
            finally { EndInputOperation(); }
        }

        public Task ScrollAsync(int delta, CancellationToken token) =>
            ScrollCoreAsync(delta, token, false);

        private Task ScrollCoreAsync(int delta, CancellationToken token, bool verifiedSample)
        {
            token.ThrowIfCancellationRequested();
            DenyUntrustedCoordinates(verifiedSample);
            ValidateCurrentMouseDesktop();
            var handler = OnMouseWheel ?? throw Missing("OnMouseWheel");
            BeginInputOperation();
            try
            {
                token.ThrowIfCancellationRequested();
                ValidateCurrentMouseDesktop();
                handler(delta, false);
                token.ThrowIfCancellationRequested();
                ValidateCurrentMouseDesktop();
                return Task.CompletedTask;
            }
            finally { EndInputOperation(); }
        }

        public Task<bool> RuleStateAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            bool result = MacroExtSingleHandler.Require(OnRuleState, "OnRuleState")(name);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }

        public Task<string> ReadOcrAsync(string area, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            string value = MacroExtSingleHandler.Require(OnReadOcr, "OnReadOcr")(area);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(value ?? throw Missing("OnReadOcr result"));
        }

        /// <summary>Legacy keyboard state query for host integrations outside the language.</summary>
        public bool CheckKeyboardKey(string key, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            bool pressed = MacroExtSingleHandler.Require(OnCheckKeyboardKey, "OnCheckKeyboardKey")(key);
            token.ThrowIfCancellationRequested();
            return pressed;
        }

        /// <summary>Legacy mouse button state query for host integrations outside the language.</summary>
        public bool CheckMouseKey(string key, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            bool pressed = MacroExtSingleHandler.Require(OnCheckMouseKey, "OnCheckMouseKey")(key);
            token.ThrowIfCancellationRequested();
            return pressed;
        }

        public Task<string> PixelAsync(int x, int y, CancellationToken token) =>
            PixelCoreAsync(x, y, token, false);

        private Task<string> PixelCoreAsync(int x, int y, CancellationToken token, bool verifiedSample)
        {
            token.ThrowIfCancellationRequested();
            DenyUntrustedCoordinates(verifiedSample);
            ValidatePhysicalPixel(x, y);
            using var callback = EnterCallback();
            ValidatePhysicalPixel(x, y);
            string color = MacroExtSingleHandler.Require(OnGetPixel, "OnGetPixel")(x, y);
            if (!MacroExtCallbackBoundary.IsColor(color)) throw new InvalidOperationException("Pixel handler returned invalid #RRGGBB");
            token.ThrowIfCancellationRequested();
            // Never publish a pixel measurement from an invalidated DPI map.
            ValidatePhysicalPixel(x, y);
            return Task.FromResult(color);
        }

        public Task<bool> WindowActiveAsync(string title, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            bool active = MacroExtSingleHandler.Require(OnWindowActive, "OnWindowActive")(title);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(active);
        }

        public Task ExecuteRuleAsync(string rule, string command, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            (OnScreenRuleExecute ?? throw Missing("OnScreenRuleExecute"))(rule, command);
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<string> RuleResultAsync(string rule, string box, string command, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var callback = EnterCallback();
            string result = MacroExtSingleHandler.Require(OnScreenRuleResult, "OnScreenRuleResult")(rule, box, command);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(result ?? throw Missing("OnScreenRuleResult result"));
        }

        public Task CleanupAsync(CancellationToken token)
        {
            // Never use a cancelled execution token for releasing held keys.
            // Exclude simultaneous cleanup/keydown/keyup/press callbacks. If
            // cleanup cannot start, the held journal remains intact for retry.
            BeginInputOperation(shutdownRecovery: true);
            try
            {
                string[] keys;
                bool mousePending;
                bool textPending;
                lock (_gate)
                {
                    keys = _keyboardInput.ReverseSnapshot();
                    mousePending = _mouseClicks.HasPendingClick;
                    textPending = _keyboardInput.RequiresTypedTextRecovery;
                }
                Exception? firstFailure = null;
                // A partially injected click may leave the left mouse button
                // down. Retry its release even if the execution was cancelled.
                if (mousePending)
                {
                    try
                    {
                        var mouse = OnSendMouseKey ?? throw Missing("OnSendMouseKey cleanup");
                        mouse("left", "up");
                        lock (_gate) _mouseClicks.Complete();
                    }
                    catch (Exception ex) { firstFailure = ex; }
                }
                if (keys.Length != 0)
                {
                    var keyboard = OnSendKeyboardKey;
                    if (keyboard == null)
                        firstFailure = firstFailure ?? Missing("OnSendKeyboardKey cleanup");
                    else
                        foreach (var key in keys)
                        {
                            try
                            {
                                MacroExtCallbackBoundary.DispatchKeyboard(keyboard, new[] { key }, "up");
                                lock (_gate) _keyboardInput.AcknowledgeReleased(key);
                            }
                            catch (Exception ex) { if (firstFailure == null) firstFailure = ex; }
                        }
                }
                // Unlike tracked keys, arbitrary text input has no reconstructible
                // release sequence. The owning application must verify native
                // key state explicitly. A missing, false or throwing callback
                // retains the quarantine for a later recovery attempt.
                if (textPending)
                {
                    try
                    {
                        var recover = MacroExtSingleHandler.Require(
                            OnRecoverTypedInput, "OnRecoverTypedInput");
                        if (!recover())
                            throw new InvalidOperationException("Text input recovery was not confirmed");
                        lock (_gate) _keyboardInput.ConfirmTextInputRecovered();
                    }
                    catch (Exception ex) { if (firstFailure == null) firstFailure = ex; }
                }
                lock (_gate) _keyboardInput.ClearRecoveryIfReleased();
                if (firstFailure != null)
                    throw new InvalidOperationException("Physical input cleanup failed", firstFailure);
                return Task.CompletedTask;
            }
            finally { EndInputOperation(); }
        }

        private static InvalidOperationException Missing(string name)
            => new InvalidOperationException("Missing host event handler: " + name);
    }
}
