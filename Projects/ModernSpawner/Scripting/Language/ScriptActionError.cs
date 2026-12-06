using System;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// A failure inside a script function, such as an action given a nil subject or a type it may not create. The
/// function does not know where it was called from, so it throws this with the reason only; the call expression
/// catches it and rethrows it as a <see cref="ScriptRuntimeError" /> at the call's line and column. It never
/// leaves a call.
/// </summary>
public sealed class ScriptActionError : Exception
{
    public ScriptActionError(string reason) : base(reason)
    {
    }
}
