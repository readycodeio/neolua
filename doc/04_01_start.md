# Run Lua from a .NET 10 application

Create a .NET 10 console project and add a project reference to
[NeoLua.csproj](../NeoLua/NeoLua.csproj). If you cloned this repository, initialize the
compiler dependency from the repository root with `git submodule update --init --recursive`.

Replace the contents of `Program.cs` with this example. The host gives Lua a discount
function and a unit price. Lua returns both the original price and the discounted total.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
env["unitPrice"] = 20;
env["discount"] = new Func<int, int>(price => price - 5);

LuaResult prices = env.DoChunk("""
    local subtotal = unitPrice * 3
    return subtotal, discount(subtotal)
    """, "order.lua");

Console.WriteLine($"Subtotal {prices[0]}, total {prices[1]}");
```

Run `dotnet run` from the console project directory. The output is `Subtotal 60, total 55`.

The [engine](04_02_engine.md) compiles Lua source. Its [environment](04_04_table.md)
holds the globals shared by scripts that use it. Here `order.lua` is a source name for
diagnostics. To read a file from disk instead, call `env.DoChunk("order.lua")`.

`DoChunk` compiles and runs the script in one call. To reuse compiled code, create a
[chunk](04_03_chunk.md). To include source lines in runtime errors, enable
[exception debugging](05_03_debug.md).
