# Basic concepts

## Values and types

An ordinary Lua variable can hold different kinds of values over its lifetime.
Use `type(value)` to inspect the current value and `math.type(number)` to
distinguish integers from floats. An explicit [type annotation](03_language.md)
constrains the values you can assign.

| Lua value | Representation in .NET |
| --- | --- |
| `nil` | `null` |
| `true` or `false` | `System.Boolean` |
| Integer or float | Signed 64-bit integer arithmetic and double precision by default |
| String | `System.String` with Lua byte operations |
| Table | `LuaTable` |
| Lua function | A compiled delegate |
| Coroutine | `LuaThread` |
| Userdata | A host value such as a `StringBuilder` |

Only `false` and `nil` are false in a condition. Zero and the empty string
are true. Arithmetic can convert numeric strings. Equality keeps the types
distinct.

```lua
local value = "5"
assert(value ~= 5)
value = value + 8
assert(value == 13 and type(value) == "number")
```

Lua strings can hold arbitrary bytes. For text, `#s` measures UTF-8 bytes,
`utf8.len(s)` counts code points, and the .NET property `s.Length` counts
UTF-16 code units. For binary strings, see [string operations](06_std.md#strings-and-utf-8).

## Environments and chunks

The `Lua` engine compiles a script into an executable chunk and caches
dynamic calls. A `LuaGlobal` environment is a table that supplies the standard
libraries and holds globals. Chunks run in the same environment share those
globals. Create another environment on the same engine for a separate set.

```csharp
using Neo.IronLua;

using var lua = new Lua();
var globals = lua.CreateEnvironment();
globals["price"] = 7;
LuaResult result = globals.DoChunk("return price * 3, nil", "order.lua");
System.Console.WriteLine(result.Count);  // 2
System.Console.WriteLine(result[0]);     // 21
```

`LuaResult` uses zero-based indexing. Check `Count` to distinguish a final
`nil` from an omitted result. See [running chunks](04_03_chunk.md) and
[working with tables in C#](04_04_table.md).

## Errors and protected calls

A syntax error during compilation raises `LuaParseException` in C#.
During execution, Lua's `error(value)` raises `LuaRuntimeException`.
Exceptions from .NET code can also reach the host in their original types.

Use `pcall(f, ...)` in Lua to get `true` followed by the results, or `false`
followed by the error. A Lua error can carry a table or another Lua value.
A thrown .NET exception normally produces a message string.

```lua
local problem = { code = 404 }
local ok, err = pcall(function() error(problem) end)
assert(not ok and err == problem)
```

Use `xpcall(f, handler, ...)` to inspect an error before the stack unwinds.
The handler's first result becomes the error returned to the caller. With
[CLR access](05_01_clr.md), `clr.exception` gives the active exception
inside the handler. Nested handlers restore the previous exception.

```lua
local ok, kind = xpcall(function()
    return clr.int.Parse("invalid")
end, function(message)
    return clr.exception:GetType().Name
end)
assert(not ok and kind == "FormatException")
```

`clr.traceback()` formats the active exception or the current stack.
For Lua source locations, set `LuaCompileOptions.DebugEngine` to
`LuaExceptionDebugger.Default` before compiling. See [debugging](05_03_debug.md).

## Metatables and metamethods

A metatable supplies functions that change how a table responds to operations.
Attach it with `setmetatable` or the C# property `LuaTable.MetaTable`.

```lua
local mt = {
    __add = function(a, b) return a.value + b.value end
}
local a = setmetatable({ value = 40 }, mt)
local b = setmetatable({ value = 2 }, mt)
assert(a + b == 42)
```

| Operation | Metamethods |
| --- | --- |
| Missing keys on read or write | `__index`, `__newindex` |
| Calls, length, concatenation and display | `__call`, `__len`, `__concat`, `__tostring` |
| Arithmetic | `__add`, `__sub`, `__mul`, `__div`, `__idiv`, `__mod`, `__pow`, `__unm` |
| Bit operations | `__band`, `__bor`, `__bxor`, `__bnot`, `__shl`, `__shr` |
| Comparisons | `__eq`, `__lt`, `__le` |
| Iteration and scope exit | `__pairs`, `__close` |
| Weak entries and finalization | `__mode`, `__gc` |
| NeoLua property change notification | `__changed(table, propertyName)` |

A non-nil `__metatable` field **in the metatable** protects it. Lua's
`getmetatable` returns that field, even when it is `false`. Both
`setmetatable` and `clone` reject a protected table. `debug.getmetatable(t)`
and the C# property still expose the actual metatable. A field named
`__metatable` on the original table is an ordinary entry.

For `a * b`, Lua checks the left metatable for `__mul` first. If it has
no handler, Lua checks the right one. Either handler receives `a, b` in
that order, so `4 * vector` passes the number first.

Use `__mode = "k"` for weak keys, `"v"` for weak values or `"kv"` for
both. For example, `setmetatable({}, { __mode = "k" })` can hold data
about an object without keeping that object alive, even when the data
refers back to its key. Numbers, booleans and strings stay in the table.
Dead entries are swept on access. Explicit collection also sweeps tables
with weak values to release their strong keys.

Install `__gc` **before** calling `setmetatable`. Adding the field later
requires attaching the metatable again to register the table. The runtime
looks up the current handler when it runs. Removing the field prevents
that call. See [collection timing](06_std.md#basic-functions).

`clone(t)` makes a shallow copy of an ordinary table without calling its
metamethods. The copy shares nested values and the metatable. It returns
`nil`, numbers, booleans and strings unchanged. A missing argument,
function, thread or ordinary .NET class instance raises an error.
[Structs](05_01_clr.md#structs-and-references) have their own copying rules.

## Resource lifetime

The .NET garbage collector manages memory. Use a [close local](03_language.md#resource-cleanup)
when a resource needs to be released at a specific point. For a suspended
coroutine, `coroutine.close` runs pending cleanup. See the
[coroutine library](06_std.md#coroutines).
