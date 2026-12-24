using System;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// The Lua 5.3 compatibility library checks signed Lua integers before
	// truncating operands to 32 bits. Counts and field bounds stay 64-bit.
	internal static class LuaBit32Module
	{
		internal static LuaTable CreateLibrary()
			=> new LuaTable
			{
				[nameof(arshift)] = (Func<object[], object>)arshift,
				[nameof(band)] = (Func<object[], object>)band,
				[nameof(bnot)] = (Func<object[], object>)bnot,
				[nameof(bor)] = (Func<object[], object>)bor,
				[nameof(btest)] = (Func<object[], bool>)btest,
				[nameof(bxor)] = (Func<object[], object>)bxor,
				[nameof(extract)] = (Func<object[], object>)extract,
				[nameof(lrotate)] = (Func<object[], object>)lrotate,
				[nameof(lshift)] = (Func<object[], object>)lshift,
				[nameof(replace)] = (Func<object[], object>)replace,
				[nameof(rrotate)] = (Func<object[], object>)rrotate,
				[nameof(rshift)] = (Func<object[], object>)rshift
			};

		private static long Integer(object[] args, int index, [CallerMemberName] string name = null)
			=> LuaLibraryArguments.Integer("bit32", name, args, index);

		private static uint Word(object[] args, int index = 1, [CallerMemberName] string name = null)
			=> unchecked((uint)Integer(args, index, name));

		private static uint Intersection(object[] args, [CallerMemberName] string name = null)
		{
			var result = uint.MaxValue;
			for (int i = 1; i <= args.Length; i++)
				result &= Word(args, i, name);
			return result;
		}

		private static object band([LuaArgumentList] params object[] args)
			=> Lua.BoxInteger(Intersection(args));

		private static bool btest([LuaArgumentList] params object[] args)
			=> Intersection(args) != 0;

		private static object bor([LuaArgumentList] params object[] args)
		{
			uint result = 0;
			for (int i = 1; i <= args.Length; i++)
				result |= Word(args, i);
			return Lua.BoxInteger(result);
		}

		private static object bxor([LuaArgumentList] params object[] args)
		{
			uint result = 0;
			for (int i = 1; i <= args.Length; i++)
				result ^= Word(args, i);
			return Lua.BoxInteger(result);
		}

		private static object bnot([LuaArgumentList] params object[] args)
			=> Lua.BoxInteger(LuaLibraryBit32.bnot(Word(args)));

		private static object arshift([LuaArgumentList] params object[] args)
			=> Lua.BoxInteger(LuaLibraryBit32.Shift(Word(args), Integer(args, 2), right: true, arithmetic: true));

		// In the Lua 5.3 Windows build logical shifts and rotations report
		// invalid displacements before invalid operands. arshift checks x first.
		private static object lshift([LuaArgumentList] params object[] args)
		{
			var count = Integer(args, 2);
			return Lua.BoxInteger(LuaLibraryBit32.Shift(Word(args), count, right: false));
		}

		private static object rshift([LuaArgumentList] params object[] args)
		{
			var count = Integer(args, 2);
			return Lua.BoxInteger(LuaLibraryBit32.Shift(Word(args), count, right: true));
		}

		private static object lrotate([LuaArgumentList] params object[] args)
		{
			var count = (int)(Integer(args, 2) & 31);
			return Lua.BoxInteger(LuaLibraryBit32.lrotate(Word(args), count));
		}

		private static object rrotate([LuaArgumentList] params object[] args)
		{
			var count = (int)(Integer(args, 2) & 31);
			return Lua.BoxInteger(LuaLibraryBit32.rrotate(Word(args), count));
		}

		private static (int field, int width) Field(object[] args, int index, [CallerMemberName] string name = null)
		{
			var field = Integer(args, index, name);
			var width = LuaLibraryArguments.Integer("bit32", name, args, index + 1, 1);
			if (field < 0)
				throw LuaLibraryArguments.Error("bit32", name, index, "field cannot be negative");
			if (width <= 0)
				throw LuaLibraryArguments.Error("bit32", name, index + 1, "width must be positive");
			if (field > 32 - width)
				throw new LuaRuntimeException("trying to access non-existent bits", 1, true);
			return ((int)field, (int)width);
		}

		private static object extract([LuaArgumentList] params object[] args)
		{
			var n = Word(args);
			var (field, width) = Field(args, 2);
			return Lua.BoxInteger(LuaLibraryBit32.extract(n, field, width));
		}

		private static object replace([LuaArgumentList] params object[] args)
		{
			var n = Word(args);
			var v = Word(args, 2);
			var (field, width) = Field(args, 3);
			return Lua.BoxInteger(LuaLibraryBit32.replace(n, v, field, width));
		}
	}
}
