using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Optional script contract for host-origin cursor commands. No raw screen
    /// coordinates cross the language boundary. Host samples physical position
    /// afresh for every action, under the calling macro's cancellation token.
    /// </summary>
    public interface IPhysicalCursorActions
    {
        Task MoveAtCursorAsync(CancellationToken token);
        Task ClickAtCursorAsync(CancellationToken token);
        Task ScrollAtCursorAsync(int delta, CancellationToken token);
        Task<string> PixelAtCursorAsync(CancellationToken token);
    }

    /// <summary>
    /// Separable, explicit command pack. Core is independent of Windows and of
    /// this host; descriptors never retain the service passed at registration.
    /// </summary>
    public static class PhysicalCursorCommands
    {
        private const string ProviderId = "org.minimacro2.automation.physicalcursor";

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors() =>
            Array.AsReadOnly(new[]
            {
                new CommandDescriptor(ProviderId, "1", "move", "cursormove",
                    CommandKind.Action, 0, 0, "physicalcursor.move",
                    async (host, args, token) =>
                    {
                        await ((IPhysicalCursorActions)host).MoveAtCursorAsync(token).ConfigureAwait(false);
                        return MacroValue.Unit;
                    }, "Move at newly sampled native cursor position", requiredHostInterface: typeof(IPhysicalCursorActions)),
                new CommandDescriptor(ProviderId, "1", "click", "cursorclick",
                    CommandKind.Action, 0, 0, "physicalcursor.click",
                    async (host, args, token) =>
                    {
                        await ((IPhysicalCursorActions)host).ClickAtCursorAsync(token).ConfigureAwait(false);
                        return MacroValue.Unit;
                    }, "Click at newly sampled native cursor position", requiresCleanup: true,
                    requiredHostInterface: typeof(IPhysicalCursorActions)),
                new CommandDescriptor(ProviderId, "1", "scroll", "cursorscroll",
                    CommandKind.Action, 1, 1, "physicalcursor.scroll",
                    async (host, args, token) =>
                    {
                        await ((IPhysicalCursorActions)host).ScrollAtCursorAsync(
                            args[0].AsInt32Exact(), token).ConfigureAwait(false);
                        return MacroValue.Unit;
                    }, "Scroll at newly sampled physical cursor", new[] { MacroValueKind.Number },
                    requiredHostInterface: typeof(IPhysicalCursorActions)),
                new CommandDescriptor(ProviderId, "1", "pixel", "cursorpixel",
                    CommandKind.Function, 0, 0, "physicalcursor.pixel",
                    async (host, args, token) => MacroValue.From(await
                        ((IPhysicalCursorActions)host).PixelAtCursorAsync(token).ConfigureAwait(false)),
                    "Read #RRGGBB from newly sampled physical cursor", resultKind: MacroValueKind.String,
                    hasEffects: false, requiredHostInterface: typeof(IPhysicalCursorActions))
            });

        public static void Register(CommandRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors());
        }
    }
}
