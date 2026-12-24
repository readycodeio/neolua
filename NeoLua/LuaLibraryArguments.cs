using System;

namespace Neo.IronLua
{
	internal static class LuaLibraryArguments
	{
		internal static LuaRuntimeException Error(string library, string name, int index, string reason)
		{
			var function = name == null ? "?" : library + "." + name;
			return new LuaRuntimeException($"bad argument #{index} to '{function}' ({reason})", 1, true);
		}

		internal static string ArgumentType(object value)
			=> (value as LuaTable)?.MetaTable?.GetMemberValue("__name", rawGet: true) as string
				?? LuaGlobal.LuaTypeTest(value);

		// Lua's numeric coercion accepts ASCII whitespace only. A non-ASCII
		// byte must not disappear when the CLR parser trims its input.
		internal static object Number(object value)
			=> value is string text
				? (System.Text.Ascii.IsValid(text) ? Lua.RtParseLuaNumber(text, true) : null)
				: value;

		internal static long Integer(string library, string name, object[] args, int index, long? fallback = null)
		{
			if (index > args.Length)
				return fallback ?? throw Error(library, name, index, "number expected, got no value");
			var value = args[index - 1];
			if (fallback.HasValue && value == null)
				return fallback.Value;
			var number = Number(value);
			if (number is LuaInteger valueInteger)
				return valueInteger.Value;
			if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
				throw Error(library, name, index, $"number expected, got {ArgumentType(value)}");
			if (LuaLibraryMath.ToLuaInteger(number) is LuaInteger integer)
				return integer.Value;
			throw Error(library, name, index, "number has no integer representation");
		}
	}
}
