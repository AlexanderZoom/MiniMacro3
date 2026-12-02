using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Automation
{
    /// <summary>Optional keyboard/mouse state queries supplied by the owning host.</summary>
    public interface IInputStateActions
    {
        Task<bool> KeyStateAsync(string key, CancellationToken token);
        Task<bool> MouseStateAsync(string button, CancellationToken token);
    }

    /// <summary>Optional mouse extensions that are not part of the legacy absolute-input contract.</summary>
    public interface IMouseExtensionActions
    {
        Task MoveRelativeAsync(int dx, int dy, CancellationToken token);
        Task DoubleClickAsync(string button, CancellationToken token);
    }

    /// <summary>Optional non-left absolute mouse click support.</summary>
    public interface IMouseButtonClickActions
    {
        Task ClickAtAsync(int x, int y, string button, CancellationToken token);
    }

    /// <summary>Optional read-only clipboard contract. Core never accesses the OS clipboard.</summary>
    public interface IClipboardQueryActions
    {
        Task<string> ReadClipboardAsync(CancellationToken token);
    }

    /// <summary>Optional physical-screen metrics selected by the owning host.</summary>
    public interface IScreenMetricsActions
    {
        Task<int> ScreenWidthAsync(CancellationToken token);
        Task<int> ScreenHeightAsync(CancellationToken token);
    }

    /// <summary>Optional window query/control surface selected by the owning host.</summary>
    public interface IWindowExtensionActions
    {
        Task<bool> WindowExistsAsync(string title, CancellationToken token);
        Task WindowActivateAsync(string title, CancellationToken token);
        Task<string> WindowTitleAsync(CancellationToken token);
    }

    /// <summary>
    /// Opt-in second Automation command pack. It deliberately does not change
    /// AutomationProvider.RegisterAll so existing catalogs keep their exact names.
    /// Runtime callbacks bind to the actual execution host and remain capability-gated.
    /// </summary>
    public static class AutomationExtensionProvider
    {
        private const string ProviderId = "org.minimacro2.automation.extensions";

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors()
        {
            var exports = new List<CommandDescriptor>();
            AddInputState(exports);
            AddMouseExtensions(exports);
            AddClickAt(exports);
            AddClipboard(exports);
            AddScreenMetrics(exports);
            AddWindowExtensions(exports);
            AutomationEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors(IAutomationActions service)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            var exports = new List<CommandDescriptor>();
            if (service is IInputStateActions) AddInputState(exports);
            if (service is IMouseExtensionActions) AddMouseExtensions(exports);
            AddClickAt(exports);
            if (service is IClipboardQueryActions) AddClipboard(exports);
            if (service is IScreenMetricsActions) AddScreenMetrics(exports);
            if (service is IWindowExtensionActions) AddWindowExtensions(exports);
            AutomationEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static void RegisterAll(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors());
        }

        public static void Register(CommandRegistry registry, IAutomationActions service)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors(service));
        }

        private static void AddInputState(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "keystate", "keystate",
                CommandKind.Function, 1, 1, "keyboard.state",
                async (host, args, token) => MacroValue.From(await ((IInputStateActions)host)
                    .KeyStateAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Read host keyboard state for a named key",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IInputStateActions)));
            exports.Add(new CommandDescriptor(ProviderId, "1", "mousestate", "mousestate",
                CommandKind.Function, 1, 1, "mouse.state",
                async (host, args, token) => MacroValue.From(await ((IInputStateActions)host)
                    .MouseStateAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Read host mouse-button state",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IInputStateActions)));
        }

        private static void AddMouseExtensions(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "moverel", "moverel",
                CommandKind.Action, 2, 2, "mouse.relative", async (host, args, token) =>
                {
                    await ((IMouseExtensionActions)host).MoveRelativeAsync(
                        args[0].AsInt32Exact(), args[1].AsInt32Exact(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Move cursor by host-defined relative physical-pixel deltas",
                new[] { MacroValueKind.Number, MacroValueKind.Number },
                requiredHostInterface: typeof(IMouseExtensionActions)));
            exports.Add(new CommandDescriptor(ProviderId, "1", "doubleclick", "doubleclick",
                CommandKind.Action, 0, 1, "mouse.doubleclick", async (host, args, token) =>
                {
                    string button = args.Count == 0 ? "left" : args[0].AsString();
                    await ((IMouseExtensionActions)host).DoubleClickAsync(button, token)
                        .ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Double-click a mouse button; defaults to left",
                new[] { MacroValueKind.String }, requiresCleanup: true,
                requiredHostInterface: typeof(IMouseExtensionActions)));
        }

        private static void AddClickAt(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "clickat", "clickat",
                CommandKind.Action, 2, 3, "mouse", async (host, args, token) =>
                {
                    int x = args[0].AsInt32Exact();
                    int y = args[1].AsInt32Exact();
                    string button = args.Count == 2 ? "left" : args[2].AsString();
                    if (args.Count == 2 || string.Equals(button, "left", StringComparison.Ordinal))
                    {
                        await ((IAutomationActions)host).MouseClickAsync(x, y, token)
                            .ConfigureAwait(false);
                    }
                    else if (host is IMouseButtonClickActions buttons)
                    {
                        await buttons.ClickAtAsync(x, y, button, token).ConfigureAwait(false);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "Runtime host does not support the requested mouse button");
                    }
                    return MacroValue.Unit;
                }, "Click at host-validated screen coordinates; optional button defaults to left",
                new[] {
                    MacroValueKind.Number, MacroValueKind.Number, MacroValueKind.String
                }, requiresCleanup: true, requiredHostInterface: typeof(IAutomationActions)));
        }

        private static void AddClipboard(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "clipboard", "clipboard",
                CommandKind.Function, 0, 0, "clipboard.read", async (host, args, token) =>
                {
                    string value = await ((IClipboardQueryActions)host)
                        .ReadClipboardAsync(token).ConfigureAwait(false);
                    if (value == null) throw new InvalidOperationException("Clipboard result was missing");
                    return MacroValue.From(value);
                }, "Read clipboard text according to host policy", resultKind: MacroValueKind.String,
                hasEffects: false, requiredHostInterface: typeof(IClipboardQueryActions)));
        }

        private static void AddScreenMetrics(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "screenwidth", "screenwidth",
                CommandKind.Function, 0, 0, "screen.width", async (host, args, token) =>
                {
                    int value = await ((IScreenMetricsActions)host)
                        .ScreenWidthAsync(token).ConfigureAwait(false);
                    if (value <= 0) throw new InvalidOperationException("Invalid screen width");
                    return MacroValue.From((double)value);
                }, "Read host-selected physical screen width", resultKind: MacroValueKind.Number,
                hasEffects: false, requiredHostInterface: typeof(IScreenMetricsActions)));
            exports.Add(new CommandDescriptor(ProviderId, "1", "screenheight", "screenheight",
                CommandKind.Function, 0, 0, "screen.height", async (host, args, token) =>
                {
                    int value = await ((IScreenMetricsActions)host)
                        .ScreenHeightAsync(token).ConfigureAwait(false);
                    if (value <= 0) throw new InvalidOperationException("Invalid screen height");
                    return MacroValue.From((double)value);
                }, "Read host-selected physical screen height", resultKind: MacroValueKind.Number,
                hasEffects: false, requiredHostInterface: typeof(IScreenMetricsActions)));
        }

        private static void AddWindowExtensions(List<CommandDescriptor> exports)
        {
            exports.Add(new CommandDescriptor(ProviderId, "1", "window_exists", "window_exists",
                CommandKind.Function, 1, 1, "windows.exists",
                async (host, args, token) => MacroValue.From(await ((IWindowExtensionActions)host)
                    .WindowExistsAsync(args[0].AsString(), token).ConfigureAwait(false)),
                "Check whether a host-matched window exists",
                new[] { MacroValueKind.String }, MacroValueKind.Bool, false,
                requiredHostInterface: typeof(IWindowExtensionActions)));
            exports.Add(new CommandDescriptor(ProviderId, "1", "window_activate", "window_activate",
                CommandKind.Action, 1, 1, "windows.activate", async (host, args, token) =>
                {
                    await ((IWindowExtensionActions)host)
                        .WindowActivateAsync(args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, "Activate a host-matched window", new[] { MacroValueKind.String },
                requiredHostInterface: typeof(IWindowExtensionActions)));
            exports.Add(new CommandDescriptor(ProviderId, "1", "window_title", "window_title",
                CommandKind.Function, 0, 0, "windows.title", async (host, args, token) =>
                {
                    string value = await ((IWindowExtensionActions)host)
                        .WindowTitleAsync(token).ConfigureAwait(false);
                    if (value == null) throw new InvalidOperationException("Window title was missing");
                    return MacroValue.From(value);
                }, "Read active-window title according to host policy",
                resultKind: MacroValueKind.String, hasEffects: false,
                requiredHostInterface: typeof(IWindowExtensionActions)));
        }
    }
}
