# NeoLua for ReadyM

Run Lua scripts in a .NET 10 application. A script can call C# methods, pass a Lua function to C# as a callback and work with .NET objects directly.

**Neolithos** created NeoLua. The original team wrote the Lua compiler in C#, integrated it with the .NET Dynamic Language Runtime (DLR) and built the Lua libraries and C# interface.

**ReadyCode** maintains this fork for ReadyM. We extended Lua 5.4 compatibility, C# method selection and support for structs and references. The library keeps the `Neo.IronLua` namespace and the [Apache 2.0 license](LICENSE.md).

## Build and test the library

Install the .NET 10 SDK and Git. Clone the fork with its [ReadyM.Emit](https://github.com/readycodeio/readym-emit) submodule. The runtime needs a .NET environment that supports dynamic code generation.

```sh
git clone --recurse-submodules https://github.com/readycodeio/neolua.git
cd neolua
dotnet test NeoLua.Test/NeoLua.Test.csproj -c Release
```

For an existing checkout, run `git submodule update --init --recursive` first. The core library references the ReadyM.Emit project directly. The optional Mono.Cecil adapter is separate.

## Run Lua from C#

From the repository root, create a console application and reference this fork.

```sh
dotnet new console -n LuaDemo -f net10.0
dotnet add LuaDemo/LuaDemo.csproj reference NeoLua/NeoLua.csproj
```

Replace `LuaDemo/Program.cs` with this code. The C# application supplies a score. Lua adds a bonus and returns 2 values.

```csharp
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
env["score"] = 12;
var result = env.DoChunk("return score + 3, score >= 10", "scores.lua");
Console.WriteLine($"{result[0]} {result[1]}");  // 15 True
```

Run `dotnet run --project LuaDemo -c Release`. Use the same environment to share globals between scripts. To run a Lua example below, save it as `example.lua` in the current directory and replace the last 2 lines of the C# example with `env.DoChunk("example.lua");`.

### Pass callback arguments from C#

`Lua.RtInvoke` now takes `params LuaArgument[]`. Rebuild callers and replace any `object[]` argument lists with `LuaArgument[]`. Pass strings, booleans, characters and numeric scalars directly. For other arguments, choose how Lua receives them.

```csharp
var callback = env.DoChunk("return function(p, t, key) t[key] = p.X end", "point.lua")[0];
var point = new System.Numerics.Vector2(3, 4);
var table = new LuaTable();
Lua.RtInvoke(callback, LuaArgument.ByValue(point), LuaArgument.ByReference(table), "x");
Console.WriteLine(table["x"]);  // 3
```

`ByValue` captures a read-only struct snapshot when you create the argument. Lua can edit a copy with `clone(p)`. `ByReference` shares a class instance or an existing box with its current permissions. To take a snapshot of a boxed struct, cast it back to its struct type before calling `ByValue`.

Use `Lua.RtInvoke(callback, default(LuaArgument))` for one `nil`. A lone `null` binds to the argument array and supplies zero arguments.

## What changed in this fork

The original NeoLua targeted Lua 5.3 and supported several .NET platforms. This fork targets Lua 5.4 source behavior on .NET 10. Some Lua features have limits, and the C# extensions require this runtime.

| Area | Original NeoLua | ReadyM fork |
| --- | --- | --- |
| Lua strings | String operations used .NET character positions. | Lua string operations use byte positions. Ordinary text passes to C# as the same .NET string. |
| Constants and cleanup | Custom declarations for constants and resources | Lua 5.4 `<const>` and `<close>`, including cleanup of .NET `IDisposable` objects |
| .NET collections | A separate `foreach` loop | Lua’s `for` loop, with optional unpacking of entries and tuples |
| Method calls | A colon could also call static methods. | Use a dot for static calls. A colon passes the receiver to an instance method. With a dot, pass it yourself. |
| C# output parameters | Updated arguments appeared as extra results. | Omit all trailing `out` arguments to receive their values after the return value. Use `ref variable` for writable arguments you supply. |
| C# structs | Ordinary CLR value handling | A value gives you a read-only snapshot. A writable reference lets you edit the original. |
| Function dumps | No binary round trip for compiled Lua functions | A host can enable authenticated dumps for a subset of Lua functions. The format is specific to this fork. |

We also revised Lua patterns, formatting, numeric table keys, metamethods, protected calls and coroutine cleanup. The [standard library guide](doc/06_std.md) describes the supported behavior and limits.

## Call C# from Lua

### Use types and callbacks

The global `clr` gives you access to .NET types. This example passes a Lua function to the LINQ method `Where`. The function receives an integer and returns a Boolean. `Sum` adds the scores that passed the test.

```lua
local scores = clr.int[](12, 8, 15)
local winners = scores:Where(function(score : int) : bool
    return score >= 10
end)
print(winners:Sum())  -- 27
print(scores[0])      -- 12
```

A .NET array starts at index 0. A Lua list starts at 1. You can add type hints to locals, loop variables, parameters and function results. The compiler can often infer a type from its use or from a known C# callback signature.

### Choose a generic method or an overload

```lua
local values = clr.System.Linq.Enumerable.Repeat[clr.int](7, 3)
local board = clr.System.Text.StringBuilder()
board:Append(values:Sum() : clr.long)
local appendText = board.Append : function(clr.string)
appendText(board, " points")
print(board:ToString())  -- 21 points
```

Brackets supply the generic type in `Repeat<int>`. The argument hint selects the `Append(long)` overload. The `: function(clr.string)` hint saves `Append(string)` as an unbound method. Pass the receiver first, as in `appendText(board, " points")`. The same rule applies to `board.Append(board, " points")`. A colon supplies the receiver for you in `board:Append(" points")`.

### Expose a method as a property

A C# library can reference [NeoLua.Abstractions](NeoLua.Abstractions/NeoLua.Abstractions.csproj) alone to use the attribute. The compiler also references this small assembly. Apply `[LuaProperty]` to a value-returning method with no ordinary parameters.

```csharp
using Neo.IronLua;

public sealed class Catalog
{
    [LuaProperty]
    public string Current() => "active";

    [LuaProperty]
    public string[] Query<T>() => new[] { typeof(T).Name };
}
```

Given a `Catalog` instance exposed as `catalog`, each direct read calls the method once. Explicit calls remain valid.

```lua
print(catalog.Current)              -- active
print(catalog:Current())            -- active
for name in catalog.Query[clr.int] do
    print(name)                     -- Int32
end
local names = catalog:Query[clr.int]()
```

The brackets supply the generic type arguments. Saving `local query = catalog.Query` preserves the method group. Call it with `query[clr.int](catalog)`. The attribute does not automatically invoke a stored method or delegate.

### Register a typed global method

A host can expose a public generic method with no ordinary parameters. Register a static method or an instance method on a `LuaGlobal` subclass. For example, given a public `[LuaProperty] T Get<T>()` on `MyGlobals`, the host can supply a short type name for use in brackets.

```csharp
var options = new LuaCompileOptions
{
    ResolveTypeName = name => name == "Clock" ? typeof(IClock) : null
};
options.RegisterGlobalMethod("lookup", typeof(MyGlobals).GetMethod("Get")!);
var chunk = lua.CompileChunk("local clock = lookup[Clock] return clock", "clock.lua", options);
var result = chunk.Run(globals); // globals is an instance of MyGlobals
```

The compiler selects `Get<IClock>()` using the host's type catalog. Each execution calls it on the current environment. `lookup[Clock]()` works with or without the attribute. Both forms preserve the declared return type for a local that keeps its initial binding.

Registration applies only to direct indexed expressions in that compilation. It creates no table entry to pass around. Local declarations take precedence. Return `null` for names the host cannot guarantee at compile time. Use ordinary Lua table lookup for keys that can change at runtime.

### Read a C# output parameter

```lua
local ok, score = clr.int.TryParse("42")
print(ok, score)  -- true  42
```

`TryParse` returns the success flag followed by the parsed score. You can also pass `ref score` to update an existing local. Pass ordinary arguments for read-only inputs such as C# `in`.

### Pass strings between Lua and C#

```lua
local text = clr.System.String.Concat("A", "😀")
print(#text)           -- 5 UTF-8 bytes
print(text.Length)     -- 3 UTF-16 code units
print(utf8.len(text))  -- 2 Unicode code points
```

Lua and C# share a `System.String`. The runtime computes bytes on demand and caches them. Lua strings can also contain arbitrary binary data. If C# needs to pass such a string back to Lua, keep it unchanged. A text encoder can replace invalid sequences.

### Edit structs and live references

Suppose a C# application exposes `player` and its position is a `Point` struct.

| C# property type | How to use it in Lua |
| --- | --- |
| `Point` | Use `local edit = clone(player.Position)`, change `edit.X` and assign `player.Position = edit` if the property has a setter. |
| `ref Point` | With `local p = player.LivePosition`, writing `p.X = 7` updates the player immediately. A second local `local q = p` observes the same change. |
| `ref readonly Point` | Read current values through the reference. Only another writable path can change them. |

A C# `ref struct` is a type with a limited lifetime. Use it within its allowed scope. The host can implement [IBoxable](NeoLua/IBoxable.cs) to supply an object that Lua can keep. See [C# interoperability](doc/05_01_clr.md) for the conversion rules.

### Handle a C# exception

```lua
local ok, message = xpcall(function()
    return clr.int.Parse("not a score")
end, function(message)
    print(clr.exception:GetType().Name)  -- FormatException
    return message
end)
print(ok, type(message))  -- false  string
```

The handler receives a string for a C# exception. Use `clr.exception` inside the handler to inspect the exception or `clr.traceback()` to format its stack trace.

## Documentation

| Topic | Guides |
| --- | --- |
| Writing scripts | [Values, tables and errors](doc/02_basics.md) · [Language and type hints](doc/03_language.md) · [Standard libraries](doc/06_std.md) |
| Hosting Lua in .NET | [Getting started](doc/04_01_start.md) · [Engine](doc/04_02_engine.md) · [Compiled chunks](doc/04_03_chunk.md) · [Tables and environments](doc/04_04_table.md) |
| Extending and debugging | [C# interoperability](doc/05_01_clr.md) · [Extending tables](doc/05_02_extent.md) · [Debugging](doc/05_03_debug.md) · [NeoCmd](doc/07_neocmd.md) |
