# Language

Because there exists a official [lua language reference](http://www.lua.org/manual/5.3/manual.html#3), I will only cover in this document the differences.

## Explicit types

```
vardecl ::= name [ ´:´ type ]
type ::= ‘byte’ | ‘sbyte’ | ‘short’ | ‘ushort’ | ‘int’ | ‘uint’ | ‘long’ | ‘ulong’ | ‘float’ | ‘double’ | ‘decimal’ | ‘datetime’ | ‘char’ | ‘string’ | ‘object’ | ‘type’ | ‘luatype’ | ‘thread’ | ‘table’ | name { ‘.’ name }
```

How [mention](02_basics.md#values-and-types), NeoLua uses the whole set of the .net type system. 

It is possible to assign local variables a type. This is very important if you want to enforce a type in your script.
```Lua
local a : byte = 23; -- declare an integer variable and assign the value 23
local b : System.String = 42; -- declare a string variable and assign the 
                              -- the value 42, that will be convert to a string
```

You can add the full type name (namespace + type ame) or you can use a alias.

Define a type alias with `LuaType.RegisterTypeAlias` in C# or `local SB <const> = clr.System.Text.StringBuilder` in NeoLua.

Another reason to use typed locals is to avoid unboxing and boxing operations (performance!).

###### Example:
```Lua
local a : int, b : int = 23, 42;
return a + b;
```
Because, both types are well known the NeoLua compiler can emit a integer add operation. If you write it in normal lua like
```Lua
local a, b = 23, 42;
return a + b;
```
the compile emits a dynamic add operation, that will be resolve the integer add operation on the first hit during runtime.

There are also some automatic type decissions, like
```Lua
-- i is an integer (no declaration is necessary)
for i = 0,9,1 do
  print(i);
end;
```

Global values are always declared as objects, because they are members on the global table/environment. All calls will be late bound.
If a class (e.g. LuaTable) implement's IDynamicMetaObjectProvider it will also generate code, that will be evaluated dynamic.

## Dot vs. Colon

Use `clr.System.Math.Abs(x)` for a static .NET method. A colon passes the receiver, as in `sb:Append(text)`.

Use `.` to read a table field. Use `:` to call it with the table as the first argument, named `self` in a method declaration.

```Lua
local t = { value = 42 }
function t:read() return self.value end

local read = t.read
return t:read(), t.read(t), read(t)  -- 42, 42, 42
```

A colon call evaluates the receiver once and looks up the field before evaluating the arguments.
Even a saved CLR method in a table receives the table as its first argument.
Use `t.read` to retrieve the function and `t:read()` to call it. Bare `t:read` is a syntax error.
Calling a non-callable field such as `t:value()` raises a runtime error.

## Keyword `cast`

```
cast ::= ‘cast’ ‘(‘ type ‘,’ expr ‘)’
```

To enforce a type in a expression, you can use the keyword cast. The first argument is the type and the second is the expression, that will be converted.

```Lua
cast(int, variable);
cast(byte, 34);
cast(System.Text.StringBuilder, var);
```

The type must be known during the compile time, so it is not possible to use a variable that holds a type.

###### Example (find correct overload):
```Lua
local sb = clr.System.Text.StringBuilder();

function GetText()
  return "Hallo";
end;

sb:Append(cast(string, GetText()));
sb:Append(cast(string, string.upper(" Welt")));

sb:Append( ( GetText() ) ) -- will convert the result to a single value

print(sb:ToString());
```
The return type of an lua-function is always a multi set of values (`LuaResult`). There is no 
overload for this type, there is only one, who is closed to it (Append(char[])). But a 
string can not converted to an character value. Without the explicit cast you will result in an cast-exception.

## Read-only locals `2026-12-23-const-locals`

Use Lua 5.4's `<const>` attribute to prevent reassignment of a local variable. Its initializer runs each time
execution reaches the declaration. You can still update fields and call methods on the object it holds.

```Lua
local box <const> = { value = 2 }
box.value = box.value + 3
-- box = {} would be a compile error, even inside a nested function
return box.value  -- 5
```

A declaration can contain several `<const>` locals, ordinary locals and one `<close>` local.
Each attribute applies only to the name it follows.

## CLR type aliases `2026-12-23-clr-aliases`

A `<const>` local initialized directly from a public .NET type can also serve as a type alias.
NeoLua resolves the type at compile time so you can use the name in annotations and `cast` expressions.
Constructors and static methods can bind directly when their argument types are known.

Calls and property reads still run at execution time. A type obtained through a function call or
a dynamic sandbox filter is a runtime value and cannot serve as a type annotation.

```Lua
local StringBuilder <const> = clr.System.Text.StringBuilder
local sb : StringBuilder = StringBuilder()
sb:Append('Hello')
```

```Lua
local Env <const> = clr.System.Environment;
return Env.MachineName, Env.GetEnvironmentVariable("PATH");
```

## Iteration with `for`

Use a numeric loop for a range. The limit is inclusive and the step defaults to 1.
For tables, `ipairs` visits consecutive integer keys starting at 1 and `pairs` visits
all entries in an unspecified order.

```lua
for i = 10, 2, -2 do print(i) end
for i, word in ipairs({"Hello", "World"}) do print(i, word) end
for key, value in pairs({x = 1, y = 2}) do print(key, value) end
```

NeoLua accepts an optional type annotation on each loop variable, for example
`for i : int = 1, 3 do ... end` or `for i : int, v : string in ipairs(words) do ... end`.

A generic Lua loop calls an iterator with its state and previous control value.
The first result becomes the next control value. A first result of `nil` ends
the loop. An optional fourth value in the iterator setup is closed on exit.

NeoLua also accepts a non-callable CLR `System.Collections.IEnumerable` directly
when a single expression produces just the collection. Strings and Lua tables
keep their Lua behavior. A single loop variable receives the entire element,
including a tuple or a null (`nil`). Disposable enumerators are disposed even
after an early return, a break or an error.

With 2 or more variables, each CLR element must be a tuple of matching length
or have an accessible `Deconstruct` with that many outputs. For example,
`for entry in scores do ... end` keeps each dictionary entry intact, while
`for key, value in scores do ... end` splits it. A missing or ambiguous match
raises an error. A null first component does not end CLR enumeration.

A dynamic object that overrides `TryInvoke` is treated as an iterator.
Custom dynamic providers with unknown invocation behavior also take the
iterator path. Plain `ExpandoObject` collections can be enumerated.

```lua
local words = clr.System.Collections.Generic.List[clr.string]()
words:Add("Hello")
words:Add("World")
for word : string in words do print(word) end
```

`foreach` is now an ordinary identifier. When migrating old loops over Lua tables,
use `pairs` or `ipairs`. For strings, choose byte or code point iteration explicitly.
For multiple results or varargs, `table.pack` preserves the count, including nils.

```lua
for byte in string.gmatch("Hello", ".") do print(byte) end
for offset, codepoint in utf8.codes("Hello") do print(offset, codepoint) end
local function show(...)
  local values = table.pack(...)
  for i = 1, values.n do print(values[i]) end
end
show("Hello", nil, "World")
```

## Blocks, cleanup and exception handlers

Use a Lua 5.4 close local inside an ordinary block to release a resource early.
Run this example from the repository root.

```lua
do
  local reader <close> = clr.System.IO.StreamReader("README.md")
  print(reader:ReadToEnd())
end
```

This replaces the old `do (reader = ...)` syntax. The local cannot be
reassigned. Exiting its scope by fallthrough, jump, return or error closes
it in reverse declaration order. Lua tables use the `__close` metamethod,
Lua files close their handles and CLR userdata can implement `IDisposable`.
A mutating `Dispose()` needs a writable receiver. Lua ignores nil and false.

NeoLua also supports catch and finally handlers after a block. The close
locals in the body have already run when these handlers start. Separate
an unrelated parenthesized call after the block with a semicolon.

Example for a catch statement.
```lua
do 
	error("test");
end(
	function (e)
		print(e.Message);
		-- rethrow; -- to rethrow the exception, or error(e) to set a new stacktrace
	end,
	function
		print("finally");
	end
)
```

## function signatures

```
lambda ::=  ‘(‘ vardecl { ‘,’ vardecl } ´)´ ´:´ type block ‘end’
```

It is possible to create a typed function signature.

```Lua
function add(a : int, b : int) : int -- produces Func<int, int, int>
  return a + b;
end;
```

It is also possible to enforce only some arguments.

```Lua
function add(a, b : int) -- Func<object, int, LuaResult>
  return a + b;
end;
```

## function call

In NeoLua it is possible to use parameter names on function calls.

```
call ::= expr ‘(‘ [ [ identifier = expr { ‘,’ identifier = expr } ] ´)´
```

Important:
```Lua
local function add(a, b)
  return a + b;
end;

return add(a=40, b=2);
```
This example will not return `42`, because the function signature is not `Func(object a, object b) : object` 
it is `Func<object,object,object>(object arg1, object arg2) : object`. The reason is that lambda functions
always use predefined signatures.

```Lua
return add(arg1=40, arg2=2); -- is 42
```

## `return`

If you do not declare a return type, then NeoLua functions always return a `LuaResult`.

```C#
g.dochunk("function f() return 1,2,3; end;", "test.lua");
LuaResult r = g.test(); -- returns a LuaResult
Console.WriteLine("{0}", r[0] + r[1] + r[2]); -- prints "6"
Console.WriteLine("{0}", r[4]); -- prints nothing
```

`LuaResult` implements the dynamic interface:

```C#
dynamic r2 = g.test();
Console.WriteLine("{0}", r2); -- prints "1"
```

