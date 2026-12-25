# NeoCmd console and .NET 10 scripts

[NeoCmd](../NeoCmd/NeoCmd.csproj) is a legacy interactive console targeting .NET
Framework 4.8. Its project references point to .NET 10 libraries, so the project
cannot build against this fork as configured.

## Run a script file on .NET 10

Use the [console project setup](04_01_start.md) and put the following in `Program.cs`.
Run `dotnet run -- example.lua` from the console project directory with a Lua file
that contains `return 6 * 7`. The host prints `42`.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
LuaResult result = env.DoChunk(args[0]);
for (int i = 0; i < result.Count; i++)
    Console.WriteLine(result[i]);
```

## Read the legacy console source

The [command loop](../NeoCmd/Program.cs) collects input until a blank line. Starting
a fresh line of input with `=` evaluates an expression immediately. These commands
describe the legacy console only.

| Command | Action |
| --- | --- |
| `:h`, `:q` | Show help or quit. |
| `:c` | Clear the input buffer. |
| `:load path` | Read and execute a script file. |
| `:list`, `:env` | List globals or create a fresh environment. |
| `:cache` | Print binding rules. |
| `:clron`, `:clroff` | Enable or disable recognition of `clr` in subsequent compilations. |
| `:debugon`, `:debugoff` | Enable legacy stack traces or disable debugging. |
| `:debugtrace`, `:debugtexcept` | Select line tracing or exception diagnostics. |

For the .NET 10 equivalents of the tracing and exception modes, see
[Diagnose script errors and trace execution](05_03_debug.md).
