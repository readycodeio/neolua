# Extend the Lua environment

To expose one C# function, assign a delegate to a global. To group related functions,
use a [LuaTable](04_04_table.md) or register a CLR type. The examples below use
the [same console project setup](04_01_start.md).

## Register a type and a table

`RegisterPackage` binds a CLR type to a global name. Lua can call its public static
methods through that name. A table lets you choose individual members and provide
different values for each environment.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
env.RegisterPackage("numbers", typeof(Math));
var tools = new LuaTable();
tools["doubleIt"] = new Func<int, int>(x => x * 2);
env["tools"] = tools;

var result = env.DoChunk("return tools.doubleIt(numbers.Abs(-3))", "tools.lua");
Console.WriteLine(result[0]); // 6
```

Both names are available immediately. The script can use them without calling
`require`. To replace a global temporarily, save its original value and assign it
back when finished.

## Define a reusable environment

Derive from `LuaGlobal` to give each new environment the same host functions.
Mark a method with `LuaMember` to choose its Lua name. The engine passes itself to
the public constructor. To redirect the built-in `print` function, override `OnPrint`.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment<HostEnvironment>();
env.DoChunk("print(square(5))", "square.lua"); // [Lua] 25

public sealed class HostEnvironment : LuaGlobal
{
    public HostEnvironment(Lua lua) : base(lua) { }

    [LuaMember("square")]
    private int Square(int x) => x * x;

    protected override void OnPrint(string text) => Console.WriteLine($"[Lua] {text}");
}
```
