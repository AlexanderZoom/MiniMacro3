using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

namespace MiniMacro2.Coordination
{
    /// <summary>
    /// Optional provider exposing bounded scoped queues and manual-reset signals.
    /// Registration of the same store is the explicit host authorization boundary
    /// for communication between otherwise independent macro executions.
    /// </summary>
    public static class CoordinationProvider
    {
        private const string ProviderId = "org.minimacro2.coordination";

        public static IReadOnlyList<CommandDescriptor> CreateDescriptors(
            CoordinationStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            string version = ScopeBoundVersion(store.ScopeId);
            var exports = new List<CommandDescriptor>
            {
                new CommandDescriptor(ProviderId, version, "message-send", "message_send",
                    CommandKind.Action, 2, 2, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            CoordinationSendResult result = store.Send(args[0].AsString(), args[1]);
                            if (result == CoordinationSendResult.ResourceLimit)
                                throw Budget("Coordination message capacity exceeded");
                            token.ThrowIfCancellationRequested();
                            return Task.FromResult(MacroValue.Unit);
                        }
                        catch (ProviderCommandException) { throw; }
                        catch (CoordinationLimitException)
                        {
                            throw Budget("Coordination queue or waiter capacity exceeded");
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Coordination name or message exceeds a resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException
                            || error is InvalidOperationException)
                        {
                            throw Data("Invalid coordination message arguments");
                        }
                    }, "Send one structured value to a scoped FIFO queue"),
                new CommandDescriptor(ProviderId, version, "message-receive",
                    "message_receive", CommandKind.Function, 1, 1, "",
                    (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            MacroValue result = ReceiveResult(store.Receive(args[0].AsString()));
                            token.ThrowIfCancellationRequested();
                            return Task.FromResult(result);
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Budget("Coordination queue name exceeds a resource limit");
                        }
                        catch (Exception error) when (error is ArgumentException
                            || error is InvalidOperationException)
                        {
                            throw Data("Invalid coordination queue name");
                        }
                    }, "Try to receive and remove one FIFO message without waiting",
                    new[] { MacroValueKind.String }, MacroValueKind.Dictionary, true),
                new CommandDescriptor(ProviderId, version, "message-wait",
                    "message_wait", CommandKind.Function, 2, 2, "",
                    async (args, token) =>
                    {
                        try
                        {
                            MacroValue? value = await store.WaitForMessageAsync(
                                args[0].AsString(), args[1].AsDuration(), token)
                                .ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            return ReceiveResult(value);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (CoordinationLimitException)
                        {
                            throw Budget("Coordination queue or waiter capacity exceeded");
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Data("Coordination wait timeout must be 0..10 minutes");
                        }
                        catch (Exception error) when (error is ArgumentException
                            || error is InvalidOperationException)
                        {
                            throw Data("Invalid coordination message wait arguments");
                        }
                    }, "Wait without polling for one FIFO message or timeout",
                    new[] { MacroValueKind.String, MacroValueKind.Duration },
                    MacroValueKind.Dictionary, true),
                new CommandDescriptor(ProviderId, version, "signal-set", "signal_set",
                    CommandKind.Action, 1, 1, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        InvokeSignal(() => store.SetSignal(args[0].AsString()));
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(MacroValue.Unit);
                    }, "Set a manual-reset scoped signal and wake all current waiters",
                    new[] { MacroValueKind.String }),
                new CommandDescriptor(ProviderId, version, "signal-reset", "signal_reset",
                    CommandKind.Action, 1, 1, "", (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        InvokeSignal(() => store.ResetSignal(args[0].AsString()));
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(MacroValue.Unit);
                    }, "Reset a manual-reset scoped signal",
                    new[] { MacroValueKind.String }),
                new CommandDescriptor(ProviderId, version, "signal-is-set",
                    "signal_is_set", CommandKind.Function, 1, 1, "",
                    (args, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        bool result = false;
                        InvokeSignal(() => result = store.IsSignalSet(args[0].AsString()));
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(MacroValue.From(result));
                    }, "Check whether a manual-reset scoped signal is set",
                    new[] { MacroValueKind.String }, MacroValueKind.Bool, false),
                new CommandDescriptor(ProviderId, version, "signal-wait", "signal_wait",
                    CommandKind.Function, 2, 2, "", async (args, token) =>
                    {
                        try
                        {
                            bool result = await store.WaitForSignalAsync(args[0].AsString(),
                                args[1].AsDuration(), token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            return MacroValue.From(result);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (CoordinationLimitException)
                        {
                            throw Budget("Coordination signal or waiter capacity exceeded");
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            throw Data("Coordination wait timeout must be 0..10 minutes");
                        }
                        catch (Exception error) when (error is ArgumentException
                            || error is InvalidOperationException)
                        {
                            throw Data("Invalid coordination signal wait arguments");
                        }
                    }, "Wait without polling until a manual-reset signal is set or timeout expires",
                    new[] { MacroValueKind.String, MacroValueKind.Duration },
                    MacroValueKind.Bool, false)
            };
            CoordinationEditorMetadata.Apply(exports);
            return Array.AsReadOnly(exports.ToArray());
        }

        public static void Register(CommandRegistry registry, CoordinationStore store)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            registry.RegisterProvider(CreateDescriptors(store));
        }

        private static MacroValue ReceiveResult(MacroValue? value)
        {
            var result = new Dictionary<string, MacroValue>(StringComparer.Ordinal)
            {
                ["received"] = MacroValue.From(value != null)
            };
            if (value != null) result["value"] = value;
            return MacroValue.FromDictionary(result);
        }

        private static void InvokeSignal(Action action)
        {
            try { action(); }
            catch (CoordinationLimitException)
            {
                throw Budget("Coordination signal capacity exceeded");
            }
            catch (ArgumentOutOfRangeException)
            {
                throw Budget("Coordination signal name exceeds a resource limit");
            }
            catch (Exception error) when (error is ArgumentException
                || error is InvalidOperationException)
            {
                throw Data("Invalid coordination signal name");
            }
        }

        private static ProviderCommandException Data(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-COORD-DATA", message);

        private static ProviderCommandException Budget(string message)
            => new ProviderCommandException("MM2-E-PROVIDER-COORD-BUDGET", message);

        private static string ScopeBoundVersion(string scopeId)
        {
            byte[] digest;
            using (var sha = SHA256.Create())
                digest = sha.ComputeHash(Encoding.UTF8.GetBytes(scopeId));
            var builder = new StringBuilder("1-");
            for (int i = 0; i < 12; i++)
                builder.Append(digest[i].ToString("x2"));
            return builder.ToString();
        }
    }
}
