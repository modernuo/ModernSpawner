using System.Collections.Generic;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>A piece of an XmlSpawner spawn string that was not translated, and why.</summary>
public readonly record struct XmlUntranslated(string Original, string Reason);

/// <summary>One XmlSpawner spawn string as a ModernSpawner entry (see <see cref="XmlSpawnTranslator" />).</summary>
public sealed class XmlEntryTranslation
{
    /// <summary>The entry's type name; <c>""</c> for an action entry; null when no entry is added.</summary>
    public string TypeName { get; init; }

    /// <summary>
    /// Constructor arguments, space-separated and quoted as <c>CommandSystem.Split</c> reads them; null for none.
    /// </summary>
    public string Parameters { get; init; }

    /// <summary>Literal <c>Name Value</c> pairs that passed the import-time property gate; null for none.</summary>
    public string Properties { get; init; }

    /// <summary>The entry's spawn script; null for none. Always compiles as an entry spawn script.</summary>
    public string SpawnScript { get; init; }

    /// <summary>The entry's condition script; null for none. Always compiles as an entry condition.</summary>
    public string ConditionScript { get; init; }

    /// <summary>The pieces left out. Any piece here means the spawner is imported stopped.</summary>
    public List<XmlUntranslated> Untranslated { get; } = [];

    /// <summary>Pieces translated with a changed behaviour, as <c>{original} ({what changed})</c>.</summary>
    public List<string> Approximations { get; } = [];
}
