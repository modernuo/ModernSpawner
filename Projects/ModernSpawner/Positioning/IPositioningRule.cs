namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>
/// A named positioning rule an entry can reference, as <c>name</c> or <c>name:parameters</c>. The rule checks its
/// parameter text once, in <see cref="TryParse" />, and returns a <see cref="ParsedPositioningRule" /> the entry
/// keeps, so a spawn never parses text.
/// </summary>
public interface IPositioningRule
{
    /// <summary>The name entries reference, matched ignoring case.</summary>
    string RuleName { get; }

    /// <summary>A one-line description for staff.</summary>
    string Description { get; }

    /// <summary>
    /// Checks <paramref name="parameters" /> and builds the rule to run. Returns false, with a message for staff in
    /// <paramref name="error" />, when they are not valid.
    /// </summary>
    /// <param name="parameters">The trimmed text after the first colon, or null when there was no colon.</param>
    bool TryParse(string parameters, out ParsedPositioningRule rule, out string error);
}

/// <summary>A positioning rule with its parameters already checked.</summary>
public abstract class ParsedPositioningRule
{
    /// <summary>A position for one spawn, or <see cref="Point3D.Zero" /> when the rule finds none.</summary>
    public abstract Point3D GetPosition(in PositioningContext context);
}

/// <summary>A rule without parameters: one shared instance is both the named rule and its parsed form.</summary>
public abstract class SimplePositioningRule : ParsedPositioningRule, IPositioningRule
{
    public abstract string RuleName { get; }

    public abstract string Description { get; }

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (!string.IsNullOrEmpty(parameters))
        {
            rule = null;
            error = $"The {RuleName} rule takes no parameters.";
            return false;
        }

        rule = this;
        error = null;
        return true;
    }
}
