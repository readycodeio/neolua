# Standard libraries

NeoLua targets Lua 5.4 and also exposes .NET services. This guide covers
the default `LuaGlobal` environment and the differences that matter when
moving scripts between runtimes.

## Basic functions

- Inspect values with `type`, `tostring` and `tonumber`. For userdata,
  `type(value, true)` returns the full CLR type name. `_G` holds the global
  environment and `_VERSION` identifies the runtime.
- `assert` raises an error for `nil` or `false` and returns its first
  argument on success. Use `error`, `pcall` and `xpcall` for
  [error handling](02_basics.md#errors-and-protected-calls).
- `print` separates values with tabs. The default `LuaGlobal.OnPrint`
  writes to the console in interactive processes and to debug output
  otherwise. A host can override it.
- Use `select("#", ...)` to count arguments, including trailing nils.
  `select(i, ...)` returns the arguments starting at position `i`.
- `collectgarbage("count")` reports managed memory in KiB and a byte
  remainder. `collectgarbage()` and `collectgarbage("collect")` request a
  blocking collection of all .NET generations, run pending table finalizers
  and return 0. This can pause the entire process. Avoid it in frame loops.
  The request leaves compaction to .NET and does not ask it to release
  extra memory to the operating system. `"step"` and
  `"isrunning"` return true and `"setpause"` returns false. These options
  do not provide Lua's collector tuning controls.

The CLR queues unreachable tables registered for `__gc`. The Lua engine
runs the callbacks on the calling thread during explicit collection or
at the next chunk entry. Disposing the engine runs outstanding callbacks
even for live tables. Each batch runs in reverse registration order.
Callbacks cannot yield or start another collection. An error in one
callback does not stop the rest. Collection timing depends
on .NET reachability. Use `<close>` for deterministic cleanup.

## Loading code

`load` accepts source text or a reader function. `loadfile` reads a named
file. On successful compilation they return a callable. A syntax error
returns `nil` and a message. The optional environment supplies globals.

```lua
local run, err = load("return price * 3", "order", "t", { price = 7 })
assert(run, err)
assert(run() == 21)
```

`dofile(filename)` compiles and runs a named text file. NeoLua's
`dochunk(code, name)` runs source directly and can also run a compiled
chunk supplied by the host.

Use mode `"t"` for text, `"b"` for binary or `"bt"` to allow either.
The default `new Lua()` engine disables binary loading and `string.dump`.
A host can enable authenticated dumps by passing a 32-byte key to the
`Lua` constructor. Loading requires a compatible runtime and matching key.
Only a subset of compiled Lua functions can be dumped. For example, a
generic `for` loop prevents dumping. Distribute source for portability.
The binary format is specific to NeoLua.

## Modules and `require`

`require(name)` checks `package.loaded` for a value other than `nil` or
`false`. Otherwise it looks for a loader in `package.preload` and then
searches `package.path` for a Lua file. A fresh load returns the module
and loader data. A cache hit returns just the module.

```lua
package.preload["prices"] = function(name, source)
    return { unit = 7 }
end
local prices, source = require("prices")
assert(source == ":preload:" and prices.unit == 7)
assert(require("prices") == prices)
```

A loader can set `package.loaded[name]` itself and return `nil`. If no
value is supplied, `require` caches `true`.

`require` tries the templates in `package.path` from left to right and
uses the first readable file. With `package.path = "./?.lua"`,
`require("util.tester")` loads `util/tester.lua`. The loader receives
`"util.tester"` and the resolved filename. The keys in `package.preload`
and `package.loaded` keep the dots. NeoLua also accepts an existing
directory in `package.path` as shorthand for a `?.lua` template inside it.
Both lookup functions expand this shorthand and the host variables
`%currentdirectory%` and `%executingdirectory%`.

`package.searchpath(name, path [, sep [, rep]])` searches a
semicolon-separated list of templates without loading a module. It
replaces `sep` (default `"."`) in the name with `rep` (default platform
directory separator), then inserts the result at each `?`. An empty
`sep` leaves the name unchanged. It returns the first readable filename
or `nil` and a message listing the paths it tried.

The package library has no native C module loader or configurable
`package.searchers` list.

## Strings and UTF-8

Lua string operations use byte positions starting at 1. Use `string.byte`,
`string.char`, `string.len` and `string.sub` to inspect and construct byte
strings. A slice can split a UTF-8 sequence. Use `utf8.len`, `utf8.codes`,
`utf8.offset`, `utf8.char` and `utf8.codepoint` to work with code points.

```lua
local text = "A😀"
assert(#text == 5 and text.Length == 3 and utf8.len(text) == 2)
local data = string.char(255, 0)
assert(string.byte(data, 1) == 255 and #data == 2)
```

Lua strings cross the .NET boundary as `System.String`. NeoLua preserves
undecodable bytes using isolated low surrogates. When passing binary data
through C#, keep the string unchanged. A standard text encoder can replace
those values. Use Lua concatenation to rejoin byte fragments.

`string.find`, `match`, `gmatch` and `gsub` use Lua patterns by default.
Pass `true` as the fourth argument to `string.find` for a literal search.
Other helpers include `format`, `lower`, `upper`, `rep` and `reverse`.

Use `string.pack`, `packsize` and `unpack` for binary records. The final
result of `unpack` gives the next byte position.

```lua
local record = string.pack("<I2B", 513, 7)
local id, flag, pos = string.unpack("<I2B", record)
assert(id == 513 and flag == 7 and pos == 4)
```

## Tables

Use `next`, `pairs` and `ipairs` for traversal. `rawget`, `rawset`,
`rawlen` and `rawequal` bypass the corresponding metamethods.
See [metatables](02_basics.md#metatables-and-metamethods) for `getmetatable`,
`setmetatable` and `clone`. NeoLua also exposes `mpairs` for named members,
`rawmembers` for the member collection and `rawarray` for the array list.

`table.concat`, `insert`, `remove` and `sort` work with sequences.
`table.move` copies an inclusive range, including overlapping ranges.
`table.pack` records the argument count in `n`. Pass it to `table.unpack`
to preserve trailing nils.

```lua
local values = table.pack("first", nil, "third", nil)
assert(select("#", table.unpack(values, 1, values.n)) == 4)
local copy = table.move(values, 1, values.n, 1, {})
assert(copy[3] == "third")
```

## Numbers and bit operations

`math.type` distinguishes `"integer"` and `"float"`. `math.tointeger`
returns `nil` when exact conversion fails. `math.mininteger` and
`math.maxinteger` give the signed 64-bit limits. `math.ult` compares
integers as unsigned values.

The math library includes rounding, powers, logarithms, trigonometry and
extrema. `math.huge` is positive infinity. Lua scripts use the Lua 5.4
random generator with 64-bit integers. Given the same pair of seeds,
the same sequence of calls produces the same results as stock Lua 5.4.

```lua
local a, b = math.randomseed(42, 17)
local roll = math.random(1, 6)    -- Both 1 and 6 are possible.
math.randomseed(a, b)
assert(math.random(6) == roll)
```

`math.random()` returns a float in [0, 1). `math.random(0)` returns a
signed 64-bit integer using all 64 random bits. `math.randomseed()`
chooses and returns 2 seeds that you can save and replay. A single
explicit seed sets the second seed to 0.

Each `Lua` engine owns its generator. Its environments share that state.
Seed scripts from C# with `env.DoChunk("math.randomseed(42)", "seed.lua")`.
Direct CLR calls to the static `LuaLibraryMath` helpers, including through
a C# dynamic receiver, use a separate legacy generator.

Use Lua's integer bit operators for full-width operations. The optional
compatibility library `bit32` uses the low 32 bits of operands. It provides
`band`, `bor`, `bxor`, `bnot`, `btest`, `extract`, `replace`, `lshift`,
`rshift`, `arshift`, `lrotate` and `rrotate`.

## Coroutines

`coroutine.create` prepares a coroutine. `resume` runs it until it yields,
returns or fails. `running` identifies the current thread and whether it is
the main thread. Use `status` to check its state. `wrap` returns a callable
that propagates errors. The library does not expose `coroutine.isyieldable`.

```lua
local co = coroutine.create(function()
    coroutine.yield("ready")
end)
local ok, state = coroutine.resume(co)
assert(ok and state == "ready")
assert(coroutine.close(co))
assert(coroutine.status(co) == "dead")
```

Call `coroutine.close` when abandoning a suspended coroutine or after a
failed resume. It runs pending close handlers and can return `false` and
an error. A running coroutine cannot close itself. The host can use
`LuaThread.BeginResume` and `EndResume` to start and await a resume.

## Files and operating system

`io.open` returns a file or `nil` and a message. Use `file:read`,
`file:write`, `file:lines`, `file:seek`, `file:flush` and `file:close`.
A [close local](03_language.md#resource-cleanup) closes a handle on scope
exit. `io.lines(filename)` supplies cleanup for a generic loop, including
an early exit. `file:setvbuf` has no effect.

The file library uses text readers and writers. Its default encoding is
ASCII. The host can change `LuaFilePackage.DefaultEncoding`. Use `io.input`
and `io.output` to select default streams for `io.read` and `io.write`.
`io.type` distinguishes open and closed files. `io.tmpfile` and
`io.tmpfilenew` create temporary files that are deleted on close.

The `os` library includes `clock`, `date`, `time`, `difftime`, `getenv`,
`remove`, `rename` and `tmpname`. `os.setlocale` is unimplemented.
Review access to `io.popen`, `os.execute` and `os.exit` when exposing
the standard environment to scripts. They can start or terminate processes.

## Debugging

Use `debug.getmetatable(value)` to inspect the actual metatable even when
`getmetatable` returns a protection token. Strings share a metatable within
an environment. Its `__index` points to the string library. Editing the
metatable does not redefine the runtime's built-in string operations.

Use `debug.getinfo(1, "Sl")` for the current Lua call and level 2 for
its caller. A level beyond the Lua call stack returns `nil`. Pass a
function instead of a level to inspect its definition without running it.

```lua
local function log(message)
    local caller = debug.getinfo(2, "Sl")
    print(caller.short_src, caller.currentline, message)
end
log("ready")
```

`S` selects the source name, short name, kind and definition lines.
`l` selects the current line, or -1 for a function inspected directly.
`u` includes the parameter count and vararg flag. With a function
argument, `f` returns the supplied function. Omitting the options requests
all of these fields.

### Configure source tracking from C#

`LuaCompileOptions.TrackSourceLocations` defaults to `true`. Leave it enabled
for scripts that inspect their callers, such as `lume.trace`. To omit active
frame and line updates in newly compiled code, set the option before loading
the scripts.

```csharp
using var lua = new Lua();
var env = lua.CreateEnvironment();
env.DefaultCompileOptions = new LuaCompileOptions { TrackSourceLocations = false };
env.DoChunk("return 42", "example.lua");
```

The environment default applies to `DoChunk`, `dofile`, `load` and `loadfile`.
`require` inherits this setting unless `env.LuaPackage.CompileOptions` supplies
its own. A module already in `package.loaded` stays loaded. When calling
`lua.CompileChunk` directly, pass the options to that call. Changing the
setting leaves existing compiled code unchanged.

Stack levels in `debug.getinfo` count tracked Lua frames. If no such frame
exists at the requested level, the result is `nil`. Looking up a function
directly still provides its definition and signature. The host's
[exception debugger](05_03_debug.md) is configured separately.

The compiler tracks Lua calls and dynamic member and index access on the
current thread. CLR dispatch frames, suspended threads and implicit operator
calls do not have a complete Lua stack representation. Active closures,
upvalue counts, inferred call names, transfer details, tail-call history and
tables of executable lines are outside this source-location support.

`debug.traceback` formats a stack trace. For captured variables the debug
library provides `getupvalue`, `setupvalue`, `upvalueid` and `upvaluejoin`.
Use upvalue IDs only for comparison. Support depends on the compiled
closure. Lua VM hooks, local variable inspection and registry access are
unavailable. See [host debugging](05_03_debug.md).
