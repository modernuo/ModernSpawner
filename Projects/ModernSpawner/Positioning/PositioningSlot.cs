using Server.Logging;

namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>
/// The parsed form of an entry's positioning rule, kept beside the string field it comes from. A spawn compares
/// two references instead of parsing text; a new string parses again. A rule that does not parse is logged once,
/// when the slot first sees its text, and the spawn falls back to base positioning.
/// </summary>
internal struct PositioningSlot
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(PositioningSlot));

    private string _source;
    private ParsedPositioningRule _rule;

    /// <summary>The parsed rule for <paramref name="ruleText" />, or null when it is blank or does not parse.</summary>
    /// <param name="ruleText">The entry's stored rule text.</param>
    /// <param name="spawner">The spawner the entry belongs to, named in the log line for an invalid rule.</param>
    public ParsedPositioningRule Get(string ruleText, ModernSpawner spawner)
    {
        if (ReferenceEquals(ruleText, _source))
        {
            return _rule;
        }

        _source = ruleText;
        _rule = null;

        if (string.IsNullOrWhiteSpace(ruleText))
        {
            return null;
        }

        if (PositioningRules.TryParse(ruleText, out var rule, out var error))
        {
            _rule = rule;
        }
        else
        {
            Logger.Warning(
                "Spawner {Serial}: positioning rule '{Rule}' ignored: {Error}",
                spawner?.Serial,
                ruleText,
                error
            );
        }

        return _rule;
    }
}
