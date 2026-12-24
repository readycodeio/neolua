// UTF-8 library adapted from Lua 5.4.9 (lutf8lib.c).
// Copyright (C) 1994-2026 Lua.org, PUC-Rio.
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
// IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
// CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
// TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
// SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

using System;

namespace Neo.IronLua
{
	internal static class LuaLibraryUtf8
	{
		private const string Invalid = "invalid UTF-8 code";
		private static readonly string charpattern = LuaString.Decode(new byte[]
		{
			(byte)'[', 0, (byte)'-', 0x7f, 0xc2, (byte)'-', 0xfd, (byte)']',
			(byte)'[', 0x80, (byte)'-', 0xbf, (byte)']', (byte)'*'
		});

		internal static LuaTable CreateLibrary()
			=> new LuaTable
			{
				[nameof(@char)] = (Func<object[], string>)@char,
				[nameof(charpattern)] = charpattern,
				[nameof(codepoint)] = (Func<object[], LuaResult>)codepoint,
				[nameof(codes)] = (Func<object[], LuaResult>)codes,
				[nameof(len)] = (Func<object[], LuaResult>)len,
				[nameof(offset)] = (Func<object[], LuaResult>)offset
			};

		private static LuaRuntimeException Error(string message)
			=> new LuaRuntimeException(message, 1, true);

		private static LuaRuntimeException ArgumentError(string name, int index, string reason)
		{
			var function = name == null ? "?" : "utf8." + name;
			return Error($"bad argument #{index} to '{function}' ({reason})");
		}

		private static string ArgumentType(object value)
			=> (value as LuaTable)?.MetaTable?.GetMemberValue("__name", rawGet: true) as string
				?? LuaGlobal.LuaTypeTest(value);

		// Lua's numeric coercion accepts ASCII whitespace only. A non-ASCII
		// byte must not disappear when the CLR parser trims its input.
		private static object Number(object value)
			=> value is string text
				? (System.Text.Ascii.IsValid(text) ? Lua.RtParseLuaNumber(text, true) : null)
				: value;

		private static string Subject(string name, object[] args)
		{
			if (args.Length == 0)
				throw ArgumentError(name, 1, "string expected, got no value");
			return LuaTable.ConcatString(args[0])
				?? throw ArgumentError(name, 1, $"string expected, got {ArgumentType(args[0])}");
		}

		private static long Integer(string name, object[] args, int index, long? fallback = null)
		{
			if (fallback.HasValue && (index > args.Length || args[index - 1] == null))
				return fallback.Value;
			if (index > args.Length)
				throw ArgumentError(name, index, "number expected, got no value");
			var value = args[index - 1];
			var number = Number(value);
			if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
				throw ArgumentError(name, index, $"number expected, got {ArgumentType(value)}");
			return Convert.ToInt64(LuaLibraryMath.tointeger(number)
				?? throw ArgumentError(name, index, "number has no integer representation"));
		}

		private static long Position(long index, int length)
			=> index >= 0 ? index : Math.Max(0, length + index + 1);

		private static bool Continuation(ReadOnlySpan<byte> bytes, int position)
			=> position < bytes.Length && (bytes[position] & 0xc0) == 0x80;

		// Advance across one complete sequence, even if the caller's interval
		// ends inside it. Lax accepts non-scalars, but still requires shortest form.
		private static int Decode(ReadOnlySpan<byte> bytes, ref int position, bool lax)
		{
			int lead = bytes[position];
			if (lead < 0x80)
			{
				position++;
				return lead;
			}
			if (lead < 0xc2 || lead >= 0xfe)
				return -1;

			int width = lead switch { < 0xe0 => 2, < 0xf0 => 3, < 0xf8 => 4, < 0xfc => 5, _ => 6 };
			if (width > bytes.Length - position)
				return -1;
			int code = lead & (0x7f >> width);
			for (int i = 1; i < width; i++)
			{
				if (!Continuation(bytes, position + i))
					return -1;
				code = (code << 6) | (bytes[position + i] & 0x3f);
			}

			int minimum = width switch { 2 => 0x80, 3 => 0x800, 4 => 0x10000, 5 => 0x200000, _ => 0x4000000 };
			if (code < minimum || !lax && (code > 0x10ffff || code is >= 0xd800 and <= 0xdfff))
				return -1;
			position += width;
			return code;
		}

		private static string @char([LuaArgumentList] params object[] args)
		{
			Span<byte> bytes = args.Length <= 32 ? stackalloc byte[args.Length * 6] : new byte[checked(args.Length * 6)];
			int used = 0;
			for (int i = 0; i < args.Length; i++)
			{
				long code = Integer(nameof(@char), args, i + 1);
				if (code < 0 || code > int.MaxValue)
					throw ArgumentError(nameof(@char), i + 1, "value out of range");
				used += LuaUtf8.Encode((int)code, bytes[used..]);
			}
			return LuaString.Decode(bytes[..used]);
		}

		private static LuaResult len([LuaArgumentList] params object[] args)
		{
			var bytes = LuaString.Bytes(Subject(nameof(len), args));
			long first = Position(Integer(nameof(len), args, 2, 1), bytes.Length);
			long last = Position(Integer(nameof(len), args, 3, -1), bytes.Length);
			bool lax = args.Length >= 4 && args[3] is not (null or false);
			if (first < 1 || first > bytes.Length + 1L)
				throw ArgumentError(nameof(len), 2, "initial position out of bounds");
			if (last > bytes.Length)
				throw ArgumentError(nameof(len), 3, "final position out of bounds");

			int position = (int)(first - 1);
			int count = 0;
			while (position < last)
			{
				if (Decode(bytes, ref position, lax) < 0)
					return new LuaResult(null, new LuaInteger(position + 1));
				count++;
			}
			return new LuaResult(new LuaInteger(count));
		}

		private static LuaResult codepoint([LuaArgumentList] params object[] args)
		{
			var bytes = LuaString.Bytes(Subject(nameof(codepoint), args));
			long first = Position(Integer(nameof(codepoint), args, 2, 1), bytes.Length);
			long last = Position(Integer(nameof(codepoint), args, 3, first), bytes.Length);
			bool lax = args.Length >= 4 && args[3] is not (null or false);
			if (first < 1)
				throw ArgumentError(nameof(codepoint), 2, "out of bounds");
			if (last > bytes.Length)
				throw ArgumentError(nameof(codepoint), 3, "out of bounds");
			if (first > last)
				return LuaResult.Empty;

			// luaL_checkstack reserves one result per byte before decoding.
			int size = (int)(last - first + 1);
			if (size >= 1_000_000) // Lua 5.4 LUAI_MAXSTACK
				throw Error("stack overflow (string slice too long)");
			int position = (int)first - 1;
			var values = new object[size];
			int count = 0;
			while (position < last)
			{
				int code = Decode(bytes, ref position, lax);
				if (code < 0)
					throw Error(Invalid);
				values[count++] = new LuaInteger(code);
			}
			Array.Resize(ref values, count);
			return new LuaResult(LuaResult.CopyMode.None, values);
		}

		private static LuaResult offset([LuaArgumentList] params object[] args)
		{
			var bytes = LuaString.Bytes(Subject(nameof(offset), args));
			long n = Integer(nameof(offset), args, 2);
			long start = Position(Integer(nameof(offset), args, 3, n >= 0 ? 1 : bytes.Length + 1L), bytes.Length);
			if (start < 1 || start > bytes.Length + 1L)
				throw ArgumentError(nameof(offset), 3, "position out of bounds");

			// Offset walks byte boundaries without validating code points.
			int position = (int)(start - 1);
			if (n != 0 && Continuation(bytes, position))
				throw Error("initial position is a continuation byte");
			if (n == 0)
			{
				while (position > 0 && Continuation(bytes, position))
					position--;
			}
			else if (n < 0)
			{
				while (n < 0 && position > 0)
				{
					do { position--; } while (position > 0 && Continuation(bytes, position));
					n++;
				}
			}
			else
			{
				n--;
				while (n > 0 && position < bytes.Length)
				{
					do { position++; } while (Continuation(bytes, position));
					n--;
				}
			}
			return new LuaResult(n == 0 ? Lua.BoxInteger(position + 1L) : null);
		}

		private static readonly Func<object[], LuaResult> strictIterator = NextStrict;
		private static readonly Func<object[], LuaResult> laxIterator = NextLax;

		private static LuaResult codes([LuaArgumentList] params object[] args)
		{
			var text = Subject(nameof(codes), args);
			if (Continuation(LuaString.Bytes(text), 0))
				throw ArgumentError(nameof(codes), 1, Invalid);
			bool lax = args.Length >= 2 && args[1] is not (null or false);
			return new LuaResult(lax ? laxIterator : strictIterator, text, 0);
		}

		private static LuaResult NextStrict([LuaArgumentList] params object[] args) => Next(args, false);
		private static LuaResult NextLax([LuaArgumentList] params object[] args) => Next(args, true);

		private static LuaResult Next(object[] args, bool lax)
		{
			var bytes = LuaString.Bytes(Subject(null, args)); // The iterator has no library name.
			// lua_tointeger returns 0 for absent or non-integer controls.
			long previous = args.Length < 2 ? 0 : Convert.ToInt64(LuaLibraryMath.tointeger(Number(args[1])));
			if (previous < 0 || previous >= bytes.Length)
				return LuaResult.Empty;
			int position = (int)previous;
			while (Continuation(bytes, position))
				position++;
			if (position == bytes.Length)
				return LuaResult.Empty;

			int start = position;
			int code = Decode(bytes, ref position, lax);
			if (code < 0 || Continuation(bytes, position))
				throw Error(Invalid);
			return new LuaResult(new LuaInteger(start + 1), new LuaInteger(code));
		}
	}
}
