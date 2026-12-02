using System;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Return-valued .NET events must have exactly one owner. Multicast Func
    /// delegates invoke every subscriber but return only the last value/task;
    /// an earlier asynchronous task would be silently abandoned.
    /// </summary>
    internal static class MacroExtSingleHandler
    {
        internal static bool IsAvailable(Delegate? handler)
            => handler != null && handler.GetInvocationList().Length == 1;

        internal static T Require<T>(T? handler, string name) where T : Delegate
        {
            if (handler == null)
                throw new InvalidOperationException("Missing host event handler: " + name);
            if (!IsAvailable(handler))
                throw new InvalidOperationException("Ambiguous host event handler: " + name);
            return handler;
        }
    }
}
