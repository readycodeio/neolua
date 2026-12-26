using System;
using System.Linq.Expressions;

namespace Neo.IronLua
{
	// One descriptor per compiled Lua function, shared by its closures.
	internal sealed class LuaSource
	{
		internal static readonly LuaSource Native = new LuaSource("=[C]", -1, -1, 0, true);
		internal readonly string Source;
		internal readonly int First, Last, Parameters;
		internal readonly bool VarArgs;

		internal LuaSource(string file, int first = 0, int last = 0, int parameters = 0, bool varArgs = true)
		{
			Source = file.StartsWith('@') || file.StartsWith('=') ? file : "@" + file;
			First = first;
			Last = last;
			Parameters = parameters;
			VarArgs = varArgs;
		}

		internal Expression Track(ParameterExpression frame, Expression body)
		{
			if (frame == null)
				return body;

			return Expression.Block(new[] { frame },
				Expression.Assign(frame, Expression.Call(typeof(LuaCallFrame), nameof(LuaCallFrame.Enter), null, Expression.Constant(this))),
				Expression.TryFinally(body, Expression.Call(frame, nameof(LuaCallFrame.Leave), null)));
		}
	}

	// DynamicMethod has no usable IL offsets in Release. Keep the active Lua
	// call positions on the executing thread. Reuse frames at each depth and
	// release references to the compiled script on every exit, including errors.
	internal sealed class LuaCallFrame
	{
		[ThreadStatic] private static LuaCallFrame current;
		[ThreadStatic] private static LuaCallFrame spare;
		private LuaCallFrame next;
		private LuaSource source;
		internal int Line;

		internal static LuaCallFrame Enter(LuaSource source)
		{
			var frame = spare ?? new LuaCallFrame();
			spare = frame.next;
			frame.next = current;
			frame.source = source;
			return current = frame;
		}

		internal void Leave()
		{
			current = next;
			source = null;
			Line = 0;
			next = spare;
			spare = this;
		}

		internal static LuaTable GetInfo(object target, object options)
		{
			var flags = options == null ? "flnSrtu" : LuaGlobal.ConcatString(options);
			if (flags == null)
				throw new LuaRuntimeException("bad argument #2 to 'getinfo' (string expected)", 1, true);

			var line = -1;
			LuaSource info;
			if (target is Delegate function)
				info = LuaGlobal.LoadedSource(function) ?? LuaEmit.FunctionSource(function) ?? LuaSource.Native;
			else if (target is ILuaMethod)
				info = LuaSource.Native;
			else
			{
				var number = LuaLibraryMath.tointeger(target);
				if (number == null)
					throw new LuaRuntimeException("bad argument #1 to 'getinfo' (number expected)", 1, true);
				var level = Convert.ToInt64(number);
				if (level < 0)
					return null;
				info = LuaSource.Native;
				if (level > 0)
				{
					var frame = current;
					while (frame != null && --level > 0)
						frame = frame.next;
					if (frame == null)
						return null;
					info = frame.source;
					line = frame.Line;
				}
			}

			var result = new LuaTable();
			foreach (var flag in flags)
			{
				switch (flag)
				{
					case 'S':
						result["source"] = info.Source;
						result["short_src"] = info.Source[1..];
						result["what"] = info.First < 0 ? "C" : info.First == 0 ? "main" : "Lua";
						result["linedefined"] = Lua.BoxInteger(info.First);
						result["lastlinedefined"] = Lua.BoxInteger(info.Last);
						break;
					case 'l':
						result["currentline"] = Lua.BoxInteger(line);
						break;
					case 'u':
						result["nparams"] = Lua.BoxInteger(info.Parameters);
						result["isvararg"] = info.VarArgs;
						break;
					case 'f':
						if (target is Delegate or ILuaMethod)
							result["func"] = target;
						break;
					case 'n':
						result["namewhat"] = "";
						break;
					case 't':
						result["istailcall"] = false;
						break;
					case 'r':
					case 'L':
						break;
					default:
						throw new LuaRuntimeException("bad argument #2 to 'getinfo' (invalid option)", 1, true);
				}
			}
			return result;
		}
	}
}
