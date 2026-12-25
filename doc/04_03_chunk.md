# Compile a script once and run it repeatedly

A `LuaChunk` is a compiled script. Specify each parameter's name and CLR type when
compiling. Supply the values in the same order each time you run it.

```csharp
using System;
using System.Collections.Generic;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
env["total"] = 0;

var add = lua.CompileChunk("""
    total = total + amount
    return total
    """, "add.lua", null, new KeyValuePair<string, Type>("amount", typeof(int)));

Console.WriteLine(env.DoChunk(add, 2)[0]); // 2
Console.WriteLine(add.Run(env, 3)[0]);     // 5
```

`env.DoChunk(add, 2)` calls `add.Run(env, 2)`. The environment supplies the global
`total`, which persists between calls. The parameter `amount` belongs to one call.
Both forms return a `LuaResult`. Use `Count` to check how many values the script
returned and `[0]` for the first value.

## Choose a source

`CompileChunk` accepts a file path, a source string and name, a `TextReader` and name,
or an `ILuaLexer`. The [compile options](04_02_engine.md) follow the source, then
the optional parameter declarations. For example, `lua.CompileChunk("add.lua", null)`
reads a file and compiles it with default options and no named parameters.

## Inspect a chunk

| Property | Meaning |
| --- | --- |
| `Lua` | Engine that compiled the script. |
| `ChunkName` | Name assigned to the compiled chunk. |
| `IsCompiled` | Whether the chunk has an executable delegate. |
| `Method` | The delegate's `MethodInfo`, or `null` for an uncompiled chunk. |
| `Size` | Size of the compiled method's IL in bytes. |
| `HasDebugInfo` | Whether the chunk reports debug metadata. The [exception debugger](05_03_debug.md) records lines during exception handling even when this flag is false. |
