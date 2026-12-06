using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// Parity of the script language with a reference Lua engine (MoonSharp, Lua 5.2 semantics) over pure
/// statements on locals and literals. Each case is wrapped as <c>local r; script</c>; ours then calls a
/// test-only <c>capture(r)</c>, the reference returns <c>r</c>. Both engines must give the same kind and value,
/// or both must fail. Integral numbers print without ".0" in both (5.2 behaviour); 5.3's "3.0" is not mirrored.
/// </summary>
[Collection(ScriptCompilerCollection.Name)]
public sealed class LuaParityTests : IDisposable
{
    private const string CaptureName = "luaParityCapture";

    private static ScriptValue _captured;
    private static bool _didCapture;

    public LuaParityTests()
    {
        ScriptFunctions.Register(
            new ScriptFunction(
                CaptureName, 1, 1, false, ScriptKindMask.All, ScriptValueKind.Nil,
                static (frame, args) =>
                {
                    _captured = args[0].Evaluate(frame);
                    _didCapture = true;
                    return ScriptValue.Nil;
                }
            )
        );
        ScriptCompiler.ClearCache();
        _didCapture = false;
        _captured = ScriptValue.Nil;
    }

    public void Dispose()
    {
        ScriptFunctions.UnregisterForTests(CaptureName);
        ScriptCompiler.ClearCache();
    }

    public static IEnumerable<object[]> Cases() =>
    [
        // Truthiness
        ["if 0 then r = 'truthy' else r = 'falsy' end"],
        ["if '' then r = 'truthy' else r = 'falsy' end"],
        ["if nil then r = 'truthy' else r = 'falsy' end"],
        ["if false then r = 'truthy' else r = 'falsy' end"],
        ["r = not 0"],
        ["r = not ''"],
        ["r = not nil"],
        ["r = not not 5"],

        // and / or return their operands
        ["r = 0 and 5"],
        ["r = nil and 5"],
        ["r = false or 'x'"],
        ["r = '' or 'x'"],
        ["r = nil or false"],
        ["r = 1 and 2 and 3"],
        ["r = nil or nil or 7"],
        ["r = false and nil"],
        ["r = 1 or 2 and 3"],
        ["r = (1 or 2) and 3"],
        ["r = nil and nil or 9"],

        // Concatenation
        ["r = 'a' .. 'b'"],
        ["r = 1 .. 2"],
        ["r = 'n' .. 12"],
        ["r = 1.5 .. ''"],
        ["r = 'x' .. 1 + 2"],
        ["r = 'a' .. 'b' .. 'c' .. 4"],
        ["r = -7 .. ''"],
        ["r = 'v' .. true"],
        ["r = 'v' .. nil"],

        // Equality
        ["r = 1 ~= 2"],
        ["r = 1 ~= 1"],
        ["r = 'a' ~= 'a'"],
        ["r = 'a' == 'A'"],
        ["r = 1 == '1'"],
        ["r = nil == false"],
        ["r = nil == nil"],
        ["r = 0 == -0"],
        ["r = 0.1 + 0.2 == 0.3"],

        // Comparison and precedence
        ["r = 1 < 2 == true"],
        ["r = 1 + 2 < 4"],
        ["r = 2 * 3 > 5 and 1 <= 1"],
        ["r = 'a' < 'b'"],
        ["r = 'abc' < 'abd'"],
        ["r = '' < 'a'"],
        ["r = 3 >= 3"],
        ["r = not 1 == 2"],
        ["r = not (1 == 2)"],
        ["r = 1 < 2 and 2 < 3"],

        // Arithmetic
        ["r = 2 + 3 * 4"],
        ["r = (2 + 3) * 4"],
        ["r = 7 / 2"],
        ["r = 10 - 3 - 2"],
        ["r = 2 * - 3"],
        ["r = - - 3"],
        ["r = 0xFF"],
        ["r = 0x10 + 1"],
        ["r = 0xff == 255"],
        ["r = 1 / 0"],
        ["r = -1 / 0"],
        ["r = 0 / 0"],

        // Coercion of numeric strings in arithmetic

        // if / elseif / else
        ["local x = 5; if x < 3 then r = 'lt3' elseif x < 10 then r = 'lt10' else r = 'big' end"],
        ["local x = 2; if x < 3 then r = 'lt3' elseif x < 10 then r = 'lt10' else r = 'big' end"],
        ["local x = 50; if x < 3 then r = 'lt3' elseif x < 10 then r = 'lt10' else r = 'big' end"],
        ["local x = 5; if x > 3 then if x > 4 then r = 'a' else r = 'b' end else r = 'c' end"],
        ["local x = 3; if x > 3 then r = 'a' end"],
        ["local x = 1; if x == 2 then r = 'two' elseif x == 1 then r = 'one' elseif x == 1 then r = 'again' end"],

        // local scoping and shadowing
        ["local x = 1; if true then local x = x + 10; r = x end"],
        ["local x = 1; if true then local x = x + 10 end; r = x"],
        ["local x; r = x"],
        ["local x = 1; x = x + 1; x = x * 5; r = x"],

        // Comments
        ["r = 1 -- trailing comment"],
        ["-- leading comment\nr = 2"],
        ["r = 1 --[[ block ]] + 2"],
        ["--[[ multi\nline ]] r = 3"],
        ["r = 'a--b'"],

        // Strings
        ["r = 'it''s'"],
        ["r = \"dq\""],
        ["r = 'esc\\ttab'"],
        ["r = 'a\\nb'"],
        ["r = '\\65'"],

        // Semicolons, shadowing, long comments, escapes, hex, short-circuit
        ["r = 1;"],
        ["local x = 1; if true then local x = 2; r = x end"],
        ["local x = 1; if true then local x = 2 end; r = x"],
        ["local x = 1; if true then local y = 2; if true then local x = 3; r = x + y end end"],
        ["r = 1 --[==[ ]] still comment ]==] + 2"],
        ["r = 1 --[ not a long comment\n+ 2"],
        ["r = 1 --[[ unterminated + 2"],
        ["r = '\\65\\066x'"],
        ["r = 'a\\\\nb'"],
        ["r = 'a\\\\tb'"],
        ["r = '\\\\' .. 'n'"],
        ["r = 'q\\\"q'"],
        ["r = '\\q'"],
        ["r = '\\256'"],
        ["r = 0xFFFFFFFF"],
        ["r = 0x7fffffff + 1"],
        ["r = 1 or nil < 1"],
        ["r = nil and nil < 1"],
        ["r = 1; r = r + 1;"],

        // Errors: both engines must fail
        ["r = nil < 1"],
        ["r = 1 < nil"],
        ["r = 1 < 'a'"],
        ["r = 'a' < 1"],
        ["r = true < false"],
        ["r = nil + 1"],
        ["r = 'a' + 1"],
        ["r = {} + 1"],
        ["r = -nil"],
        ["r = -'a'"],
        ["r = nil .. 'a'"],
        ["r = true .. 'a'"],
        ["r = 1 +"],
        ["r = (1"],
        ["if 1 then r = 2"],
        ["local = 1"],
        ["r = 1 2"],
        ["r = 'unterminated"],
        ["r = 0x"],
        ["r = 1 = 2"],
        ["local x; return x = 1"],
        ["return; r = 1"]
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesReferenceLua(string script)
    {
        var (luaFailed, luaValue) = RunLua(script);
        var (ourFailed, ourValue) = RunOurs(script);

        Assert.True(luaFailed == ourFailed, $"failure mismatch: lua failed={luaFailed}, ours failed={ourFailed}");

        if (luaFailed)
        {
            return;
        }

        AssertSame(luaValue, ourValue);
    }

    /// <summary>
    /// Valid Lua that the v1 subset leaves out (spec 5.1): ours must fail each, at compile time or run
    /// time, rather than run it with a different meaning. Numeric strings are not coerced in arithmetic.
    /// </summary>
    public static IEnumerable<object[]> UnsupportedCases() =>
    [
        ["local i = 0; while i < 3 do i = i + 1 end"],
        ["local i = 0; repeat i = i + 1 until i > 3"],
        ["for i = 1, 3 do end"],
        ["do local x = 1 end"],
        ["local q = 7 % 3"],
        ["local q = 2 ^ 3"],
        ["local q = #'abc'"],
        ["local a, b = 1, 2"],
        ["local a, b; a, b = 1, 2"],
        ["local x = 1; local x = x + 1"],
        [";;"],
        ["local q = 1; q = q + '10'"],
        ["local q = '10' + 5"],
        ["local q = {}"],
        ["local function f() end"]
    ];

    [Theory]
    [MemberData(nameof(UnsupportedCases))]
    public void RejectsLuaFeaturesOutsideTheSubset(string script)
    {
        var (luaFailed, _) = RunLua(script);
        Assert.False(luaFailed, "reference Lua should accept this script");

        var (ourFailed, _) = RunOurs(script);
        Assert.True(ourFailed, "the subset should reject this script, at compile time or run time");
    }

    private static (bool Failed, DynValue Value) RunLua(string script)
    {
        try
        {
            var lua = new MoonSharp.Interpreter.Script(CoreModules.Preset_SoftSandbox);
            return (false, lua.DoString($"local r; {script}\nreturn r"));
        }
        catch (InterpreterException)
        {
            return (true, null);
        }
    }

    private static (bool Failed, ScriptValue Value) RunOurs(string script)
    {
        var compiled = ScriptCompiler.Compile($"local r; {script}\n{CaptureName}(r)", ScriptKind.Activate);
        if (!compiled.IsValid)
        {
            return (true, ScriptValue.Nil);
        }

        _didCapture = false;
        _captured = ScriptValue.Nil;
        var result = ScriptRunner.Run(compiled, null, null, null, null);
        if (result == ScriptResult.Failed)
        {
            return (true, ScriptValue.Nil);
        }

        Assert.Equal(ScriptResult.Completed, result);
        Assert.True(_didCapture);
        return (false, _captured);
    }

    private static void AssertSame(DynValue lua, ScriptValue ours)
    {
        switch (lua.Type)
        {
            case DataType.Nil:
            case DataType.Void:
                {
                    Assert.Equal(ScriptValueKind.Nil, ours.Kind);
                    break;
                }
            case DataType.Boolean:
                {
                    Assert.Equal(ScriptValueKind.Boolean, ours.Kind);
                    Assert.Equal(lua.Boolean, ours.Number != 0);
                    break;
                }
            case DataType.Number:
                {
                    Assert.Equal(ScriptValueKind.Number, ours.Kind);
                    if (double.IsNaN(lua.Number))
                    {
                        Assert.True(double.IsNaN(ours.Number), $"expected NaN, got {ours.Number}");
                    }
                    else
                    {
                        Assert.Equal(lua.Number, ours.Number);
                    }

                    break;
                }
            case DataType.String:
                {
                    Assert.Equal(ScriptValueKind.String, ours.Kind);
                    Assert.Equal(lua.String, (string)ours.Object, StringComparer.Ordinal);
                    break;
                }
            default:
                {
                    Assert.Fail($"unsupported reference type {lua.Type}");
                    break;
                }
        }
    }
}
