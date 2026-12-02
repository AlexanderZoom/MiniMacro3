using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;

sealed class RecordingHost : IExecutionHost, IExecutionCleanup, IAutomationActions,
    IExtendedInputActions, IScreenQueryActions, IRuleCommandActions, IMonotonicClock, IWallClock,
    IInputStateActions, IMouseExtensionActions, IMouseButtonClickActions,
    IClipboardQueryActions, IScreenMetricsActions, IWindowExtensionActions
{
    public List<string> Trace { get; } = new();
    public HashSet<string> CapabilitySet { get; } = new(StringComparer.Ordinal)
        { "keyboard", "mouse", "screenrule", "ocr", "screen", "windows" };
    public IReadOnlyCollection<string> Capabilities => CapabilitySet;
    public TimeSpan Elapsed { get; private set; }
    public TimeSpan MonotonicTime => Elapsed;
    public DateTimeOffset CurrentTime { get; set; } =
        new DateTimeOffset(2026, 11, 27, 8, 15, 30, 123, TimeSpan.FromHours(3));
    public void AdvanceTime(TimeSpan duration) => Elapsed += duration;
    public HashSet<string> HeldKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> PressedMouseButtons { get; } = new(StringComparer.Ordinal);
    public string ClipboardText { get; set; } = "clipboard-text";
    public int ScreenWidth { get; set; } = 1920;
    public int ScreenHeight { get; set; } = 1080;
    public string ActiveWindowTitle { get; set; } = "Editor";
    public int WaitCount { get; private set; }
    public bool CancelDuringWait { get; set; }
    public CancellationTokenSource? CancelSource { get; set; }
    public Task WaitAsync(TimeSpan time, CancellationToken token)
    {
        if (CancelDuringWait) CancelSource?.Cancel();
        token.ThrowIfCancellationRequested();
        Elapsed += time;
        WaitCount++;
        return Task.CompletedTask;
    }
    public Task LogAsync(string text, CancellationToken token) { token.ThrowIfCancellationRequested(); Trace.Add("LOG:" + text); return Task.CompletedTask; }
    public Task KeyAsync(string key, CancellationToken token) { token.ThrowIfCancellationRequested(); Trace.Add("KEY:" + key); return Task.CompletedTask; }
    public Task MouseClickAsync(int x, int y, CancellationToken token) { token.ThrowIfCancellationRequested(); Trace.Add($"CLICK:{x},{y}"); return Task.CompletedTask; }
    public Task<bool> RuleStateAsync(string name, CancellationToken token) => Task.FromResult(false);
    public Task<string> ReadOcrAsync(string name, CancellationToken token) => Task.FromResult("");
    public Task KeyDownAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        HeldKeys.Add(key);
        Trace.Add("KEYDOWN:" + key);
        return Task.CompletedTask;
    }
    public Task KeyUpAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        HeldKeys.Remove(key);
        Trace.Add("KEYUP:" + key);
        return Task.CompletedTask;
    }
    public Task TypeAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add("TYPE:" + text);
        return Task.CompletedTask;
    }
    public Task MoveAsync(int x, int y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"MOVE:{x},{y}");
        return Task.CompletedTask;
    }
    public Task<bool> KeyStateAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(HeldKeys.Contains(key));
    }
    public Task<bool> MouseStateAsync(string button, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(PressedMouseButtons.Contains(button));
    }
    public Task MoveRelativeAsync(int dx, int dy, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"MOVEREL:{dx},{dy}");
        return Task.CompletedTask;
    }
    public Task DoubleClickAsync(string button, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add("DOUBLECLICK:" + button);
        return Task.CompletedTask;
    }
    public Task ClickAtAsync(int x, int y, string button, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"CLICKBTN:{button}:{x},{y}");
        return Task.CompletedTask;
    }
    public Task<string> ReadClipboardAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(ClipboardText);
    }
    public Task<int> ScreenWidthAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(ScreenWidth);
    }
    public Task<int> ScreenHeightAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(ScreenHeight);
    }
    public Task<bool> WindowExistsAsync(string title, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(title == "Editor");
    }
    public Task WindowActivateAsync(string title, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ActiveWindowTitle = title;
        Trace.Add("ACTIVATE:" + title);
        return Task.CompletedTask;
    }
    public Task<string> WindowTitleAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(ActiveWindowTitle);
    }
    public Task ScrollAsync(int delta, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add("SCROLL:" + delta);
        return Task.CompletedTask;
    }
    public Task<string> PixelAsync(int x, int y, CancellationToken token)
        => Task.FromResult("#112233");
    public Task<bool> WindowActiveAsync(string title, CancellationToken token)
        => Task.FromResult(title == "Editor");
    public Task ExecuteRuleAsync(string rule, string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add("SR:" + rule + ":" + command);
        return Task.CompletedTask;
    }
    public Task<string> RuleResultAsync(string rule, string box, string command, CancellationToken token)
        => Task.FromResult("ready");
    public Task CleanupAsync(CancellationToken token)
    {
        foreach (string key in HeldKeys.OrderBy(x => x, StringComparer.Ordinal))
            Trace.Add("KEYUP:" + key);
        HeldKeys.Clear();
        return Task.CompletedTask;
    }
}

sealed class HostWithoutCleanup : IExecutionHost
{
    public IReadOnlyCollection<string> Capabilities { get; } = new[] { "keyboard" };
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}

sealed class ThrowingCapabilityHost : IExecutionHost
{
    public IReadOnlyCollection<string> Capabilities => throw new InvalidOperationException("secret from host");
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}
sealed class CancellingCapabilityHost : IExecutionHost
{
    private readonly CancellationTokenSource _source;
    public CancellingCapabilityHost(CancellationTokenSource source) { _source = source; }
    public IReadOnlyCollection<string> Capabilities
    {
        get { _source.Cancel(); return Array.Empty<string>(); }
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}
