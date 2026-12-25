# Diagnose script errors and trace execution

## Report the Lua source location

When compilation fails, `LuaParseException` provides the source name, line and column.
For runtime errors, enable `LuaExceptionDebugger.Default` from the core library before
compiling. The debugger records Lua source locations as exceptions leave Lua functions.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
env.DefaultCompileOptions = new LuaCompileOptions
{
    DebugEngine = LuaExceptionDebugger.Default
};

try
{
    env.DoChunk("error('missing order')", "order.lua");
}
catch (LuaParseException ex)
{
    Console.Error.WriteLine($"{ex.FileName} ({ex.Line}, {ex.Column}) {ex.Message}");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(LuaExceptionData.GetData(ex).FormatStackTrace(0, true));
}
```

`FormatStackTrace(0, true)` keeps Lua frames and hides CLR frames. Use
`FormatStackTrace(0, false)` to include CLR frames. For a [precompiled chunk](04_03_chunk.md),
pass the options directly to `CompileChunk` when you create it.

## Receive line callbacks

Add a project reference to [NeoLua.Dbg](../NeoLua.Dbg/NeoLua.Dbg.csproj) for
`LuaTraceLineDebugger`. Override `OnTracePoint` to inspect the source location or
look up local variables through `e.Locals` during the callback.

```csharp
using System;
using Neo.IronLua;

using var lua = new Lua();
var env = lua.CreateEnvironment();
var options = new LuaCompileOptions { DebugEngine = new LineLogger() };
var chunk = lua.CompileChunk("local x = 1\nreturn x + 1", "trace.lua", options);
env.DoChunk(chunk);

public sealed class LineLogger : LuaTraceLineDebugger
{
    protected override void OnTracePoint(LuaTraceLineEventArgs e)
        => Console.WriteLine($"{e.SourceName} ({e.SourceLine})");
}
```

The debugger also offers `OnFrameEnter`, `OnFrameExit` and `OnExceptionUnwind` callbacks.
