namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The rule ModernUO's <c>[props</c> and <c>[set</c> apply before every write (<c>Properties.IsHigherPrivileged</c>,
/// internal to UOContent), restated for scripts with <see cref="ModernSpawnerAccess.ScriptLevel" /> standing in for
/// the staff member's level (ruling R15). Property writes and every action that changes or removes an object
/// check it first.
/// </summary>
public static class ScriptAccessGuard
{
    /// <summary>The runtime error a script gets when <see cref="Outranks" /> is true.</summary>
    public const string OutranksMessage = "access denied: target outranks script level";

    /// <summary>
    /// True when <paramref name="target" /> is, or is an item held by, a mobile whose own or account access
    /// level is above the script level.
    /// </summary>
    public static bool Outranks(object target)
    {
        var mobile = target switch
        {
            Mobile m  => m,
            Item item => item.RootParent as Mobile,
            _         => null
        };

        if (mobile == null)
        {
            return false;
        }

        var level = ModernSpawnerAccess.ScriptLevel;
        var account = mobile.Account;
        return mobile.AccessLevel > level || account != null && account.AccessLevel > level;
    }
}
