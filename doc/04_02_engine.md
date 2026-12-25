# Choose how to run Lua code

`Neo.IronLua.Lua` compiles scripts and caches dynamic binding rules. Keep the engine
alive while you use its environments and compiled code. A single engine can create
multiple environments, each with its own global variables.

| If you need to | Use |
| --- | --- |
| Run a source string or a file once | [LuaGlobal.DoChunk](04_01_start.md) |
| Run the same script with different inputs or environments | [Lua.CompileChunk](04_03_chunk.md) |
| Call a formula directly from C# without a global environment | `Lua.CreateLambda` |

## Create an environment

`lua.CreateEnvironment()` creates a [LuaGlobal table](04_04_table.md) with the standard
libraries. By default, scripts have public CLR member access. The overload
`lua.CreateEnvironment(assembly)` gives scripts the CLR member access of the supplied
assembly. Use `lua.CreateEnvironment<T>()` for a [custom environment](05_02_extent.md)
with a public constructor that takes a `Lua` instance.

## Set compilation options

Pass a `LuaCompileOptions` instance to `CompileChunk` or assign it to
`env.DefaultCompileOptions` for source compiled by `DoChunk`. Passing `null` to
`CompileChunk` selects the engine defaults. Changing options affects future compilations.

| Option | Default | Purpose |
| --- | --- | --- |
| `ClrEnabled` | `true` | Recognize the `clr` namespace in scripts. |
| `EnableLocalInference` | `true` | Infer types for eligible Lua locals. Explicit types still apply when disabled. |
| `DebugEngine` | `null` | Add [exception diagnostics or line tracing](05_03_debug.md). |

## Compile a formula as a delegate

`CreateLambda<T>` takes a name, Lua source and optional parameter names. The delegate
type determines the argument and return types. Omitting a parameter name uses the name
from the delegate's `Invoke` method.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var twice = lua.CreateLambda<Func<double, double>>("twice", "return x * 2", "x");
Console.WriteLine(twice(3.5)); // 7
```

A standalone delegate can use its arguments, locals and enabled CLR access. For globals
such as `math` and `print`, run a chunk in a standard environment. To configure a
delegate, pass compile options before its name. If the signature is known only at runtime,
the non-generic overload accepts a delegate type, return type and named parameter types.

## Inspect the engine

- `IntegerType` and `FloatType` report the numeric defaults selected at construction.
  `new Lua()` uses `LuaIntegerType.Int64` and `LuaFloatType.Double`.
- `ParseNumber(text)` parses a number. The second overload accepts a numeric base.
- `Lua.Version` reports the engine assembly's file version.
- `DumpRuleCaches(writer)` writes binding diagnostics to a `TextWriter`. `Clear()`
  clears the binder cache. Create another environment for a fresh set of globals.
