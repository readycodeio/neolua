using System;

namespace Neo.IronLua
{
	// Preserve the Lua argument list through aliases and before CLR overload resolution.
	internal static class LuaPatternFunctions
	{
		public static LuaResult @byte([LuaArgumentList] params object[] args) => Call(nameof(@byte), args, false);
		public static LuaResult sub([LuaArgumentList] params object[] args) => Call(nameof(sub), args, false);
		public static LuaResult find([LuaArgumentList] params object[] args) => Call(nameof(find), args, false);
		public static LuaResult match([LuaArgumentList] params object[] args) => Call(nameof(match), args, false);
		public static LuaResult gmatch([LuaArgumentList] params object[] args) => Call(nameof(gmatch), args, false);
		public static LuaResult gsub([LuaArgumentList] params object[] args) => Call(nameof(gsub), args, false);

		internal static class Methods
		{
			public static LuaResult @byte([LuaArgumentList] params object[] args) => Call(nameof(@byte), args, true);
			public static LuaResult sub([LuaArgumentList] params object[] args) => Call(nameof(sub), args, true);
			public static LuaResult find([LuaArgumentList] params object[] args) => Call(nameof(find), args, true);
			public static LuaResult match([LuaArgumentList] params object[] args) => Call(nameof(match), args, true);
			public static LuaResult gmatch([LuaArgumentList] params object[] args) => Call(nameof(gmatch), args, true);
			public static LuaResult gsub([LuaArgumentList] params object[] args) => Call(nameof(gsub), args, true);
		}

		internal static LuaRuntimeException ArgumentError(string name, bool method, int index, string reason)
			=> new LuaRuntimeException(method
				? $"bad argument #{index - 1} to '{name}' ({reason})"
				: $"bad argument #{index} to 'string.{name}' ({reason})", 1, true);

		private static LuaResult Call(string name, object[] args, bool method)
		{
			string StringArgument(int index)
			{
				if (index > args.Length)
					throw ArgumentError(name, method, index, "string expected, got no value");
				var value = args[index - 1];
				return LuaTable.ConcatString(value)
					?? throw ArgumentError(name, method, index, $"string expected, got {LuaGlobal.LuaTypeTest(value)}");
			}

			int? OptionalInteger(int index)
			{
				if (index > args.Length || args[index - 1] == null)
					return null;
				var value = args[index - 1];
				var number = value is string text ? Lua.RtParseLuaNumber(text, true) : value;
				if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
					throw ArgumentError(name, method, index, $"number expected, got {LuaGlobal.LuaTypeTest(value)}");
				if (LuaLibraryMath.tointeger(number) is not object integer)
					throw ArgumentError(name, method, index, "number has no integer representation");

				// No CLR string is long enough to distinguish positions or limits beyond these bounds.
				return (int)Math.Clamp(Convert.ToInt64(integer), int.MinValue, int.MaxValue);
			}

			var subject = StringArgument(1);
			if (name == nameof(@byte))
				return LuaLibraryString.@byte(subject, OptionalInteger(2), OptionalInteger(3));
			if (name == nameof(sub))
				return new LuaResult(LuaLibraryString.sub(subject, OptionalInteger(2)
					?? throw ArgumentError(name, method, 2, "number expected"), OptionalInteger(3) ?? -1));

			var pattern = StringArgument(2);
			if (name == nameof(gsub))
			{
				if (args.Length < 3)
					throw ArgumentError(name, method, 3, "string/function/table expected, got no value");
				var limit = OptionalInteger(4);
				return LuaLibraryString.__TranslateRegEx
					? LuaPatternReplace.Replace(subject, pattern, args[2], limit, method)
					: LuaLibraryString.gsub(subject, pattern, args[2], limit);
			}

			var init = OptionalInteger(3) ?? 1;
			return name switch
			{
				nameof(find) => LuaLibraryString.find(subject, pattern, init, args.Length > 3 && args[3] is not (null or false)),
				nameof(match) => LuaLibraryString.match(subject, pattern, init),
				nameof(gmatch) => LuaLibraryString.MatchIterator(subject, pattern, init, true),
				_ => throw new InvalidOperationException()
			};
		}
	}
}
