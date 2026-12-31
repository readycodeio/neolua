# Lua language and NeoLua extensions

NeoLua targets Lua 5.4. You can use ordinary Lua variables, functions and
tables throughout a script. The extensions below let you specify .NET types,
call methods and iterate collections. See the [library guide](06_std.md)
for compatibility details.

## Type annotations and inference

Put `: type` after a local, loop variable or parameter name. Put a function's
return type after its parameter list. A declared type requests conversion to
that type. An incompatible value can cause a compilation or runtime error.

```lua
local function qualifies(score : int) : bool
    return score >= 10
end

local count : int = 0
for score : int in clr.int[](12, 8, 15) do
    if qualifies(score) then count = count + 1 end
end
assert(count == 2)
```

You can annotate just the arguments you need. A function without a return
annotation can return multiple values. Use `: void` for a callback that
returns no values.

NeoLua infers types for eligible locals by default. It can also infer callback
parameters from a matching .NET delegate signature. An ordinary local can
still change type. The host can set `LuaCompileOptions.EnableLocalInference`
to `false`. Explicit annotations and the lifetime rules for stack-only values
still apply.

## Read-only locals

The Lua 5.4 attribute `<const>` prevents reassignment, including from a
nested function. The initializer runs each time execution reaches the
declaration. You can still update fields on a mutable object.

```lua
local box <const> = { value = 2 }
box.value = box.value + 3
assert(box.value == 5)
```

## Type aliases and conversions

A `<const>` local initialized directly from a public CLR type can name that
type in annotations and `cast` expressions. The compiler must be able to
resolve the type. A function returning a type at runtime cannot supply
such an alias. Calls and property reads still run when the script executes.

```lua
local Builder <const> = clr.System.Text.StringBuilder
local text : Builder = Builder()
local n = cast(int, "42")
text:Append(n)
assert(text:ToString() == "42")
```

`cast(type, expression)` converts an expression. To require a particular
parameter type in a call, use an [argument annotation](05_01_clr.md#overload-selection)
such as `text:Append(42 : clr.long)`. A host can also register names with
`LuaType.RegisterTypeAlias`.

## Fields and method calls

Use `t.read` to get a field and `t:read()` to call it with `t` as the first
argument. A method declaration gives that argument the name `self`.

```lua
local t = { value = 42 }
function t:read() return self.value end
local read = t.read
assert(t:read() == 42 and t.read(t) == 42 and read(t) == 42)
```

A colon call evaluates the receiver once and looks up the field before
evaluating the arguments. Even a CLR callable stored in a Lua table
receives the table as the first argument. Bare `t:read` is a syntax error.
Calling a non-callable value such as `t:value()` raises a runtime error.

NeoLua also accepts a colon on the left of a method assignment. In
`t:add = function(self, x) return self.n + x end`, write the `self`
parameter explicitly. The call `t:add(4)` supplies it automatically.

[.NET instance methods](05_01_clr.md#constructors-methods-and-properties) follow
the same rule. `text:Append("!")` and `text.Append(text, "!")` both pass
`text` as the receiver. For a static method use a dot, as in
`clr.System.Math.Abs(-7)`. A call to a CLR method can use named
arguments such as `f(y=3, x=2)` if the .NET parameters have those names.
Use positional arguments for Lua functions because their compiled delegate
parameter names can differ from the Lua source.

## Multiple results and assignment

The final expression in an assignment can supply several values. Earlier
expressions supply one each. Parentheses around a call keep just its first
result. Missing values become `nil` and excess values are discarded.

```lua
local function pair() return 7, 9 end
local a, b, c = pair(), pair()
assert(a == 7 and b == 7 and c == 9)
local x, y = (pair())
assert(x == 7 and y == nil)
```

A CLR tuple is one value. In `local x, y = pairValue` the final expression
can split a tuple or a CLR object with an accessible `Deconstruct` method.
The number of components must match the remaining destinations. A mismatch
or ambiguous method raises an error. A single destination keeps the entire
value. Returning a tuple or passing it as an argument keeps it intact too.

An `object[]` returned by C# stays one array. To supply several results
from C#, return `new LuaResult(items)` where `items` is an `object[]`.

## Iteration with `for`

A numeric loop includes its limit when the step reaches it. The default
step is 1. Use `ipairs` for consecutive indices starting at 1 and `pairs`
for all entries in an ordinary table, in unspecified order.

```lua
for i = 10, 2, -2 do print(i) end
for i, word in ipairs({"Hello", "World"}) do print(i, word) end
for key, value in pairs({x = 1, y = 2}) do print(key, value) end
```

A generic Lua loop calls an iterator with its state and previous control
value. Its first result becomes the next control value. A first result of
`nil` ends the loop. An optional fourth value in the iterator setup is
closed on exit.

A single non-callable .NET collection implementing `IEnumerable` can
supply elements directly. A single loop variable receives the entire
element, including a tuple or a null (`nil`). With two or more variables,
each element must be a tuple of matching length or support a matching
`Deconstruct`. A null first component does not end enumeration.

```lua
local Scores = clr.System.Collections.Generic.Dictionary[clr.string, clr.int]
local scores = Scores()
scores:Add("Ada", 12)
for name, score in scores do
    assert(name == "Ada" and score == 12)
end
```

When the compiler knows the source type and its `GetEnumerator()` yields
a stack-only C# `ref struct`, `for row in rows do` keeps the whole row.
Use `for view, index in rows do` to call an accessible `Deconstruct` with
two `out` parameters. A row returned by value is immutable. Mark its
instance `Deconstruct` method or the row type itself `readonly`.
Each stack-only output stays in the loop body and
follows the [scoped value rules](05_01_clr.md). The compiler infers its
type even when the other output is an ordinary value. If different
calling modules select different methods, their output types must match
because the chunk has one compiled loop body.

NeoLua disposes a disposable enumerator on exit, including a break, return
or error. Callable objects take the iterator path. Lua tables and strings
keep Lua semantics. Use `string.gmatch(text, ".")` for bytes or
`utf8.codes(text)` for code points. `foreach` is an ordinary identifier.

## Resource cleanup

Use `<close>` to release a resource when its local goes out of scope. The
local cannot be reassigned. One declaration can mix ordinary and `<const>`
locals with at most one `<close>` local.

```lua
do
    local reader <close> = clr.System.IO.StringReader("Hello")
    assert(reader:ReadLine() == "Hello")
end
```

Resources close in reverse declaration order when control leaves the scope
normally, by a jump, by return or during error handling. A Lua table uses
`__close(value, error)`. The second argument is `nil` on normal exit.
Lua files close their handles and .NET resources can implement `IDisposable`.
A mutating `Dispose()` requires a writable receiver. Lua ignores `nil` and
`false` in a close declaration. See [coroutine cleanup](06_std.md#coroutines)
for suspended and failed coroutines.

## Exception handlers

Use [protected calls](02_basics.md#errors-and-protected-calls) for Lua error
values. NeoLua also accepts typed exception handlers after a `do` block.
The first matching handler receives the exception. A final `function`
without a parameter list runs on exit.

```lua
local handled, finished = false, false
do
    clr.int.Parse("invalid")
end(
    function(e : System.FormatException)
        handled = true
    end,
    function(e)
        rethrow
    end,
    function
        finished = true
    end
)
assert(handled and finished)
```

The body's close locals run before these handlers. Use `rethrow` in a
catch handler to propagate the same exception. Separate any unrelated
parenthesized call following a `do` block with a semicolon.
