using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Fixtures;

/// <summary>
/// Collection for every test class that compiles through <c>ScriptCompiler</c>. Its cache is a static,
/// unsynchronised dictionary (the game loop is single-threaded), so these classes must not run in parallel
/// with each other or with anything else.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ScriptCompilerCollection
{
    public const string Name = "Script Compiler";
}
