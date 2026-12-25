# Share tables and functions between C# and Lua

`LuaTable` stores values under Lua keys. `LuaGlobal` derives from it and provides the
standard environment. The C# examples on this page run in order in a .NET 10 console
project with a [NeoLua reference](04_01_start.md).

## Read and write the same table

Use an indexer for a computed key or a `dynamic` reference for named fields. Both
access the same table. Numeric keys keep their values across the language boundary.
Lua sequences conventionally start at 1.

```csharp
using System;
using System.Collections.Generic;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
dynamic globals = env;
var scores = new LuaTable();
scores[1] = 2;
scores[2] = 4;
env["scores"] = scores;

env.DoChunk("scores.total = scores[1] + scores[2]", "scores.lua");
Console.WriteLine(globals.scores.total); // 6
Console.WriteLine(scores["total"]);     // 6
```

## Pass inputs for a single call

Pass named arguments to `DoChunk` to avoid adding globals. The dynamic `dochunk`
function takes alternating names and values. For repeated calls, you can also
[compile the script once](04_03_chunk.md).

```csharp
var result = env.DoChunk("return scores.total + bonus", "bonus.lua",
    new KeyValuePair<string, object>("bonus", 3));
Console.WriteLine(result[0]); // 9
Console.WriteLine(globals.dochunk("return bonus", "bonus.lua", "bonus", 3)[0]); // 3
```

## Call functions in both directions

Assign a C# delegate to a global to make it callable from Lua. An untyped Lua function
can return multiple values through `LuaResult`. A function with explicit argument and
return types can expose a matching typed delegate.

```csharp
env["hostAdd"] = new Func<int, int, int>((a, b) => a + b);
env.DoChunk("""
    function pair(a, b)
        return hostAdd(a, b), a - b
    end
    function add(a : int, b : int) : int
        return hostAdd(a, b)
    end
    """, "functions.lua");

LuaResult pair = globals.pair(4, 2);
Console.WriteLine(pair[1]); // 2
var add = (Func<int, int, int>)globals.add;
Console.WriteLine(add(4, 2)); // 6
```

## Give a method its receiver

In Lua, `scores:sum()` passes the table as the first argument. In dynamic C#,
`DefineMethod` marks a delegate so the call supplies that argument automatically.
An ordinary function field needs an explicit receiver from C#.

```csharp
var sum = new Func<LuaTable, int>(self =>
    Convert.ToInt32(self[1]) + Convert.ToInt32(self[2]));
scores["sum"] = sum;
scores.DefineMethod("sumMethod", sum);
Console.WriteLine(env.DoChunk("return scores:sum()", "sum.lua")[0]); // 6
Console.WriteLine(globals.scores.sum(scores)); // 6
Console.WriteLine(globals.scores.sumMethod()); // 6
```

Lua can also construct tables with their own state. The method declaration below
introduces a `self` parameter for the table that receives the call.

```lua
local function newCounter()
    local counter = { total = 0 }
    function counter:add(value)
        self.total = self.total + value
    end
    return counter
end

local counter = newCounter()
counter:add(3)
return counter.total
```

## Save table data as text

Lua Script Object Notation (LSON) represents data using Lua table syntax. Use
`ToLson` and `FromLson` with data tables containing values such as strings, numbers,
booleans and nested tables. Keep functions and cyclic references out of the data.

```lua
local text = table.ToLson({ name = "Ada", 23 }, false)
local copy = table.FromLson(text)
return copy.name, copy[1]
```

The second argument `false` selects compact output. For two-space indentation, use
`table.ToLson(copy, true, "  ")`. From C#, use `tableValue.ToLson()` and
`LuaTable.FromLson(text)`.
